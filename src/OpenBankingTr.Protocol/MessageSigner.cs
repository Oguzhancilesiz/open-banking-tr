using System.Security.Cryptography;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace OpenBankingTr.Protocol;

/// <summary>
/// EK-5 mesaj imzalama: gövdenin SHA-256 özeti "body" alanında, RS256 imzalı bir JWT ile taşınır.
/// Gövde imzalandığı ve gönderildiği haliyle (byte byte) doğrulanır, yeniden serileştirilmez.
/// </summary>
public static class MessageSigner
{
    private const string BodyClaim = "body";
    private static readonly TimeSpan ClockSkew = TimeSpan.FromMinutes(2);
    private static readonly JsonWebTokenHandler Handler = new() { SetDefaultTimesOnTokenCreation = false };

    public static string Sign(ReadOnlySpan<byte> body, RSA privateKey, string issuer, DateTimeOffset now) =>
        CreateToken(new Dictionary<string, object> { [BodyClaim] = Hash(body) }, privateKey, issuer, now);

    /// <summary>PSU-Fraud-Check gibi, gövdeye bağlı olmayan imzalı alanlar için.</summary>
    public static string CreateToken(
        IDictionary<string, object> claims, RSA privateKey, string issuer, DateTimeOffset now)
    {
        var allClaims = new Dictionary<string, object>(claims)
        {
            // Standart: iat sunucu saatinden 5 dakika önce, exp 60 dakika sonra.
            [JwtRegisteredClaimNames.Iss] = issuer,
            [JwtRegisteredClaimNames.Iat] = now.AddMinutes(-5).ToUnixTimeSeconds(),
            [JwtRegisteredClaimNames.Exp] = now.AddMinutes(60).ToUnixTimeSeconds(),
        };

        return Handler.CreateToken(new SecurityTokenDescriptor
        {
            Claims = allClaims,
            SigningCredentials = new SigningCredentials(ToKey(privateKey), SecurityAlgorithms.RsaSha256),
        });
    }

    public static async Task<bool> VerifyAsync(
        string signature, ReadOnlyMemory<byte> body, RSA publicKey, DateTimeOffset now)
    {
        var claims = await ReadTokenAsync(signature, publicKey, now);
        return claims is not null
            && claims.TryGetValue(BodyClaim, out var claim)
            && claim is string hash
            && string.Equals(hash, Hash(body.Span), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Geçerli bir JWT'nin alanlarını döner; imza, algoritma veya süre hatalıysa null.</summary>
    public static async Task<IDictionary<string, object>?> ReadTokenAsync(string token, RSA publicKey, DateTimeOffset now)
    {
        var result = await Handler.ValidateTokenAsync(token, new TokenValidationParameters
        {
            IssuerSigningKey = ToKey(publicKey),
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256], // "none" ve HS256 karıştırma saldırılarına kapalı
            RequireSignedTokens = true,
            RequireExpirationTime = true,
            ValidateAudience = false,
            ValidateIssuer = false, // Kurum, X-TPP-Code / X-ASPSP-Code'a kayıtlı açık anahtarla tanınır
            LifetimeValidator = (_, expires, _, _) => expires is { } exp && exp > (now - ClockSkew).UtcDateTime,
        });

        return result.IsValid
            && result.Claims.ContainsKey(JwtRegisteredClaimNames.Iss)
            && result.SecurityToken is JsonWebToken jwt
            && jwt.TryGetPayloadValue<long>(JwtRegisteredClaimNames.Iat, out var issuedAt)
            && issuedAt <= (now + ClockSkew).ToUnixTimeSeconds()
                ? result.Claims
                : null;
    }

    public static string Hash(ReadOnlySpan<byte> body) => Convert.ToHexStringLower(SHA256.HashData(body));

    // İmza sağlayıcısı önbelleği kapalı: anahtar yenilendiğinde eski RSA nesnesi kullanılmaz.
    private static RsaSecurityKey ToKey(RSA rsa) => new(rsa)
    {
        CryptoProviderFactory = new CryptoProviderFactory { CacheSignatureProviders = false },
    };
}
