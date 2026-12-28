using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using OpenBankingTr.Bank.Data;
using OpenBankingTr.Bank.Domain;
using OpenBankingTr.Bank.Security;

namespace OpenBankingTr.Bank.Sca;

/// <summary>
/// Güçlü kimlik doğrulama: bildiğin bir şey (parola) ve sahip olduğun bir şey (telefona gelen şifre).
/// Oturum anahtarı parola ve şifre adımları arasında değişir, böylece oturum sabitleme saldırısı işlemez.
/// </summary>
public sealed class ScaService(
    BankDbContext db, IPasswordHasher<Customer> hasher, IOtpSender otpSender, AuditLog audit, TimeProvider clock)
{
    private static readonly Customer Nobody = new() { Id = Guid.Empty, CustomerNo = "", FullName = "" };
    private static readonly string NobodyHash =
        new PasswordHasher<Customer>().HashPassword(Nobody, Convert.ToHexString(RandomNumberGenerator.GetBytes(16)));

    /// <summary>1. adım. Hata nedeni (müşteri yok, parola yanlış, kilitli) dışarıya söylenmez; null döner.</summary>
    public async Task<string?> StartAsync(string customerNo, string password, Guid? consentId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.LockAsync($"login|{customerNo}", cancellationToken);
        var customer = await db.Customers.SingleOrDefaultAsync(x => x.CustomerNo == customerNo, cancellationToken);

        // Parola her durumda doğrulanır: yanıt süresi müşterinin var olup olmadığını ele vermez.
        var passwordMatches = hasher.VerifyHashedPassword(customer ?? Nobody, customer?.PasswordHash ?? NobodyHash, password)
            != PasswordVerificationResult.Failed;

        string? sessionId = null;
        if (customer is not null && !customer.IsLocked(now))
        {
            if (passwordMatches)
            {
                sessionId = await CreateChallengeAsync(customer.Id, consentId, now, cancellationToken);
            }
            else
            {
                RegisterFailure(customer, consentId, now);
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return sessionId;
    }

    /// <summary>2. adım. Başarılıysa yeni, doğrulanmış bir oturum anahtarı döner.</summary>
    public async Task<OtpResult> VerifyOtpAsync(string sessionId, string otp, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.LockAsync($"otp|{sessionId}", cancellationToken);
        var session = await FindAsync(sessionId, verified: false, cancellationToken);
        if (session is null)
        {
            return OtpResult.Ended;
        }

        var customer = await db.Customers.SingleAsync(x => x.Id == session.CustomerId, cancellationToken);
        var result = OtpResult.Wrong;
        if (session.OtpExpiresAt > now && CryptographicOperations.FixedTimeEquals(session.OtpHash, HashOtp(sessionId, otp)))
        {
            var verifiedId = OpaqueToken.Create();
            db.ScaSessions.Remove(session);
            db.ScaSessions.Add(new ScaSession
            {
                IdHash = OpaqueToken.Hash(verifiedId),
                CustomerId = session.CustomerId,
                ConsentId = session.ConsentId,
                IsVerified = true,
                ExpiresAt = now + ScaSession.Lifetime,
            });
            customer.ResetFailedLogins();
            audit.Add(AuditTypes.ScaCompleted, customer.Id, detail: session.ConsentId?.ToString());
            result = new OtpResult(verifiedId, IsEnded: false);
        }
        else if (session.OtpExpiresAt <= now || ++session.OtpAttempts >= ScaSession.MaxOtpAttempts)
        {
            // Üç yanlış şifre bir hatalı giriş sayılır; parolayı bilen biri şifreyi sınırsız deneyemez.
            db.ScaSessions.Remove(session);
            RegisterFailure(customer, session.ConsentId, now);
            result = OtpResult.Ended;
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    public async Task<ScaSession?> FindAsync(string? sessionId, bool verified, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(sessionId))
        {
            return null;
        }

        var hash = OpaqueToken.Hash(sessionId);
        var now = clock.GetUtcNow();
        return await db.ScaSessions.SingleOrDefaultAsync(
            x => x.IdHash == hash && x.IsVerified == verified && x.ExpiresAt > now, cancellationToken);
    }

    public async Task EndAsync(string? sessionId, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrEmpty(sessionId))
        {
            var hash = OpaqueToken.Hash(sessionId);
            await db.ScaSessions.Where(x => x.IdHash == hash).ExecuteDeleteAsync(cancellationToken);
        }
    }

    private async Task<string> CreateChallengeAsync(
        Guid customerId, Guid? consentId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var sessionId = OpaqueToken.Create();
        var otp = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6", CultureInfo.InvariantCulture);
        db.ScaSessions.Add(new ScaSession
        {
            IdHash = OpaqueToken.Hash(sessionId),
            CustomerId = customerId,
            ConsentId = consentId,
            OtpHash = HashOtp(sessionId, otp),
            OtpExpiresAt = now + ScaSession.OtpLifetime,
            IsVerified = false,
            ExpiresAt = now + ScaSession.Lifetime,
        });
        await otpSender.SendAsync(sessionId, otp, cancellationToken);
        return sessionId;
    }

    private void RegisterFailure(Customer customer, Guid? consentId, DateTimeOffset now)
    {
        customer.RegisterFailedLogin(now);
        audit.Add(AuditTypes.LoginFailed, customer.Id, detail: consentId?.ToString());
    }

    // 6 haneli şifre tek başına özetlenirse tahmin edilebilir; veritabanında bulunmayan oturum anahtarıyla bağlanır.
    private static byte[] HashOtp(string sessionId, string otp) =>
        HMACSHA256.HashData(Encoding.UTF8.GetBytes(sessionId), Encoding.UTF8.GetBytes(otp));
}

/// <param name="SessionId">Doğrulanmış yeni oturum; şifre yanlışsa null.</param>
/// <param name="IsEnded">Oturum kapandı, müşteri baştan giriş yapmalı.</param>
public sealed record OtpResult(string? SessionId, bool IsEnded)
{
    public static readonly OtpResult Wrong = new(null, IsEnded: false);
    public static readonly OtpResult Ended = new(null, IsEnded: true);
}
