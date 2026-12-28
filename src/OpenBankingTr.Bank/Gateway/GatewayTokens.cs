using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using OpenBankingTr.Bank.Security;
using OpenBankingTr.Protocol;

namespace OpenBankingTr.Bank.Gateway;

/// <summary>
/// BKM GEÇİT'in "İstemci Kimlik Bilgileri" adımının taklidi (OAuth2 client_credentials, RFC 6749 4.4).
/// Gerçek kurulumda bu uç bankada değil GEÇİT'te bulunur.
/// </summary>
public sealed class GatewayTokens(IOptions<BankOptions> options, KeyStore keys, TimeProvider clock)
{
    private const string Issuer = "mock-gecit";
    private const string ClientClaim = "client_id";
    private static readonly byte[] UnknownClientHash = SHA256.HashData(RandomNumberGenerator.GetBytes(32));

    public (string Token, TppRegistration Tpp)? Issue(string? clientId, string? clientSecret)
    {
        var tpp = options.Value.Tpps.FirstOrDefault(x => x.ClientId == clientId);
        var expected = tpp is null ? UnknownClientHash : keys.GetClientSecretHash(tpp.Code);
        var actual = SHA256.HashData(Encoding.UTF8.GetBytes(clientSecret ?? ""));
        if (!CryptographicOperations.FixedTimeEquals(expected, actual) || tpp is null)
        {
            return null;
        }

        var claims = new Dictionary<string, object> { [ClientClaim] = tpp.ClientId, ["scope"] = string.Join(' ', tpp.Roles) };
        return (MessageSigner.CreateToken(claims, keys.GatewayKey, Issuer, clock.GetUtcNow()), tpp);
    }

    public async Task<TppRegistration?> ValidateAsync(string token)
    {
        var claims = await MessageSigner.ReadTokenAsync(token, keys.GatewayKey, clock.GetUtcNow());
        return claims is not null && claims.TryGetValue(ClientClaim, out var clientId)
            ? options.Value.Tpps.FirstOrDefault(x => x.ClientId == (string)clientId)
            : null;
    }
}

public static class GatewayEndpoints
{
    public static void MapGateway(this IEndpointRouteBuilder app) =>
        app.MapPost(OhvpsPaths.GatewayToken, async (HttpContext http, GatewayTokens tokens) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            if (!http.Request.HasFormContentType)
            {
                return Results.Json(new { error = "invalid_request" }, statusCode: 400);
            }

            var form = await http.Request.ReadFormAsync(http.RequestAborted);
            if (form["grant_type"] != "client_credentials")
            {
                return Results.Json(new { error = "unsupported_grant_type" }, statusCode: 400);
            }

            return tokens.Issue(form["client_id"], form["client_secret"]) is { } issued
                ? Results.Json(new
                {
                    access_token = issued.Token,
                    token_type = "Bearer",
                    expires_in = 3600,
                    scope = string.Join(' ', issued.Tpp.Roles),
                })
                : Results.Json(new { error = "invalid_client" }, statusCode: 401);
        })
        .RequireRateLimiting(RateLimits.Credentials)
        .WithTags("GEÇİT (taklit)")
        .WithSummary("İstemci kimlik bilgileriyle GEÇİT belirteci alır (client_credentials)")
        .Accepts<GatewayTokenRequest>("application/x-www-form-urlencoded");

    private sealed record GatewayTokenRequest(string grant_type, string client_id, string client_secret);
}
