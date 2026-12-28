using System.ComponentModel.DataAnnotations;

namespace OpenBankingTr.Bank;

public sealed class BankOptions
{
    public const string Section = "Bank";

    [Required, StringLength(4, MinimumLength = 4)]
    public string AspspCode { get; init; } = "";

    [Required]
    public string Name { get; init; } = "";

    /// <summary>Müşterinin tarayıcısından erişilen kök adres (hhsYonAdr bundan üretilir).</summary>
    [Required, Url]
    public string PublicBaseUrl { get; init; } = "";

    /// <summary>Özel anahtar, YÖS açık anahtarları ve istemci sırrı özetlerinin bulunduğu klasör.</summary>
    [Required]
    public string SecretsPath { get; init; } = "";

    /// <summary>Standart: en az 1, en fazla 30 gün.</summary>
    [Range(1, 30)]
    public int AccessTokenDays { get; init; } = 1;

    /// <summary>Tek kullanımlık şifreyi SMS yerine ekranda gösterir. Yalnız demo içindir.</summary>
    public bool ShowOtpOnScreen { get; init; }

    public bool SeedDemoData { get; init; }

    public bool MigrateOnStartup { get; init; }

    [MinLength(1)]
    public IReadOnlyList<TppRegistration> Tpps { get; init; } = [];
}

/// <summary>Gerçekte BKM'nin YÖS API'sinden gelen katılımcı kaydı.</summary>
public sealed class TppRegistration
{
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public string ClientId { get; init; } = "";
    public IReadOnlyList<string> Roles { get; init; } = [];
    public IReadOnlyList<string> RedirectUris { get; init; } = [];

    public bool IsRegisteredRedirect(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri)
        && uri.UserInfo.Length == 0
        && RedirectUris.Any(registered => string.Equals(
            uri.GetLeftPart(UriPartial.Path), new Uri(registered).GetLeftPart(UriPartial.Path), StringComparison.Ordinal));
}

public static class TppRoles
{
    public const string AccountInformation = "hesap_bilgisi";
}
