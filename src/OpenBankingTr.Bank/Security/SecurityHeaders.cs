using Microsoft.Extensions.Options;

namespace OpenBankingTr.Bank.Security;

public static class SecurityHeaders
{
    /// <summary>Banka ekranları çerçeve içinde açılamaz (clickjacking), betik çalıştırmaz, önbelleğe yazılmaz.</summary>
    public static IApplicationBuilder UseBankSecurityHeaders(this IApplicationBuilder app)
    {
        var tpps = app.ApplicationServices.GetRequiredService<IOptions<BankOptions>>().Value.Tpps;

        // Onay formu YÖS adresine yönlendirir; tarayıcılar form-action kuralını yönlendirmeye de uygular.
        var redirectOrigins = string.Join(' ', tpps
            .SelectMany(x => x.RedirectUris)
            .Select(x => new Uri(x).GetLeftPart(UriPartial.Authority))
            .Distinct());
        var policy = "default-src 'none'; style-src 'self'; img-src 'self'; base-uri 'none'; "
            + $"frame-ancestors 'none'; form-action 'self' {redirectOrigins}";

        return app.Use((http, next) =>
        {
            var headers = http.Response.Headers;
            headers.XContentTypeOptions = "nosniff";
            headers["Referrer-Policy"] = "no-referrer";
            if (!http.Request.Path.StartsWithSegments("/scalar"))
            {
                headers.ContentSecurityPolicy = policy;
                headers.XFrameOptions = "DENY";
            }

            return next(http);
        });
    }
}
