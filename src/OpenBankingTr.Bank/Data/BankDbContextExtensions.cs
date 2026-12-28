using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using OpenBankingTr.Bank.Domain;

namespace OpenBankingTr.Bank.Data;

public static class BankDbContextExtensions
{
    /// <summary>İşlem bitene kadar tutulan, isme bağlı PostgreSQL kilidi.</summary>
    public static Task LockAsync(this BankDbContext db, string name, CancellationToken cancellationToken)
    {
        var key = BinaryPrimitives.ReadInt64LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes(name)));
        return db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({key})", cancellationToken);
    }

    /// <summary>
    /// Rızayı değiştirmek için yükler. Aynı müşteri ve YÖS'ün tüm rıza değişiklikleri tek kilitte
    /// sıralandığından iki istek aynı kodu harcayamaz veya iki aktif rıza oluşturamaz.
    /// </summary>
    public static async Task<Consent?> LoadConsentForUpdateAsync(
        this BankDbContext db, Guid id, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var ownerKey = await db.Consents.Where(x => x.Id == id).Select(x => x.OwnerKey).SingleOrDefaultAsync(cancellationToken);
        if (ownerKey is null)
        {
            return null;
        }

        await db.LockAsync(ownerKey, cancellationToken);
        var consent = await db.Consents.SingleAsync(x => x.Id == id, cancellationToken);
        consent.ApplyTimeouts(now);
        return consent;
    }

    public static async Task<Consent?> ReadConsentAsync(
        this BankDbContext db, Guid id, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var consent = await db.Consents.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        consent?.ApplyTimeouts(now);
        return consent;
    }

    public static async Task<IssuedToken?> FindTokenAsync(
        this BankDbContext db, string? token, TokenKind kind, DateTimeOffset now, CancellationToken cancellationToken,
        bool includeExpired = false)
    {
        if (string.IsNullOrEmpty(token))
        {
            return null;
        }

        var hash = OpaqueToken.Hash(token);
        return await db.Tokens.AsNoTracking().SingleOrDefaultAsync(
            x => x.Hash == hash && x.Kind == kind && (includeExpired || x.ExpiresAt > now), cancellationToken);
    }
}
