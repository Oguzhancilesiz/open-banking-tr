using OpenBankingTr.Bank.Domain;

namespace OpenBankingTr.Bank.Sca;

public static class ScaCookie
{
    private const string Name = "banka_oturum";

    public static string? Read(HttpRequest request) => request.Cookies[Name];

    public static void Write(HttpContext http, string sessionId) =>
        http.Response.Cookies.Append(Name, sessionId, Options(http, ScaSession.Lifetime));

    public static void Delete(HttpContext http) => http.Response.Cookies.Delete(Name, Options(http, null));

    // Lax: müşteri bankaya YÖS sitesinden yönlenerek gelir; formlar ayrıca antiforgery ile korunur.
    private static CookieOptions Options(HttpContext http, TimeSpan? maxAge) => new()
    {
        HttpOnly = true,
        Secure = http.Request.IsHttps,
        SameSite = SameSiteMode.Lax,
        IsEssential = true,
        MaxAge = maxAge,
        Path = "/",
    };
}
