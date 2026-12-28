using System.Globalization;
using Microsoft.EntityFrameworkCore;
using OpenBankingTr.Bank.Data;
using OpenBankingTr.Bank.Domain;
using OpenBankingTr.Protocol;

namespace OpenBankingTr.Bank.Api;

/// <summary>
/// Bölüm 3.21: müşteri ekranda değilken (PSU-Initiated: H) yapılan sorguların günlük veya saatlik sınırı.
/// Sayaç isteğin veritabanı işleminde artar; istek hata alırsa artış geri alınır, yalnız başarılılar sayılır.
/// </summary>
public sealed class AutomaticQueryLimiter(
    BankDbContext db, OhvpsContext ohvps, IHttpContextAccessor http, TimeProvider clock)
{
    public Task CountConsentQueryAsync(string consentNo, CancellationToken cancellationToken) =>
        CountAsync($"riza|{ohvps.Tpp.Code}|{consentNo}", limit: 4, hourly: false, cancellationToken);

    public Task CountAccountsQueryAsync(Consent consent, string target, CancellationToken cancellationToken) =>
        CountAsync($"hesaplar|{consent.OwnerKey}|{target}", limit: 4, hourly: false, cancellationToken);

    public Task CountBalanceQueryAsync(Consent consent, string target, CancellationToken cancellationToken) =>
        CountAsync($"bakiye|{consent.OwnerKey}|{target}", limit: 24, hourly: false, cancellationToken);

    /// <summary>Sonraki sayfalar aynı sorgunun devamıdır, sayılmaz.</summary>
    public Task CountTransactionQueryAsync(Consent consent, Guid accountId, Paging paging, CancellationToken cancellationToken) =>
        paging.Page > 1
            ? Task.CompletedTask
            : CountAsync(
                $"islemler|{consent.OwnerKey}|{accountId}",
                limit: consent.IsCorporate ? 12 : 4, hourly: consent.IsCorporate, cancellationToken);

    private async Task CountAsync(string key, int limit, bool hourly, CancellationToken cancellationToken)
    {
        if (ohvps.InitiatedByUser)
        {
            return;
        }

        var now = clock.GetUtcNow();
        var dayStart = OhvpsTime.StartOfDay(now);
        var (start, end) = hourly
            ? (dayStart.AddHours(Math.Floor((now - dayStart).TotalHours)), dayStart.AddHours(Math.Floor((now - dayStart).TotalHours) + 1))
            : (dayStart, dayStart.AddDays(1));

        // Tek ifadede oku-artır: aynı anda gelen istekler sınırı aşamaz.
        var counts = await db.Database.SqlQuery<int>($"""
            INSERT INTO automatic_query_counters ("Key", "WindowStart", "Count")
            VALUES ({key}, {start.ToUniversalTime()}, 1)
            ON CONFLICT ("Key", "WindowStart")
            DO UPDATE SET "Count" = automatic_query_counters."Count" + 1
            WHERE automatic_query_counters."Count" < {limit}
            RETURNING "Count" AS "Value"
            """).ToListAsync(cancellationToken);

        var headers = http.HttpContext!.Response.Headers;
        headers[OhvpsHeaders.RateLimit] = limit.ToString(CultureInfo.InvariantCulture);
        headers[OhvpsHeaders.RateLimitRemaining] =
            (counts.Count == 0 ? 0 : limit - counts[0]).ToString(CultureInfo.InvariantCulture);
        if (counts.Count == 0)
        {
            throw new OhvpsException(OhvpsError.ExceededRate)
            {
                RetryAfterSeconds = (long)Math.Ceiling((end - now).TotalSeconds),
            };
        }
    }
}
