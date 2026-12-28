using Microsoft.EntityFrameworkCore;
using OpenBankingTr.Bank.Domain;
using OpenBankingTr.Bank.Security;
using OpenBankingTr.Protocol;

namespace OpenBankingTr.Bank.Data;

/// <summary>
/// Süresi dolan rızaları kalıcı olarak kapatır ve işe yaramayan kısa ömürlü kayıtları siler.
/// Doğruluk buna bağlı değildir: her okuma süreyi kendisi de hesaplar.
/// </summary>
public sealed partial class Housekeeping(
    IServiceScopeFactory scopes, TimeProvider clock, ILogger<Housekeeping> logger) : BackgroundService
{
    private const int BatchSize = 200;
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, clock);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await RunOnceAsync(scope.ServiceProvider, clock.GetUtcNow(), stoppingToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                LogFailure(e);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public static async Task RunOnceAsync(IServiceProvider services, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var db = services.GetRequiredService<BankDbContext>();
        var audit = services.GetRequiredService<AuditLog>();
        var expired = await db.Consents.AsNoTracking()
            .Where(x => (x.Status == RizaDurumu.YetkiBekleniyor && x.AuthorizeBy <= now)
                || (x.Status == RizaDurumu.Yetkilendirildi && x.AuthorizationCodeExpiresAt <= now)
                || (x.Status == RizaDurumu.YetkiKullanildi && x.AccessUntil <= now))
            .OrderBy(x => x.UpdatedAt)
            .Select(x => x.Id)
            .Take(BatchSize)
            .ToListAsync(cancellationToken);

        foreach (var id in expired)
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var consent = await db.LoadConsentForUpdateAsync(id, now, cancellationToken);
            if (db.ChangeTracker.HasChanges())
            {
                audit.Add(AuditTypes.ConsentExpired, consent!, consent!.CancelCode);
                await db.SaveChangesAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
            db.ChangeTracker.Clear();
        }

        var counterLimit = now.AddDays(-2);
        await db.ScaSessions.Where(x => x.ExpiresAt <= now).ExecuteDeleteAsync(cancellationToken);
        await db.IdempotentResponses.Where(x => x.ExpiresAt <= now).ExecuteDeleteAsync(cancellationToken);
        await db.AutomaticQueryCounters.Where(x => x.WindowStart < counterLimit).ExecuteDeleteAsync(cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Housekeeping failed, will retry")]
    private partial void LogFailure(Exception exception);
}
