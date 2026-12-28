using OpenBankingTr.Bank.Api;
using OpenBankingTr.Bank.Data;
using OpenBankingTr.Bank.Domain;

namespace OpenBankingTr.Bank.Security;

public static class AuditTypes
{
    public const string ConsentCreated = "consent.created";
    public const string ConsentAuthorized = "consent.authorized";
    public const string ConsentUsed = "consent.used";
    public const string ConsentCancelled = "consent.cancelled";
    public const string ConsentExpired = "consent.expired";
    public const string TokenRefreshed = "token.refreshed";
    public const string AccountsRead = "accounts.read";
    public const string BalancesRead = "balances.read";
    public const string TransactionsRead = "transactions.read";
    public const string LoginFailed = "sca.login_failed";
    public const string ScaCompleted = "sca.completed";
}

/// <summary>Kaydı çağıranın veritabanı işlemine ekler; değişiklik ile izi birbirinden ayrılamaz.</summary>
public sealed class AuditLog(BankDbContext db, OhvpsContext ohvps, TimeProvider clock)
{
    public void Add(string type, Consent consent, string? detail = null) =>
        Add(type, consent.CustomerId, consent, detail);

    public void Add(string type, Guid customerId, Consent? consent = null, string? detail = null) =>
        db.AuditEvents.Add(new AuditEvent
        {
            At = clock.GetUtcNow(),
            Type = type,
            ConsentId = consent?.Id,
            TppCode = consent?.TppCode,
            CustomerId = customerId,
            RequestId = ohvps.RequestId is { Length: > 0 } requestId ? requestId : null,
            GroupId = ohvps.GroupId is { Length: > 0 } groupId ? groupId : null,
            Detail = detail,
        });
}
