using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using OpenBankingTr.Bank.Domain;

namespace OpenBankingTr.Bank.Sca;

public interface IOtpSender
{
    Task SendAsync(string sessionId, string otp, CancellationToken cancellationToken);
}

/// <summary>
/// SMS sağlayıcısı yerine şifreyi kısa süre bellekte tutar ve ekranda gösterir.
/// Bank:ShowOtpOnScreen kapalıysa hiçbir şey saklanmaz.
/// </summary>
public sealed class DemoOtpInbox(IMemoryCache cache, IOptions<BankOptions> options) : IOtpSender
{
    public Task SendAsync(string sessionId, string otp, CancellationToken cancellationToken)
    {
        if (options.Value.ShowOtpOnScreen)
        {
            cache.Set(Key(sessionId), otp, ScaSession.OtpLifetime);
        }

        return Task.CompletedTask;
    }

    public string? Read(string sessionId) => cache.Get<string>(Key(sessionId));

    private static string Key(string sessionId) => $"otp:{sessionId}";
}
