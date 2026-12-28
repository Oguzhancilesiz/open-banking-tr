using System.ComponentModel.DataAnnotations;

namespace OpenBankingTr.Tpp;

public sealed class TppOptions
{
    public const string Section = "Tpp";

    [Required]
    public string Name { get; init; } = "";

    [Required, StringLength(4, MinimumLength = 4)]
    public string Code { get; init; } = "";

    [Required, StringLength(4, MinimumLength = 4)]
    public string AspspCode { get; init; } = "";

    [Required]
    public string AspspName { get; init; } = "";

    [Required]
    public string ClientId { get; init; } = "";

    [Required, Url]
    public string PublicBaseUrl { get; init; } = "";

    /// <summary>Banka API'sinin sunucudan sunucuya adresi.</summary>
    [Required, Url]
    public string BankApiUrl { get; init; } = "";

    [Required]
    public string SecretsPath { get; init; } = "";
}
