using System.Buffers.Text;
using System.Security.Cryptography;
using Microsoft.Extensions.Caching.Memory;

namespace OpenBankingTr.Tpp;

/// <summary>
/// Bir tarayıcı oturumunun banka bağlantısı. Belirteçler yalnız sunucuda kalır, tarayıcıya hiç gönderilmez.
/// </summary>
public sealed record BankLink
{
    public required string ConsentNo { get; init; }
    public required bool IsCorporate { get; init; }

    /// <summary>drmKod (OAuth2 state): dönüşün bu oturumun başlattığı istek olduğunu kanıtlar.</summary>
    public string? State { get; init; }
    public DateTimeOffset AccessUntil { get; init; }
    public string? AccessToken { get; init; }
    public DateTimeOffset AccessTokenExpiresAt { get; init; }
    public string? RefreshToken { get; init; }

    public bool IsConnected => AccessToken is not null;
}

/// <summary>Demo için bellekte durur, uygulama kapanınca silinir. Gerçek üründe şifreli kalıcı depo gerekir.</summary>
public sealed class BankLinkStore(IMemoryCache cache, IHttpContextAccessor http)
{
    private const string CookieName = "cuzdan_oturum";
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromHours(12);

    public BankLink? Current => SessionId is { } id ? cache.Get<BankLink>(id) : null;

    private string? SessionId => http.HttpContext!.Request.Cookies[CookieName];

    /// <summary>Her yeni bağlantı yeni bir oturum anahtarıyla başlar.</summary>
    public void Start(BankLink link)
    {
        var context = http.HttpContext!;
        var id = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        context.Response.Cookies.Append(CookieName, id, new CookieOptions
        {
            HttpOnly = true,
            Secure = context.Request.IsHttps,
            SameSite = SameSiteMode.Lax, // bankadan dönüş siteler arası bir GET isteğidir
            IsEssential = true,
        });
        Save(id, link);
    }

    public void Update(BankLink link)
    {
        if (SessionId is { } id)
        {
            Save(id, link);
        }
    }

    public void Remove()
    {
        if (SessionId is { } id)
        {
            cache.Remove(id);
        }
    }

    private void Save(string id, BankLink link) =>
        cache.Set(id, link, new MemoryCacheEntryOptions { SlidingExpiration = IdleTimeout });
}
