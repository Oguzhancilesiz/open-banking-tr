using System.Text.Encodings.Web;
using System.Text.Unicode;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.WebEncoders;
using OpenBankingTr.Bank;
using OpenBankingTr.Bank.Api;
using OpenBankingTr.Bank.Data;
using OpenBankingTr.Bank.Domain;
using OpenBankingTr.Bank.Gateway;
using OpenBankingTr.Bank.Sca;
using OpenBankingTr.Bank.Security;
using Scalar.AspNetCore;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(kestrel => kestrel.AddServerHeader = false);

var services = builder.Services;
services.AddOptions<BankOptions>().BindConfiguration(BankOptions.Section).ValidateDataAnnotations().ValidateOnStart();
services.AddDbContext<BankDbContext>((provider, options) =>
    options.UseNpgsql(provider.GetRequiredService<IConfiguration>().GetConnectionString("Bank")));
services.AddSingleton(TimeProvider.System);
services.AddSingleton<KeyStore>();
services.AddSingleton<GatewayTokens>();
services.AddSingleton<IPasswordHasher<Customer>, PasswordHasher<Customer>>();
services.AddMemoryCache();
services.AddHttpContextAccessor();
services.AddSingleton<DemoOtpInbox>();
services.AddSingleton<IOtpSender>(provider => provider.GetRequiredService<DemoOtpInbox>());
services.AddScoped<OhvpsContext>();
services.AddScoped<AuditLog>();
services.AddScoped<ConsentService>();
services.AddScoped<TokenService>();
services.AddScoped<AutomaticQueryLimiter>();
services.AddScoped<AccountQueries>();
services.AddScoped<ScaService>();
services.AddScoped<ConsentApproval>();
services.AddHostedService<Housekeeping>();
services.AddCredentialRateLimit(builder.Configuration.GetValue("Bank:CredentialAttemptsPerMinute", 30));
services.AddRazorPages();
services.Configure<WebEncoderOptions>(x => x.TextEncoderSettings = new TextEncoderSettings(UnicodeRanges.All));
services.AddOpenApi();
services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("database", tags: ["ready"]);

var dataProtection = services.AddDataProtection().SetApplicationName("OpenBankingTr.Bank");
if (builder.Configuration["Bank:DataProtectionPath"] is { Length: > 0 } keyPath)
{
    dataProtection.PersistKeysToFileSystem(new DirectoryInfo(keyPath));
}

var app = builder.Build();

app.UseBankSecurityHeaders();
app.UseWhen(
    http => http.Request.Path.StartsWithSegments("/ohvps"),
    ohvps => ohvps.UseMiddleware<OhvpsMiddleware>());
app.UseWhen(
    http => !http.Request.Path.StartsWithSegments("/ohvps"),
    web => web.UseExceptionHandler("/hata"));
app.UseRouting();
app.UseRateLimiter();

app.MapStaticAssets();
app.MapOhvps();
app.MapGateway();
app.MapRazorPages();
app.MapOpenApi();
app.MapScalarApiReference();
app.MapHealthChecks("/health/live", new() { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new() { Predicate = check => check.Tags.Contains("ready") });
app.MapGet("/", () => Results.Redirect("/gkd/giris")).ExcludeFromDescription();

await using (var scope = app.Services.CreateAsyncScope())
{
    var options = scope.ServiceProvider.GetRequiredService<IOptions<BankOptions>>().Value;
    var db = scope.ServiceProvider.GetRequiredService<BankDbContext>();
    if (options.MigrateOnStartup)
    {
        await db.Database.MigrateAsync();
    }

    if (options.SeedDemoData)
    {
        await DemoData.SeedAsync(
            db,
            scope.ServiceProvider.GetRequiredService<IPasswordHasher<Customer>>(),
            app.Services.GetRequiredService<TimeProvider>().GetUtcNow(),
            CancellationToken.None);
    }
}

await app.RunAsync();
