using System.Net;
using OpenBankingTr.IntegrationTests.Infrastructure;
using OpenBankingTr.Protocol;

namespace OpenBankingTr.IntegrationTests;

public sealed class TokenTests(PostgresFixture postgres) : BankTest(postgres)
{
    [Fact]
    public async Task Authorization_code_is_redeemed_once_even_in_parallel()
    {
        var (consentNo, code) = await AuthorizeAsync();
        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Tpp.RedeemAsync(consentNo, code)));
        Assert.Single(responses, x => x.Status == HttpStatusCode.OK);
        Assert.All(responses.Where(x => x.Status != HttpStatusCode.OK), x => x.AssertError(OhvpsError.ConsentMismatch));
    }

    [Fact]
    public async Task Code_expires_after_five_minutes()
    {
        var (consentNo, code) = await AuthorizeAsync();
        Bank.Clock.Advance(TimeSpan.FromMinutes(5));
        (await Tpp.RedeemAsync(consentNo, code)).AssertError(OhvpsError.ConsentRevoked);
        await AssertConsentAsync(consentNo, "I", "05");
    }

    [Fact]
    public async Task Waiting_consent_has_no_token()
    {
        var consent = await Tpp.CreateConsentAsync();
        (await Tpp.RedeemAsync(consent.RzBlg.RizaNo, "guess")).AssertError(OhvpsError.ConsentMismatch);
    }

    [Fact]
    public async Task Refresh_issues_a_new_access_token_with_the_same_refresh_token()
    {
        var (consentNo, token) = await ConnectAsync();
        Bank.Clock.Advance(TimeSpan.FromDays(1));
        Tpp.ForgetGatewayToken();
        (await Tpp.GetAsync("/hesaplar", token.Belirtec)).AssertError(OhvpsError.InvalidToken);

        var refreshed = (await Tpp.RefreshAsync(consentNo, token.YenilemeBelirteci)).Read<ErisimBelirteci>();
        Assert.NotEqual(token.Belirtec, refreshed.Belirtec);
        Assert.Equal(token.YenilemeBelirteci, refreshed.YenilemeBelirteci);
        Assert.Equal(HttpStatusCode.OK, (await Tpp.GetAsync("/hesaplar", refreshed.Belirtec)).Status);

        (await Tpp.RefreshAsync(consentNo, "guess")).AssertError(OhvpsError.InvalidToken);
        (await Tpp.RefreshAsync(consentNo, token.Belirtec)).AssertError(OhvpsError.InvalidToken); // erişim belirteci yenileyemez
        (await Tpp.GetAsync("/hesaplar", token.YenilemeBelirteci)).AssertError(OhvpsError.InvalidToken); // tersi de olmaz
    }

    [Theory]
    [InlineData(null, "H", "yet_kod")]
    [InlineData("x", "O", "yet_kod")]
    [InlineData("x", "H", "password")]
    [InlineData("x", "H", "yet_kod")]
    [InlineData("x", "H", "yenileme_belirteci")]
    public async Task Incomplete_token_requests_are_rejected(string? consentNo, string consentType, string grantType) =>
        (await Tpp.PostTokenAsync(new ErisimBelirteciIstegi { RizaNo = consentNo, RizaTip = consentType, YetTip = grantType }))
            .AssertError(OhvpsError.InvalidFormat);

    [Fact]
    public async Task Another_tpp_cannot_use_a_consent_code_or_token()
    {
        var other = new TppClient(Bank, "9902", TestSecrets.OtherTppKey, TestSecrets.OtherClientSecret);
        var (consentNo, code) = await AuthorizeAsync();
        (await other.RedeemAsync(consentNo, code)).AssertError(OhvpsError.NotFound);
        (await other.GetAsync($"/hesap-bilgisi-rizasi/{consentNo}")).AssertError(OhvpsError.NotFound);
        (await other.DeleteConsentAsync(consentNo)).AssertError(OhvpsError.NotFound);

        var token = (await Tpp.RedeemAsync(consentNo, code)).Read<ErisimBelirteci>();
        (await other.GetAsync("/hesaplar", token.Belirtec)).AssertError(OhvpsError.InvalidToken);
        (await other.RefreshAsync(consentNo, token.YenilemeBelirteci)).AssertError(OhvpsError.NotFound);
    }
}
