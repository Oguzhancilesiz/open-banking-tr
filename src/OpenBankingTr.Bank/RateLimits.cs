using System.Threading.RateLimiting;

namespace OpenBankingTr.Bank;

/// <summary>Kimlik bilgisi denenen uçlar için IP başına kaba kuvvet sınırı.</summary>
public static class RateLimits
{
    public const string Credentials = "credentials";

    public static IServiceCollection AddCredentialRateLimit(this IServiceCollection services, int permitsPerMinute) =>
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(Credentials, http => RateLimitPartition.GetFixedWindowLimiter(
                http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = permitsPerMinute, Window = TimeSpan.FromMinutes(1) }));
        });
}
