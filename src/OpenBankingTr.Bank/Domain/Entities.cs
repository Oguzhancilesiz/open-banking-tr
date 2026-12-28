namespace OpenBankingTr.Bank.Domain;

public sealed class Customer
{
    public const int MaxFailedLogins = 5;
    public static readonly TimeSpan LockDuration = TimeSpan.FromMinutes(15);

    public required Guid Id { get; init; }
    public required string CustomerNo { get; init; }
    public string? NationalId { get; init; }
    public required string FullName { get; init; }
    public string PasswordHash { get; set; } = "";
    public int FailedLogins { get; private set; }
    public DateTimeOffset? LockedUntil { get; private set; }

    public bool IsLocked(DateTimeOffset now) => LockedUntil > now;

    public void RegisterFailedLogin(DateTimeOffset now)
    {
        if (++FailedLogins >= MaxFailedLogins)
        {
            LockedUntil = now + LockDuration;
            FailedLogins = 0;
        }
    }

    public void ResetFailedLogins()
    {
        FailedLogins = 0;
        LockedUntil = null;
    }
}

public sealed class Company
{
    public required Guid Id { get; init; }
    public required string CustomerNo { get; init; }
    public required string TaxNo { get; init; }
    public required string Title { get; init; }
}

public sealed class CompanyUser
{
    public required Guid CompanyId { get; init; }
    public required Guid CustomerId { get; init; }

    /// <summary>Kullanıcının kurum hesaplarını paylaşmaya yetkisi var mı?</summary>
    public required bool CanShareAccounts { get; init; }
}

public sealed class Account
{
    /// <summary>hspRef: bir IBAN için tüm rızalarda aynı kalan referans.</summary>
    public required Guid Id { get; init; }
    public Guid? CustomerId { get; init; }
    public Guid? CompanyId { get; init; }
    public required string Iban { get; init; }
    public required string HolderName { get; init; }
    public required string Branch { get; init; }
    public string? Nickname { get; init; }
    public required string Currency { get; init; }
    public required string Type { get; init; }
    public required string ProductName { get; init; }
    public required string Status { get; init; }
    public required DateTimeOffset OpenedAt { get; init; }
    public decimal Balance { get; set; }
    public decimal BlockedAmount { get; init; }
    public decimal? OverdraftLimit { get; init; }
}

public sealed class AccountTransaction
{
    public long Id { get; init; }
    public required Guid AccountId { get; init; }
    public required string TransactionNo { get; init; }
    public required string ReferenceNo { get; init; }
    public required DateTimeOffset OccurredAt { get; init; }

    /// <summary>Her zaman pozitif; yönü <see cref="Direction"/> belirler.</summary>
    public required decimal Amount { get; init; }
    public required string Direction { get; init; }
    public required decimal BalanceAfter { get; init; }
    public required string Channel { get; init; }
    public required string Type { get; init; }
    public required string Purpose { get; init; }
    public required string Description { get; init; }
    public string? CounterpartyName { get; init; }
    public string? CounterpartyIban { get; init; }
}

public enum TokenKind
{
    Access = 1,
    Refresh = 2,
}

public sealed class IssuedToken
{
    public required byte[] Hash { get; init; }
    public required TokenKind Kind { get; init; }
    public required Guid ConsentId { get; init; }
    public required DateTimeOffset IssuedAt { get; init; }
    public required DateTimeOffset ExpiresAt { get; init; }
}

/// <summary>Müşterinin banka ekranındaki oturumu. Çerezdeki değer değil, özeti saklanır.</summary>
public sealed class ScaSession
{
    public const int MaxOtpAttempts = 3;
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan OtpLifetime = TimeSpan.FromMinutes(2);

    public required byte[] IdHash { get; init; }
    public required Guid CustomerId { get; init; }

    /// <summary>Boşsa oturum yalnız "Rızalarım" ekranı içindir.</summary>
    public Guid? ConsentId { get; init; }
    public byte[]? OtpHash { get; init; }
    public DateTimeOffset? OtpExpiresAt { get; init; }
    public int OtpAttempts { get; set; }
    public required bool IsVerified { get; init; }
    public required DateTimeOffset ExpiresAt { get; init; }
}

/// <summary>Değiştirilemeyen denetim izi; UPDATE ve DELETE veritabanı tetikleyicisiyle engellenir.</summary>
public sealed class AuditEvent
{
    public long Id { get; init; }
    public required DateTimeOffset At { get; init; }
    public required string Type { get; init; }
    public Guid? ConsentId { get; init; }
    public string? TppCode { get; init; }
    public Guid? CustomerId { get; init; }
    public string? RequestId { get; init; }
    public string? GroupId { get; init; }
    public string? Detail { get; init; }
}

/// <summary>Bölüm 3.17: aynı istek numarası ve gövdeye 5 dakika boyunca aynı yanıt döner.</summary>
public sealed class IdempotentResponse
{
    public static readonly TimeSpan Retention = TimeSpan.FromMinutes(5);

    public required byte[] Checksum { get; init; }
    public required int StatusCode { get; set; }

    /// <summary>Belirteç içerebildiği için şifreli saklanır.</summary>
    public required byte[] ProtectedBody { get; set; }
    public required DateTimeOffset ExpiresAt { get; set; }
}

/// <summary>Bölüm 3.21: sistem başlatmalı sorguların pencere sayacı.</summary>
public sealed class AutomaticQueryCounter
{
    public required string Key { get; init; }
    public required DateTimeOffset WindowStart { get; init; }
    public required int Count { get; init; }
}
