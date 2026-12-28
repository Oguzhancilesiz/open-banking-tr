using System.Net;
using System.Net.Http.Headers;
using System.Text;
using OpenBankingTr.IntegrationTests.Infrastructure;
using OpenBankingTr.Protocol;

namespace OpenBankingTr.IntegrationTests;

/// <summary>Başlık, imza ve GEÇİT belirteci kuralları.</summary>
public sealed class ProtocolTests(PostgresFixture postgres) : BankTest(postgres)
{
    [Fact]
    public async Task Response_is_signed_and_echoes_the_correlation_headers()
    {
        var response = await Tpp.PostConsentAsync(change: x =>
        {
            x.Headers.Remove(OhvpsHeaders.RequestId);
            x.Headers.Add(OhvpsHeaders.RequestId, "req-1");
        });
        Assert.Equal("req-1", response.Headers[OhvpsHeaders.RequestId]);
        Assert.Equal("9901", response.Headers[OhvpsHeaders.TppCode]);
        Assert.Equal("no-store", response.Headers["Cache-Control"]);
        await AssertSignedAsync(response);
    }

    [Fact]
    public async Task Errors_are_signed_too()
    {
        var response = await Tpp.GetAsync("/hesap-bilgisi-rizasi/yok");
        response.AssertError(OhvpsError.NotFound);
        await AssertSignedAsync(response);
    }

    [Fact]
    public async Task Changed_body_is_rejected() =>
        (await Tpp.PostConsentAsync(change: x =>
        {
            x.Content = new StringContent("{}", Encoding.UTF8, "application/json");
        })).AssertError(OhvpsError.InvalidSignature);

    [Fact]
    public async Task Missing_signature_is_rejected() =>
        (await Tpp.PostConsentAsync(change: x => x.Headers.Remove(OhvpsHeaders.JwsSignature))).AssertError(OhvpsError.MissingSignature);

    [Fact]
    public async Task Other_content_types_are_rejected() =>
        (await Tpp.PostConsentAsync(change: x => x.Content!.Headers.ContentType = new MediaTypeHeaderValue("text/plain")))
            .AssertError(OhvpsError.UnsupportedMediaType);

    [Fact]
    public async Task Malformed_and_oversized_bodies_are_rejected()
    {
        (await SendBodyAsync("{\"gkd\":")).AssertError(OhvpsError.InvalidFormat);
        (await SendBodyAsync("{\"gkd\":5}")).AssertError(OhvpsError.InvalidFormat);
        (await SendBodyAsync("null")).AssertError(OhvpsError.InvalidFormat);
        (await SendBodyAsync($"\"{new string('x', 70_000)}\"")).AssertError(OhvpsError.InvalidFormat);

        Task<TppResponse> SendBodyAsync(string body) => Tpp.PostConsentAsync(change: x =>
        {
            var bytes = Encoding.UTF8.GetBytes(body);
            x.Content = new ByteArrayContent(bytes);
            x.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            x.Headers.Remove(OhvpsHeaders.JwsSignature);
            x.Headers.Add(OhvpsHeaders.JwsSignature, MessageSigner.Sign(bytes, TestSecrets.TppKey, "x", Bank.Clock.GetUtcNow()));
        });
    }

    [Theory]
    [InlineData(OhvpsHeaders.RequestId)]
    [InlineData(OhvpsHeaders.GroupId)]
    [InlineData(OhvpsHeaders.AspspCode)]
    [InlineData(OhvpsHeaders.TppCode)]
    [InlineData(OhvpsHeaders.PsuInitiated)]
    [InlineData(OhvpsHeaders.PsuFraudCheck)]
    public async Task Required_headers_are_checked(string header)
    {
        var response = await Tpp.PostConsentAsync(change: x => x.Headers.Remove(header));
        response.AssertError(OhvpsError.InvalidFormat);
        Assert.Equal(header, Assert.Single(response.Read<OhvpsErrorBody>().FieldErrors!).Field);
    }

    [Fact]
    public async Task Fraud_check_must_be_signed_and_complete()
    {
        (await SendAsync(TestSecrets.OtherTppKey, TppClient.FraudFlags)).AssertError(OhvpsError.InvalidSignature);
        (await SendAsync(TestSecrets.TppKey, new Dictionary<string, object> { ["FirstLoginFlag"] = "9" }))
            .AssertError(OhvpsError.InvalidFormat);

        Task<TppResponse> SendAsync(System.Security.Cryptography.RSA key, Dictionary<string, object> flags) =>
            Tpp.PostConsentAsync(change: x => Replace(
                x, OhvpsHeaders.PsuFraudCheck, MessageSigner.CreateToken(flags, key, "x", Bank.Clock.GetUtcNow())));
    }

    [Fact]
    public async Task Gateway_token_decides_who_the_caller_is()
    {
        (await Tpp.PostConsentAsync(change: x => x.Headers.Authorization = null)).AssertError(OhvpsError.InvalidToken);
        (await Tpp.PostConsentAsync(change: x => x.Headers.Authorization = new("Bearer", "x"))).AssertError(OhvpsError.InvalidToken);
        (await Tpp.PostConsentAsync(change: x => Replace(x, OhvpsHeaders.TppCode, "9902"))).AssertError(OhvpsError.InvalidTpp);
        (await Tpp.PostConsentAsync(change: x => Replace(x, OhvpsHeaders.AspspCode, "9002"))).AssertError(OhvpsError.InvalidAspsp);

        var noRole = new TppClient(Bank, "9903", TestSecrets.OtherTppKey, TestSecrets.OtherClientSecret);
        (await noRole.PostConsentAsync()).AssertError(OhvpsError.InvalidTppRole);

        await Tpp.CreateConsentAsync();
        Bank.Clock.Advance(TimeSpan.FromMinutes(63));
        (await Tpp.PostConsentAsync()).AssertError(OhvpsError.InvalidToken);
    }

    [Fact]
    public async Task Gateway_rejects_a_wrong_client_secret()
    {
        using var response = await Tpp.RequestGatewayTokenAsync("wrong");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("http://tpp.test.evil.example/baglan/donus?drmKod=1")]
    [InlineData("http://tpp.test/baska?drmKod=1")]
    [InlineData("https://tpp.test/baglan/donus?drmKod=1")]
    [InlineData("http://user@tpp.test/baglan/donus?drmKod=1")]
    [InlineData("http://tpp.test/baglan/donus/../x?drmKod=1")]
    public async Task Redirect_address_must_be_registered(string address) =>
        (await Tpp.PostConsentAsync(Tpp.NewRequest() with { Gkd = new Gkd { YetYntm = "Y", YonAdr = address } }))
            .AssertError(OhvpsError.RedirectMismatch);

    [Fact]
    public async Task Unknown_customers_and_companies_are_reported()
    {
        (await SendIdentityAsync(new Kimlik { KmlkTur = "K", KmlkVrs = "11111111110", OhkTur = "B" })).AssertError(OhvpsError.CustomerNotFound);
        (await SendIdentityAsync(new Kimlik { KmlkTur = "K", KmlkVrs = "10000000382", OhkTur = "K", KrmKmlkTur = "V", KrmKmlkVrs = "9999999999" }))
            .AssertError(OhvpsError.CustomerNotFound);
        (await SendIdentityAsync(new Kimlik { KmlkTur = "K", KmlkVrs = "10000000382", OhkTur = "K", KrmKmlkTur = "M", KrmKmlkVrs = "10000001" }))
            .AssertError(OhvpsError.BusinessCustomerMismatch);

        Task<TppResponse> SendIdentityAsync(Kimlik identity) => Tpp.PostConsentAsync(Tpp.NewRequest() with { Kmlk = identity });
    }

    [Fact]
    public async Task Unknown_paths_and_methods_use_the_standard_error_body()
    {
        (await Tpp.GetAsync("/yok")).AssertError(OhvpsError.NotFound);
        (await Tpp.SendAsync(HttpMethod.Delete, $"{OhvpsPaths.AccountInformation}/hesaplar", null)).AssertError(OhvpsError.MethodNotAllowed);
    }

    private static void Replace(HttpRequestMessage message, string header, string value)
    {
        message.Headers.Remove(header);
        message.Headers.Add(header, value);
    }

    private async Task AssertSignedAsync(TppResponse response) => Assert.True(await MessageSigner.VerifyAsync(
        response.Headers[OhvpsHeaders.JwsSignature], response.Body, TestSecrets.BankKey, Bank.Clock.GetUtcNow()));
}
