using System.Security.Cryptography;
using OpenBankingTr.Protocol;

namespace OpenBankingTr.Bank.Domain;

/// <summary>
/// Hesap bilgisi rızası ve durum makinesi (ÖHVPS bölüm 4.1):
/// <code>
/// B ──GKD──▶ Y ──erişim belirteci──▶ K ──son tarih──▶ S
/// └────────┴──────────────iptal───────┴──────────────▶ I / detay kodu
/// </code>
/// </summary>
public sealed class Consent
{
    public static readonly TimeSpan AuthorizationWindow = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan AuthorizationCodeLifetime = TimeSpan.FromMinutes(5);

    private Consent()
    {
    }

    public Guid Id { get; private set; }
    public string TppCode { get; private set; } = "";
    public Guid CustomerId { get; private set; }
    public Guid? CompanyId { get; private set; }
    public string IdentityType { get; private set; } = "";
    public string IdentityValue { get; private set; } = "";
    public string? CompanyIdentityType { get; private set; }
    public string? CompanyIdentityValue { get; private set; }
    public string RedirectUri { get; private set; } = "";
    public string[] Permissions { get; private set; } = [];
    public DateTimeOffset AccessUntil { get; private set; }
    public DateTimeOffset? TransactionsFrom { get; private set; }
    public DateTimeOffset? TransactionsTo { get; private set; }
    public Guid? PreviousConsentId { get; private set; }
    public string Status { get; private set; } = RizaDurumu.YetkiBekleniyor;
    public string? CancelCode { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public DateTimeOffset AuthorizeBy { get; private set; }
    public byte[]? AuthorizationCodeHash { get; private set; }
    public DateTimeOffset? AuthorizationCodeExpiresAt { get; private set; }
    public Guid[] AccountIds { get; private set; } = [];

    /// <summary>
    /// "Bir ÖHK'nın bir YÖS için tek aktif rızası olur" kuralının anahtarı.
    /// Aynı kişinin bireysel ve kurumsal rızası birbirinden ayrıdır.
    /// </summary>
    public string OwnerKey { get; private set; } = "";

    public bool IsCorporate => CompanyId is not null;
    public bool IsClosed => Status is RizaDurumu.YetkiIptal or RizaDurumu.YetkiSonlandirildi;

    public static string BuildOwnerKey(string tppCode, Guid customerId, Guid? companyId) =>
        $"{tppCode}|{customerId:N}|{companyId:N}";

    public static Consent Create(ConsentRequest request, ConsentOwner owner, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(now),
        TppCode = request.TppCode,
        CustomerId = owner.CustomerId,
        CompanyId = owner.CompanyId,
        IdentityType = request.IdentityType,
        IdentityValue = request.IdentityValue,
        CompanyIdentityType = request.CompanyIdentityType,
        CompanyIdentityValue = request.CompanyIdentityValue,
        RedirectUri = request.RedirectUri,
        Permissions = [.. request.Permissions],
        AccessUntil = request.AccessUntil.ToUniversalTime(),
        TransactionsFrom = request.TransactionsFrom?.ToUniversalTime(),
        TransactionsTo = request.TransactionsTo?.ToUniversalTime(),
        PreviousConsentId = request.PreviousConsentId,
        CreatedAt = now,
        UpdatedAt = now,
        AuthorizeBy = now + AuthorizationWindow,
        OwnerKey = BuildOwnerKey(request.TppCode, owner.CustomerId, owner.CompanyId),
    };

    public bool Has(string permission) => Permissions.Contains(permission);

    /// <summary>
    /// Süresi dolan durumları işler. Zamanlayıcı gecikse bile her okuma doğru durumu görür;
    /// güncellenme zamanı işin çalıştığı an değil, sürenin dolduğu andır.
    /// </summary>
    public bool ApplyTimeouts(DateTimeOffset now)
    {
        switch (Status)
        {
            case RizaDurumu.YetkiBekleniyor when now >= AuthorizeBy:
                Close(RizaDurumu.YetkiIptal, RizaIptalDetayKodu.SureAsimiYetkiBekleniyor, AuthorizeBy);
                return true;
            case RizaDurumu.Yetkilendirildi when now >= AuthorizationCodeExpiresAt:
                Close(RizaDurumu.YetkiIptal, RizaIptalDetayKodu.SureAsimiYetkilendirildi, AuthorizationCodeExpiresAt.Value);
                return true;
            case RizaDurumu.YetkiKullanildi when now >= AccessUntil:
                Close(RizaDurumu.YetkiSonlandirildi, null, AccessUntil);
                return true;
            default:
                return false;
        }
    }

    /// <summary>B → Y. Tek kullanımlık yetkilendirme kodunu düz metin olarak yalnız bir kez döner.</summary>
    public string Authorize(IReadOnlyCollection<Guid> accountIds, DateTimeOffset now)
    {
        if (Status != RizaDurumu.YetkiBekleniyor)
        {
            throw new InvalidOperationException($"Consent in status {Status} cannot be authorized.");
        }

        if (accountIds.Count == 0)
        {
            throw new ArgumentException("At least one account is required.", nameof(accountIds));
        }

        var code = OpaqueToken.Create();
        AccountIds = [.. accountIds];
        AuthorizationCodeHash = OpaqueToken.Hash(code);
        AuthorizationCodeExpiresAt = now + AuthorizationCodeLifetime;
        Status = RizaDurumu.Yetkilendirildi;
        UpdatedAt = now;
        return code;
    }

    /// <summary>Y → K. Kod ikinci kez kullanılırsa durum artık K olduğundan ConsentMismatch döner.</summary>
    public void RedeemAuthorizationCode(string code, DateTimeOffset now)
    {
        EnsureStatus(RizaDurumu.Yetkilendirildi);
        if (!CryptographicOperations.FixedTimeEquals(AuthorizationCodeHash, OpaqueToken.Hash(code)))
        {
            throw new OhvpsException(OhvpsError.InvalidToken);
        }

        AuthorizationCodeHash = null;
        AuthorizationCodeExpiresAt = null;
        Status = RizaDurumu.YetkiKullanildi;
        UpdatedAt = now;
    }

    public void Cancel(string cancelCode, DateTimeOffset now)
    {
        if (IsClosed)
        {
            throw new OhvpsException(OhvpsError.ConsentRevoked);
        }

        Close(RizaDurumu.YetkiIptal, cancelCode, now);
    }

    /// <summary>I veya S ise ConsentRevoked, başka bir uyumsuz durumda ConsentMismatch fırlatır.</summary>
    public void EnsureStatus(string expected)
    {
        if (IsClosed)
        {
            throw new OhvpsException(OhvpsError.ConsentRevoked);
        }

        if (Status != expected)
        {
            throw new OhvpsException(OhvpsError.ConsentMismatch);
        }
    }

    private void Close(string status, string? cancelCode, DateTimeOffset at)
    {
        Status = status;
        CancelCode = cancelCode;
        UpdatedAt = at;
        AuthorizationCodeHash = null;
        AuthorizationCodeExpiresAt = null;
    }
}

public sealed record ConsentOwner(Guid CustomerId, Guid? CompanyId);

/// <summary>Kuralları <see cref="ConsentRequestValidator"/> tarafından denetlenmiş rıza isteği.</summary>
public sealed record ConsentRequest
{
    public required string TppCode { get; init; }
    public required string IdentityType { get; init; }
    public required string IdentityValue { get; init; }
    public string? CompanyIdentityType { get; init; }
    public string? CompanyIdentityValue { get; init; }
    public required string RedirectUri { get; init; }
    public required IReadOnlyList<string> Permissions { get; init; }
    public required DateTimeOffset AccessUntil { get; init; }
    public DateTimeOffset? TransactionsFrom { get; init; }
    public DateTimeOffset? TransactionsTo { get; init; }
    public Guid? PreviousConsentId { get; init; }
}
