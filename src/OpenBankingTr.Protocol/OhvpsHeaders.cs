namespace OpenBankingTr.Protocol;

/// <summary>ÖHVPS başlık isimleri (Tablo 2 ve Tablo 3).</summary>
public static class OhvpsHeaders
{
    public const string RequestId = "X-Request-ID";
    public const string GroupId = "X-Group-ID";
    public const string AspspCode = "X-ASPSP-Code";
    public const string TppCode = "X-TPP-Code";
    public const string PsuInitiated = "PSU-Initiated";
    public const string PsuFraudCheck = "PSU-Fraud-Check";
    public const string AccessToken = "X-Access-Token";
    public const string JwsSignature = "X-JWS-Signature";
    public const string TotalCount = "x-total-count";
    public const string RateLimit = "X-RateLimit-Limit";
    public const string RateLimitRemaining = "X-RateLimit-Remaining";
    public const string RateLimitReset = "X-RateLimit-Reset";
}

public static class OhvpsPaths
{
    public const string AccountInformation = "/ohvps/hbh/s2.0";
    public const string StrongAuthentication = "/ohvps/gkd/s2.0";

    /// <summary>Gerçekte BKM GEÇİT'in verdiği istemci belirteci; demoda banka sürecinde taklit edilir.</summary>
    public const string GatewayToken = "/gecit/oauth2/token";
}
