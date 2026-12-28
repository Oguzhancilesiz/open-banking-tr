using OpenBankingTr.Protocol;

namespace OpenBankingTr.Bank.Api;

/// <summary>Doğrulanmış istek bağlamı; <see cref="OhvpsMiddleware"/> doldurur.</summary>
public sealed class OhvpsContext
{
    public string RequestId { get; set; } = "";
    public string GroupId { get; set; } = "";
    public TppRegistration Tpp { get; set; } = null!;
    public bool InitiatedByUser { get; set; }
    public string? AccessToken { get; set; }

    /// <summary>İmza doğrulaması ve idempotency için gövdenin geldiği gibi hali.</summary>
    public byte[] Body { get; set; } = [];

    public T ReadBody<T>()
        where T : class
    {
        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<T>(Body, OhvpsJson.Options)
                ?? throw new OhvpsException(OhvpsError.InvalidFormat, [FieldError.Missing("body")]);
        }
        catch (System.Text.Json.JsonException e)
        {
            var field = e.Path is { Length: > 2 } path ? path[2..] : "body";
            throw OhvpsException.InvalidField(field, "biçimi hatalı", "has an invalid format");
        }
    }
}
