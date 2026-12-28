using System.Net;
using OpenBankingTr.IntegrationTests.Infrastructure;
using OpenBankingTr.Protocol;

namespace OpenBankingTr.IntegrationTests;

public sealed class AccountInformationTests(PostgresFixture postgres) : BankTest(postgres)
{
    private const string March = "hesapIslemBslTrh=2027-02-10T00:00:00%2B03:00&hesapIslemBtsTrh=2027-03-10T00:00:00%2B03:00";
    private const string OneDay = "hesapIslemBslTrh=2027-03-08T00:00:00%2B03:00&hesapIslemBtsTrh=2027-03-09T00:00:00%2B03:00";

    [Fact]
    public async Task Customer_shares_only_the_selected_accounts()
    {
        var consent = await Tpp.CreateConsentAsync();
        using var browser = OpenBrowser();
        await browser.GoAsync(consent.Gkd.HhsYonAdr!);
        await browser.LoginAsync("10000001");
        var accounts = browser.AccountCheckboxes();
        Assert.Equal(3, accounts.Length);
        await browser.SubmitAsync("Onayla ve paylaş", accounts[0]);
        var token = (await Tpp.RedeemAsync(consent.RzBlg.RizaNo, browser.RedirectQuery()["yetKod"]!)).Read<ErisimBelirteci>().Belirtec;

        var shared = Assert.Single((await Tpp.GetAsync("/hesaplar", token)).Read<List<HesapBilgileri>>());
        Assert.Equal(accounts[0].Value, shared.HspTml.HspRef);
        Assert.Single((await Tpp.GetAsync("/bakiye", token)).Read<List<BakiyeBilgileri>>());

        foreach (var path in new[] { "", "/bakiye", $"/islemler?{March}" })
        {
            Assert.Equal(HttpStatusCode.OK, (await Tpp.GetAsync($"/hesaplar/{accounts[0].Value}{path}", token)).Status);
            (await Tpp.GetAsync($"/hesaplar/{accounts[1].Value}{path}", token)).AssertError(OhvpsError.NotFound);
        }
    }

    [Fact]
    public async Task Balances_follow_the_standard_format()
    {
        var token = (await ConnectAsync()).Token.Belirtec;
        var balances = (await Tpp.GetAsync("/bakiye?srlmYon=Y", token)).Read<List<BakiyeBilgileri>>().ConvertAll(x => x.Bky);
        Assert.Equal(["48250.75", "1840.20", "-2310.40"], balances.Select(x => x.BkyTtr));
        Assert.Equal("1500.00", balances[0].BlkTtr);
        Assert.Equal(new KrediliHesap("20000.00", "0"), balances[2].KrdHsp);
    }

    [Fact]
    public async Task Permissions_limit_the_answer()
    {
        var token = (await ConnectAsync(Tpp.NewRequest("01", "04"))).Token.Belirtec;
        var account = (await Tpp.GetAsync("/hesaplar?srlmYon=Y", token)).Read<List<HesapBilgileri>>()[0];
        Assert.Null(account.HspDty);
        (await Tpp.GetAsync("/bakiye", token)).AssertError(OhvpsError.PermissionNotGranted);

        var transactions = (await Tpp.GetAsync($"/hesaplar/{account.HspTml.HspRef}/islemler?{March}", token)).Read<IslemBilgileri>();
        Assert.NotEmpty(transactions.Isller);
        Assert.All(transactions.Isller, x => Assert.Null(x.IslDty));
    }

    [Fact]
    public async Task Details_are_masked()
    {
        var token = (await ConnectAsync()).Token.Belirtec;
        var all = await ReadAllAsync(token, March);
        Assert.All(all, x => Assert.DoesNotContain("komisyon", x.IslDty!.IslAcklm, StringComparison.OrdinalIgnoreCase));
        var iban = all.Select(x => x.IslDty!.KrsTrf?.KrsMskIban).First(x => x is not null);
        Assert.Matches(@"^TR\d{2}\*{18}\d{4}$", iban);
    }

    [Fact]
    public async Task Pages_cover_every_transaction_once_and_balances_add_up()
    {
        var token = (await ConnectAsync()).Token.Belirtec;
        var accountRef = await FirstAccountAsync(token);
        var path = $"/hesaplar/{accountRef}/islemler?{March}&syfKytSayi=7&srlmYon=Y";
        var rows = new List<IslemTemel>();
        int total;
        for (var page = 1; ; page++)
        {
            var response = await Tpp.GetAsync($"{path}&syfNo={page}", token);
            total = int.Parse(response.Headers[OhvpsHeaders.TotalCount], System.Globalization.CultureInfo.InvariantCulture);
            var link = response.Headers["Link"];
            Assert.Equal(page > 1, link.Contains("rel=\"prev\"", StringComparison.Ordinal));
            rows.AddRange(response.Read<IslemBilgileri>().Isller.Select(x => x.IslTml));
            if (!link.Contains("rel=\"next\"", StringComparison.Ordinal))
            {
                break;
            }
        }

        Assert.True(total > 7);
        Assert.Equal(total, rows.Count);
        Assert.Equal(total, rows.Select(x => x.IslNo).Distinct().Count());
        Assert.Equal(rows.Select(x => x.IslGrckZaman).Order(), rows.Select(x => x.IslGrckZaman));
        for (var i = 1; i < rows.Count; i++)
        {
            var amount = Parse(rows[i].IslTtr) * (rows[i].BrcAlc == "A" ? 1 : -1);
            Assert.Equal(Parse(rows[i - 1].GnclBky) + amount, Parse(rows[i].GnclBky));
        }

        static decimal Parse(string text) => decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
    }

    [Fact]
    public async Task Filters_apply()
    {
        var token = (await ConnectAsync()).Token.Belirtec;
        var rows = await ReadAllAsync(token, $"{March}&brcAlc=B&minIslTtr=100&mksIslTtr=1000");
        Assert.NotEmpty(rows);
        Assert.All(rows, x =>
        {
            Assert.Equal("B", x.IslTml.BrcAlc);
            Assert.InRange(decimal.Parse(x.IslTml.IslTtr, System.Globalization.CultureInfo.InvariantCulture), 100m, 1000m);
        });
    }

    [Theory]
    [InlineData("syfNo=0", "syfNo")]
    [InlineData("syfKytSayi=101", "syfKytSayi")]
    [InlineData("srlmKrtr=bakiye", "srlmKrtr")]
    [InlineData("srlmYon=X", "srlmYon")]
    [InlineData("brcAlc=X", "brcAlc")]
    [InlineData("minIslTtr=-5", "minIslTtr")]
    public async Task Bad_query_parameters_are_named(string parameter, string field)
    {
        var token = (await ConnectAsync()).Token.Belirtec;
        var response = await Tpp.GetAsync($"/hesaplar/{await FirstAccountAsync(token)}/islemler?{March}&{parameter}", token);
        response.AssertError(OhvpsError.InvalidFormat);
        Assert.Equal(field, Assert.Single(response.Read<OhvpsErrorBody>().FieldErrors!).Field);
    }

    [Fact]
    public async Task Corporate_queries_are_limited_to_a_week()
    {
        var token = (await ConnectAsync(Tpp.NewCorporateRequest(), "10000003")).Token.Belirtec;
        var accountRef = await FirstAccountAsync(token);
        (await Tpp.GetAsync($"/hesaplar/{accountRef}/islemler?{March}", token)).AssertError(OhvpsError.InvalidStartEndTime);
        Assert.Equal(HttpStatusCode.OK, (await Tpp.GetAsync($"/hesaplar/{accountRef}/islemler?{OneDay}", token)).Status);
    }

    [Fact]
    public async Task Automatic_queries_are_limited_per_day_and_failures_do_not_count()
    {
        var (consentNo, first) = await ConnectAsync();
        var accountRef = await FirstAccountAsync(first.Belirtec);
        var path = $"/hesaplar/{accountRef}/islemler?{OneDay}";
        (await QueryAsync($"/hesaplar/{accountRef}/islemler?{March}")).AssertError(OhvpsError.InvalidStartEndTime);

        // Aynı anda 10 istek: tam 4'ü geçer.
        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => QueryAsync(path)));
        Assert.Equal(4, responses.Count(x => x.Status == HttpStatusCode.OK));
        var rejected = responses.First(x => x.Status != HttpStatusCode.OK);
        rejected.AssertError(OhvpsError.ExceededRate);
        Assert.Equal("43200", rejected.Headers[OhvpsHeaders.RateLimitReset]); // TR 12:00'den gece yarısına
        Assert.Equal("0", rejected.Headers[OhvpsHeaders.RateLimitRemaining]);

        Assert.Equal(HttpStatusCode.OK, (await QueryAsync($"{path}&syfNo=2")).Status); // sonraki sayfa sayılmaz
        Assert.Equal(HttpStatusCode.OK, (await Tpp.GetAsync(path, first.Belirtec)).Status); // müşteri ekrandaysa sınır yok

        Bank.Clock.Advance(TimeSpan.FromHours(12));
        Tpp.ForgetGatewayToken();
        Assert.Equal(HttpStatusCode.OK, (await QueryAsync(path)).Status);
        Assert.NotNull(consentNo);

        Task<TppResponse> QueryAsync(string query) => Tpp.GetAsync(query, first.Belirtec, automatic: true);
    }

    private async Task<string> FirstAccountAsync(string token) =>
        (await Tpp.GetAsync("/hesaplar?srlmYon=Y", token)).Read<List<HesapBilgileri>>()[0].HspTml.HspRef;

    private async Task<List<Islem>> ReadAllAsync(string token, string query) =>
        [.. (await Tpp.GetAsync($"/hesaplar/{await FirstAccountAsync(token)}/islemler?{query}", token)).Read<IslemBilgileri>().Isller];
}
