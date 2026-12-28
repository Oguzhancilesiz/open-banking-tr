using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using OpenBankingTr.Bank;
using OpenBankingTr.Bank.Data;

namespace OpenBankingTr.IntegrationTests.Infrastructure;

public sealed class BankFactory(string connectionString, int loginsPerMinute) : WebApplicationFactory<BankApp>
{
    public const string Address = "http://bank.test";
    public const string RedirectUri = "http://tpp.test/baglan/donus";

    public FakeTimeProvider Clock { get; } = new(PostgresFixture.StartTime);

    public async Task<T> QueryAsync<T>(Func<BankDbContext, Task<T>> query)
    {
        await using var scope = Services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<BankDbContext>());
    }

    public async Task RunHousekeepingAsync()
    {
        await using var scope = Services.CreateAsyncScope();
        await Housekeeping.RunOnceAsync(scope.ServiceProvider, Clock.GetUtcNow(), CancellationToken.None);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Test");
        builder.UseSetting("ConnectionStrings:Bank", connectionString);
        builder.UseSetting("Bank:PublicBaseUrl", Address);
        builder.UseSetting("Bank:SecretsPath", TestSecrets.BankPath);
        builder.UseSetting("Bank:ShowOtpOnScreen", "true");
        builder.UseSetting("Bank:CredentialAttemptsPerMinute", loginsPerMinute.ToString(System.Globalization.CultureInfo.InvariantCulture));
        AddTpp(0, "9901", "Hesap Cüzdanı", "hesap_bilgisi");
        AddTpp(1, "9902", "Diğer Uygulama", "hesap_bilgisi");
        AddTpp(2, "9903", "Rolsüz Uygulama", "odeme_emri");

        builder.ConfigureLogging(logging => logging.ClearProviders());
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Clock);
            // Testler zamanlayıcıyı beklemez, temizliği kendileri çağırır.
            services.Remove(services.Single(x => x.ImplementationType == typeof(Housekeeping) && x.ServiceType == typeof(IHostedService)));
        });

        void AddTpp(int index, string code, string name, string role)
        {
            builder.UseSetting($"Bank:Tpps:{index}:Code", code);
            builder.UseSetting($"Bank:Tpps:{index}:Name", name);
            builder.UseSetting($"Bank:Tpps:{index}:ClientId", $"client-{code}");
            builder.UseSetting($"Bank:Tpps:{index}:Roles:0", role);
            builder.UseSetting($"Bank:Tpps:{index}:RedirectUris:0", RedirectUri);
        }
    }
}
