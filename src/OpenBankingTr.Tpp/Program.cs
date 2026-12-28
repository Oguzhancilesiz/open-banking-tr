using System.Text.Encodings.Web;
using System.Text.Unicode;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.WebEncoders;
using OpenBankingTr.Tpp;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(kestrel => kestrel.AddServerHeader = false);

var services = builder.Services;
services.AddOptions<TppOptions>().BindConfiguration(TppOptions.Section).ValidateDataAnnotations().ValidateOnStart();
services.AddSingleton(TimeProvider.System);
services.AddMemoryCache();
services.AddHttpContextAccessor();
services.AddHttpClient(nameof(BankClient), (provider, http) =>
{
    http.BaseAddress = new Uri(provider.GetRequiredService<IOptions<TppOptions>>().Value.BankApiUrl);
    http.Timeout = TimeSpan.FromSeconds(15);
});
services.AddSingleton<BankClient>();
services.AddSingleton<BankLinkStore>();
services.AddSingleton<BankConnection>();
services.AddRazorPages();
services.Configure<WebEncoderOptions>(x => x.TextEncoderSettings = new TextEncoderSettings(UnicodeRanges.All));
services.AddHealthChecks();

var dataProtection = services.AddDataProtection().SetApplicationName("OpenBankingTr.Tpp");
if (builder.Configuration["Tpp:DataProtectionPath"] is { Length: > 0 } keyPath)
{
    dataProtection.PersistKeysToFileSystem(new DirectoryInfo(keyPath));
}

var app = builder.Build();

app.Use((http, next) =>
{
    var headers = http.Response.Headers;
    headers.XContentTypeOptions = "nosniff";
    headers["Referrer-Policy"] = "no-referrer"; // yetki kodu taşıyan dönüş adresi dışarı sızmaz
    headers.CacheControl = "no-store";

    headers.ContentSecurityPolicy = "default-src 'none'; style-src 'self'; img-src 'self'; base-uri 'none'; frame-ancestors 'none'";
    return next(http);
});
app.UseExceptionHandler("/hata");
app.MapStaticAssets();
app.MapRazorPages();
app.MapHealthChecks("/health/live");

await app.RunAsync();
