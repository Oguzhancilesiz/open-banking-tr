using System.Net;
using OpenBankingTr.IntegrationTests.Infrastructure;
using OpenBankingTr.Protocol;

namespace OpenBankingTr.IntegrationTests;

/// <summary>Bankanın giriş, şifre ve onay ekranları (bölüm 5.4 kontrolleri).</summary>
public sealed class StrongAuthenticationTests(PostgresFixture postgres) : BankTest(postgres)
{
    [Fact]
    public async Task Customer_can_decline()
    {
        var consent = await Tpp.CreateConsentAsync();
        using var browser = await LoginAsync(consent, "10000001");
        await browser.SubmitAsync("Vazgeç");
        var query = browser.RedirectQuery();
        Assert.Equal(("I", "13", "state-123"), (query["rizaDrm"], query["rizaIptDtyKod"], query["drmKod"]));
        Assert.False(query.ContainsKey("yetKod"));
        await AssertConsentAsync(consent.RzBlg.RizaNo, "I", "13");
    }

    [Theory]
    [InlineData("10000003", "08")] // başka müşteri giriş yaptı
    public async Task Identity_must_match(string customerNo, string cancelCode) =>
        await AssertCancelledAsync(await Tpp.CreateConsentAsync(), customerNo, cancelCode);

    [Fact]
    public async Task Customer_without_an_open_account_is_reported() =>
        await AssertCancelledAsync(
            await Tpp.CreateConsentAsync(Tpp.NewRequest() with { Kmlk = new Kimlik { KmlkTur = "M", KmlkVrs = "10000002", OhkTur = "B" } }),
            "10000002", "09");

    [Fact]
    public async Task Company_user_needs_authority() =>
        await AssertCancelledAsync(await Tpp.CreateConsentAsync(Tpp.NewCorporateRequest("10000000146")), "10000001", "11");

    [Fact]
    public async Task Reusing_the_link_cancels_an_active_consent_only_for_its_owner()
    {
        var consent = await Tpp.CreateConsentAsync();
        using (var first = OpenBrowser())
        {
            await first.ApproveAsync(consent, "10000001");
        }

        using (var stranger = await LoginAsync(consent, "10000003"))
        {
            Assert.Null(stranger.ExternalRedirect);
            Assert.Contains("artık geçerli değil", stranger.Text, StringComparison.Ordinal);
        }

        await AssertConsentAsync(consent.RzBlg.RizaNo, "Y");
        await AssertCancelledAsync(consent, "10000001", "07");
    }

    [Fact]
    public async Task Foreign_account_ids_in_the_form_are_ignored()
    {
        var consent = await Tpp.CreateConsentAsync();
        using var browser = await LoginAsync(consent, "10000001");
        await browser.SubmitAsync("Onayla ve paylaş", ("AccountIds", "000003ed-0900-4001-8000-000000000001"));
        Assert.Null(browser.ExternalRedirect);
        await browser.SubmitAsync("Onayla ve paylaş");
        Assert.Contains("En az bir hesap", browser.Text, StringComparison.Ordinal);
        await AssertConsentAsync(consent.RzBlg.RizaNo, "B");
    }

    [Fact]
    public async Task Approval_after_five_minutes_is_refused()
    {
        var consent = await Tpp.CreateConsentAsync();
        using var browser = await LoginAsync(consent, "10000001");
        var accounts = browser.AccountCheckboxes();
        Bank.Clock.Advance(TimeSpan.FromMinutes(5));
        await browser.SubmitAsync("Onayla ve paylaş", accounts);
        Assert.Null(browser.ExternalRedirect);
        Assert.Contains("artık geçerli değil", browser.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Five_wrong_passwords_lock_the_customer()
    {
        using var browser = OpenBrowser();
        await browser.GoAsync("/gkd/giris");
        for (var i = 0; i < 5; i++)
        {
            await browser.LoginAsync("10000001", "wrong");
            Assert.Contains("hatalı", browser.Text, StringComparison.Ordinal);
        }

        await browser.LoginAsync("10000001");
        Assert.Contains("hatalı", browser.Text, StringComparison.Ordinal); // doğru parola da kilidi açmaz

        Bank.Clock.Advance(TimeSpan.FromMinutes(15));
        await browser.LoginAsync("10000001");
        Assert.Contains("Rızalarım", browser.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Otp_allows_three_attempts()
    {
        using var browser = OpenBrowser();
        await browser.GoAsync("/gkd/giris");
        await browser.SubmitAsync("Devam et", ("CustomerNo", "10000001"), ("Password", "Demo1234!"));
        var otp = browser.Page.QuerySelector("#demo-otp")!.TextContent;
        var wrong = otp == "000000" ? "000001" : "000000";
        await browser.SubmitAsync("Doğrula", ("Otp", wrong));
        await browser.SubmitAsync("Doğrula", ("Otp", wrong));
        Assert.Contains("Şifre hatalı", browser.Text, StringComparison.Ordinal);
        await browser.SubmitAsync("Doğrula", ("Otp", wrong));
        Assert.Contains("Giriş yap", browser.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Otp_expires_after_two_minutes()
    {
        using var browser = OpenBrowser();
        await browser.GoAsync("/gkd/giris");
        await browser.SubmitAsync("Devam et", ("CustomerNo", "10000001"), ("Password", "Demo1234!"));
        var otp = browser.Page.QuerySelector("#demo-otp")!.TextContent;
        Bank.Clock.Advance(TimeSpan.FromMinutes(2));
        await browser.SubmitAsync("Doğrula", ("Otp", otp));
        Assert.Contains("Giriş yap", browser.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Password_alone_does_not_open_the_approval_page()
    {
        var consent = await Tpp.CreateConsentAsync();
        using var browser = OpenBrowser();
        await browser.GoAsync(consent.Gkd.HhsYonAdr!);
        await browser.SubmitAsync("Devam et", ("CustomerNo", "10000001"), ("Password", "Demo1234!"));
        await browser.GoAsync("/gkd/onay");
        Assert.Equal("/gkd/giris", browser.Address.AbsolutePath);
        await browser.GoAsync("/rizalarim");
        Assert.Equal("/gkd/giris", browser.Address.AbsolutePath);
    }

    [Fact]
    public async Task Customer_cancels_at_the_bank_and_access_stops()
    {
        var (consentNo, token) = await ConnectAsync();
        using var browser = OpenBrowser();
        await browser.GoAsync("/gkd/giris");
        await browser.LoginAsync("10000001");
        Assert.Contains("Hesap Cüzdanı", browser.Text, StringComparison.Ordinal);
        await browser.SubmitAsync("Paylaşımı iptal et");
        Assert.Contains("uygulama yok", browser.Text, StringComparison.Ordinal);

        await AssertConsentAsync(consentNo, "I", "02");
        (await Tpp.GetAsync("/hesaplar", token.Belirtec)).AssertError(OhvpsError.ConsentRevoked);
    }

    [Fact]
    public async Task Another_customers_consent_cannot_be_cancelled()
    {
        var (consentNo, _) = await ConnectAsync();
        await ConnectAsync(Tpp.NewCorporateRequest(), "10000003");
        using var browser = OpenBrowser();
        await browser.GoAsync("/gkd/giris");
        await browser.LoginAsync("10000003");
        await browser.SubmitAsync("Paylaşımı iptal et", ("id", consentNo));
        Assert.Equal(HttpStatusCode.NotFound, browser.LastResponse.StatusCode);
        await AssertConsentAsync(consentNo, "K");
    }

    [Fact]
    public async Task Forms_need_an_antiforgery_token()
    {
        using var http = Bank.CreateClient();
        using var form = new FormUrlEncodedContent([KeyValuePair.Create("CustomerNo", "10000001")]);
        using var response = await http.PostAsync("/gkd/giris", form, Cancellation);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Pages_cannot_be_framed()
    {
        using var browser = OpenBrowser();
        await browser.GoAsync("/gkd/giris");
        var policy = browser.LastResponse.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("frame-ancestors 'none'", policy, StringComparison.Ordinal);
        Assert.Contains("form-action 'self' http://tpp.test", policy, StringComparison.Ordinal);
    }

    private async Task<Browser> LoginAsync(HesapBilgisiRizasi consent, string customerNo)
    {
        var browser = OpenBrowser();
        await browser.GoAsync(consent.Gkd.HhsYonAdr!);
        await browser.LoginAsync(customerNo);
        return browser;
    }

    private async Task AssertCancelledAsync(HesapBilgisiRizasi consent, string customerNo, string cancelCode)
    {
        using var browser = await LoginAsync(consent, customerNo);
        var query = browser.RedirectQuery();
        Assert.Equal(("I", cancelCode), (query["rizaDrm"], query["rizaIptDtyKod"]));
        await AssertConsentAsync(consent.RzBlg.RizaNo, "I", cancelCode);
    }
}

public sealed class LoginRateLimitTests(PostgresFixture postgres) : BankTest(postgres)
{
    protected override int LoginsPerMinute => 3;

    [Fact]
    public async Task Too_many_attempts_from_one_address_are_rejected()
    {
        using var http = Bank.CreateClient();
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 4; i++)
        {
            using var response = await http.GetAsync(new Uri("/gkd/giris", UriKind.Relative), Cancellation);
            statuses.Add(response.StatusCode);
        }

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests], statuses);
    }
}
