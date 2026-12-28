using System.Text.Json;
using Microsoft.Extensions.Options;
using OpenBankingTr.Bank.Security;
using OpenBankingTr.Protocol;

namespace OpenBankingTr.Bank.Api;

/// <summary>Gövdeyi bir kez byte dizisine çevirir; imzalanan ile gönderilen aynı byte'lardır.</summary>
public sealed class OhvpsResult(int statusCode, byte[]? body, bool sign) : IResult
{
    public OhvpsResult(int statusCode, object? value, bool sign)
        : this(statusCode, value is null ? null : JsonSerializer.SerializeToUtf8Bytes(value, value.GetType(), OhvpsJson.Options), sign)
    {
    }

    public int StatusCode { get; } = statusCode;

    public byte[]? Body { get; } = body;

    public static OhvpsResult Ok(object value) => new(StatusCodes.Status200OK, value, sign: false);

    public static OhvpsResult SignedOk(object value) => new(StatusCodes.Status200OK, value, sign: true);

    public static OhvpsResult SignedCreated(object value) => new(StatusCodes.Status201Created, value, sign: true);

    public static OhvpsResult NoContent() => new(StatusCodes.Status204NoContent, body: null, sign: false);

    public async Task ExecuteAsync(HttpContext httpContext)
    {
        var response = httpContext.Response;
        response.StatusCode = StatusCode;
        if (Body is null)
        {
            return;
        }

        if (sign)
        {
            var services = httpContext.RequestServices;
            var issuer = services.GetRequiredService<IOptions<BankOptions>>().Value.PublicBaseUrl;
            response.Headers[OhvpsHeaders.JwsSignature] = MessageSigner.Sign(
                Body, services.GetRequiredService<KeyStore>().SigningKey, issuer, services.GetRequiredService<TimeProvider>().GetUtcNow());
        }

        response.ContentType = "application/json";
        response.ContentLength = Body.Length;
        await response.Body.WriteAsync(Body, httpContext.RequestAborted);
    }
}
