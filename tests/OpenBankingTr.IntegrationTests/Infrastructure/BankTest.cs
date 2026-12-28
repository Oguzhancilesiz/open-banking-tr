using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using OpenBankingTr.Protocol;

namespace OpenBankingTr.IntegrationTests.Infrastructure;

/// <summary>Her test kendi veritabanı kopyasında ve kendi banka sürecinde çalışır.</summary>
public abstract class BankTest(PostgresFixture postgres) : IAsyncLifetime
{
    private string _connectionString = "";

    protected BankFactory Bank { get; private set; } = null!;

    protected TppClient Tpp { get; private set; } = null!;

    protected static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    protected virtual int LoginsPerMinute => 10_000;

    public virtual async ValueTask InitializeAsync()
    {
        _connectionString = await postgres.CreateDatabaseAsync();
        Bank = new BankFactory(_connectionString, LoginsPerMinute);
        Tpp = new TppClient(Bank, "9901", TestSecrets.TppKey, TestSecrets.ClientSecret);
    }

    public virtual async ValueTask DisposeAsync()
    {
        await Bank.DisposeAsync();
        await postgres.DropDatabaseAsync(_connectionString);
        GC.SuppressFinalize(this);
    }

    protected Browser OpenBrowser() => new(Bank.CreateClient(new WebApplicationFactoryClientOptions
    {
        AllowAutoRedirect = false,
        BaseAddress = new Uri(BankFactory.Address),
    }));

    /// <summary>Rıza oluşturur, banka ekranında onaylar ve yetkilendirme kodunu döner.</summary>
    protected async Task<(string ConsentNo, string Code)> AuthorizeAsync(HesapBilgisiRizasiIstegi? request = null, string customerNo = "10000001")
    {
        var consent = await Tpp.CreateConsentAsync(request);
        using var browser = OpenBrowser();
        var query = await browser.ApproveAsync(consent, customerNo);
        Assert.Equal("Y", query["rizaDrm"]);
        return (consent.RzBlg.RizaNo, query["yetKod"]!);
    }

    protected async Task<(string ConsentNo, ErisimBelirteci Token)> ConnectAsync(
        HesapBilgisiRizasiIstegi? request = null, string customerNo = "10000001")
    {
        var (consentNo, code) = await AuthorizeAsync(request, customerNo);
        var response = await Tpp.RedeemAsync(consentNo, code);
        Assert.Equal(HttpStatusCode.OK, response.Status);
        return (consentNo, response.Read<ErisimBelirteci>());
    }

    protected async Task AssertConsentAsync(string consentNo, string status, string? cancelCode = null)
    {
        var consent = (await Tpp.GetAsync($"/hesap-bilgisi-rizasi/{consentNo}")).Read<HesapBilgisiRizasi>().RzBlg;
        Assert.Equal((status, cancelCode), (consent.RizaDrm, consent.RizaIptDtyKod));
    }
}
