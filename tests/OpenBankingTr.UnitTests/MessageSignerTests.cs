using System.Security.Cryptography;
using System.Text;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using OpenBankingTr.Protocol;

namespace OpenBankingTr.UnitTests;

public sealed class MessageSignerTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2027, 3, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly byte[] Body = Encoding.UTF8.GetBytes("""{"rizaNo":"1","ad":"Ayşe"}""");
    private readonly RSA _key = RSA.Create(2048);

    [Fact]
    public async Task Signature_covers_the_exact_bytes()
    {
        var signature = MessageSigner.Sign(Body, _key, "https://tpp.example", Now);

        Assert.True(await MessageSigner.VerifyAsync(signature, Body, _key, Now));
        Assert.False(await MessageSigner.VerifyAsync(signature, Encoding.UTF8.GetBytes("""{"rizaNo":"2","ad":"Ayşe"}"""), _key, Now));
    }

    [Fact]
    public void Token_has_the_claims_required_by_the_standard()
    {
        var jwt = new JsonWebToken(MessageSigner.Sign(Body, _key, "https://tpp.example", Now));

        Assert.Equal("RS256", jwt.Alg);
        Assert.Equal("https://tpp.example", jwt.Issuer);
        Assert.Equal(Now.AddMinutes(-5).ToUnixTimeSeconds(), jwt.GetPayloadValue<long>("iat"));
        Assert.Equal(Now.AddMinutes(60).ToUnixTimeSeconds(), jwt.GetPayloadValue<long>("exp"));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Body)), jwt.GetPayloadValue<string>("body"));
    }

    [Fact]
    public async Task Another_key_is_rejected()
    {
        using var other = RSA.Create(2048);
        Assert.False(await MessageSigner.VerifyAsync(MessageSigner.Sign(Body, other, "x", Now), Body, _key, Now));
    }

    [Theory]
    [InlineData(61, true)]
    [InlineData(63, false)]
    public async Task Expired_signature_is_rejected_after_clock_skew(int minutesLater, bool valid)
    {
        var signature = MessageSigner.Sign(Body, _key, "x", Now);
        Assert.Equal(valid, await MessageSigner.VerifyAsync(signature, Body, _key, Now.AddMinutes(minutesLater)));
    }

    [Fact]
    public async Task Unsigned_and_symmetric_tokens_are_rejected()
    {
        var claims = $$"""{"iss":"x","iat":{{Now.ToUnixTimeSeconds()}},"exp":{{Now.AddHours(1).ToUnixTimeSeconds()}},"body":"{{MessageSigner.Hash(Body)}}"}""";
        var unsigned = $"{Base64UrlEncoder.Encode("""{"alg":"none"}""")}.{Base64UrlEncoder.Encode(claims)}.";

        // Klasik "algoritma karıştırma": açık anahtar metni HMAC sırrı olarak kullanılır.
        var secret = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_key.ExportSubjectPublicKeyInfoPem()));
        var symmetric = new JsonWebTokenHandler().CreateToken(claims, new SigningCredentials(secret, SecurityAlgorithms.HmacSha256));

        Assert.False(await MessageSigner.VerifyAsync(unsigned, Body, _key, Now));
        Assert.False(await MessageSigner.VerifyAsync(symmetric, Body, _key, Now));
        Assert.False(await MessageSigner.VerifyAsync("garbage", Body, _key, Now));
    }

    public void Dispose() => _key.Dispose();
}
