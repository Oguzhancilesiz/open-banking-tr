using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using OpenBankingTr.IntegrationTests.Infrastructure;
using OpenBankingTr.Tpp;

namespace OpenBankingTr.IntegrationTests;

/// <summary>İki uygulama birlikte: kullanıcı YÖS'te başlar, bankada onaylar, YÖS'te hesaplarını görür.</summary>
public sealed class EndToEndTests(PostgresFixture postgres) : BankTest(postgres)
{
    private const string ConnectButton = "Örnek Bank hesabımı bağla";
    private TppFactory _app = null!;

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        _app = new TppFactory(Bank);
    }

    [Fact]
    public async Task Customer_connects_sees_accounts_and_disconnects()
    {
        using var wallet = OpenWallet();
        await ConnectWalletAsync(wallet);
        Assert.Contains("Maaş hesabım", wallet.Text, StringComparison.Ordinal);
        Assert.Contains("48.250,75 TRY", wallet.Text, StringComparison.Ordinal);

        await wallet.GoAsync(wallet.Page.QuerySelector("a.row")!.GetAttribute("href")!);
        Assert.Contains("28 günün hareketleri", wallet.Text, StringComparison.Ordinal);
        Assert.NotEmpty(wallet.Page.QuerySelectorAll(".amount"));

        // Belirteç süresi dolunca uygulama kendisi yeniler.
        Bank.Clock.Advance(TimeSpan.FromDays(2));
        await wallet.GoAsync("/");
        Assert.Contains("Maaş hesabım", wallet.Text, StringComparison.Ordinal);

        await wallet.SubmitAsync("Banka bağlantısını kaldır");
        Assert.Contains("Bankandaki hesapları tek yerde gör", wallet.Text, StringComparison.Ordinal);
        using var bank = OpenBrowser();
        await bank.GoAsync("/gkd/giris");
        await bank.LoginAsync("10000001");
        Assert.Contains("uygulama yok", bank.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Callback_from_another_browser_is_rejected()
    {
        using var victim = OpenWallet();
        using var attacker = OpenWallet();
        var callback = await ApproveInBankAsync(attacker);

        await victim.GoAsync(callback); // saldırgan kendi dönüş adresini kurbana tıklatır
        Assert.Contains("senin başlattığın bir bağlantıya ait değil", victim.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Maaş hesabım", victim.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Callback_works_once()
    {
        using var wallet = OpenWallet();
        var callback = await ApproveInBankAsync(wallet);
        await wallet.GoAsync(callback);
        Assert.Contains("Maaş hesabım", wallet.Text, StringComparison.Ordinal);
        await wallet.GoAsync(callback);
        Assert.Contains("senin başlattığın bir bağlantıya ait değil", wallet.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Consent_cancelled_at_the_bank_disconnects_the_app()
    {
        using var wallet = OpenWallet();
        await ConnectWalletAsync(wallet);
        using var bank = OpenBrowser();
        await bank.GoAsync("/gkd/giris");
        await bank.LoginAsync("10000001");
        await bank.SubmitAsync("Paylaşımı iptal et");

        await wallet.GoAsync("/");
        Assert.Contains("bankandan iptal edilmiş", wallet.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Maaş hesabım", wallet.Text, StringComparison.Ordinal);
    }

    public override async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        await base.DisposeAsync();
    }

    private Browser OpenWallet() => new(_app.CreateClient(new WebApplicationFactoryClientOptions
    {
        AllowAutoRedirect = false,
        BaseAddress = new Uri("http://tpp.test"),
    }));

    private async Task ConnectWalletAsync(Browser wallet) => await wallet.GoAsync(await ApproveInBankAsync(wallet));

    private async Task<string> ApproveInBankAsync(Browser wallet)
    {
        await wallet.GoAsync("/");
        await wallet.SubmitAsync(ConnectButton, ("CustomerType", "B"), ("NationalId", "10000000146"), ("Months", "3"));
        Assert.NotNull(wallet.ExternalRedirect);

        using var bank = OpenBrowser();
        await bank.GoAsync(wallet.ExternalRedirect.PathAndQuery);
        await bank.LoginAsync("10000001");
        await bank.SubmitAsync("Onayla ve paylaş", bank.AccountCheckboxes());
        return bank.ExternalRedirect!.PathAndQuery;
    }

    private sealed class TppFactory(BankFactory bank) : WebApplicationFactory<TppApp>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Test");
            builder.UseSetting("Tpp:PublicBaseUrl", "http://tpp.test");
            builder.UseSetting("Tpp:BankApiUrl", BankFactory.Address);
            builder.UseSetting("Tpp:ClientId", "client-9901");
            builder.UseSetting("Tpp:SecretsPath", TestSecrets.TppPath);
            builder.ConfigureLogging(logging => logging.ClearProviders());
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(bank.Clock);
                services.AddHttpClient(nameof(BankClient)).ConfigurePrimaryHttpMessageHandler(() => bank.Server.CreateHandler());
            });
        }
    }
}
