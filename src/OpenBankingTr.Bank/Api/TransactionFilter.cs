using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using OpenBankingTr.Bank.Data;
using OpenBankingTr.Bank.Domain;

namespace OpenBankingTr.Bank.Api;

/// <summary>
/// Her uç tek bir veritabanı işleminde çalışır: iş değişikliği, denetim kaydı ve sorgu sayacı
/// ya birlikte yazılır ya hiç yazılmaz. Hata fırlatılırsa hepsi geri alınır.
/// </summary>
public sealed class TransactionFilter(BankDbContext db) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var cancellationToken = context.HttpContext.RequestAborted;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var result = await next(context);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }
}

/// <summary>
/// Bölüm 3.17: aynı YÖS'ten aynı X-Request-ID ve aynı gövde 5 dakika içinde tekrar gelirse
/// işlem yeniden çalışmaz, ilk yanıt döner. Aynı anda gelen kopyalar özet kilidinde sıraya girer.
/// </summary>
public sealed class IdempotencyFilter(
    BankDbContext db, OhvpsContext ohvps, IDataProtectionProvider protection, TimeProvider clock) : IEndpointFilter
{
    private readonly IDataProtector _protector = protection.CreateProtector("idempotent-response");

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var cancellationToken = context.HttpContext.RequestAborted;
        var checksum = Checksum(context.HttpContext.Request.Path);
        await db.LockAsync(Convert.ToHexString(checksum), cancellationToken);

        var now = clock.GetUtcNow();
        var stored = await db.IdempotentResponses.SingleOrDefaultAsync(x => x.Checksum == checksum, cancellationToken);
        if (stored is not null && stored.ExpiresAt > now)
        {
            return new OhvpsResult(stored.StatusCode, _protector.Unprotect(stored.ProtectedBody), sign: true);
        }

        var result = await next(context);
        if (result is OhvpsResult { Body: { } body } response)
        {
            if (stored is null)
            {
                stored = new IdempotentResponse { Checksum = checksum, StatusCode = 0, ProtectedBody = [], ExpiresAt = now };
                db.Add(stored);
            }

            stored.StatusCode = response.StatusCode;
            stored.ProtectedBody = _protector.Protect(body);
            stored.ExpiresAt = now + IdempotentResponse.Retention;
        }

        return result;
    }

    private byte[] Checksum(string path)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes($"{ohvps.Tpp.Code}|{path}|{ohvps.RequestId}|"));
        hash.AppendData(ohvps.Body);
        return hash.GetHashAndReset();
    }
}
