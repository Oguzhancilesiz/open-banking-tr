using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using OpenBankingTr.Protocol;

namespace OpenBankingTr.IntegrationTests.Infrastructure;

/// <summary>Bankayı standarttaki gibi çağıran YÖS. <c>change</c> ile istek gönderilmeden bozulabilir.</summary>
public sealed class TppClient(BankFactory bank, string code, RSA key, string clientSecret)
{
    public static readonly Dictionary<string, object> FraudFlags = new()
    {
        ["FirstLoginFlag"] = "5",
        ["DeviceFirstLoginFlag"] = "5",
        ["LastPasswordChangeFlag"] = "0",
    };

    private readonly HttpClient _http = bank.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
    private string? _gatewayToken;

    public HesapBilgisiRizasiIstegi NewRequest(params string[] permissions)
    {
        var now = bank.Clock.GetUtcNow();
        string[] codes = permissions.Length > 0 ? permissions : ["01", "02", "03", "04", "05"];
        var transactions = codes.Contains("04");
        return new HesapBilgisiRizasiIstegi
        {
            KatilimciBlg = new KatilimciBilgisi("9001", code),
            Gkd = new Gkd { YetYntm = "Y", YonAdr = $"{BankFactory.RedirectUri}?drmKod=state-123" },
            Kmlk = new Kimlik { KmlkTur = "K", KmlkVrs = "10000000146", OhkTur = "B" },
            HspBlg = new HesapBilgisi(new IzinBilgisi
            {
                IznTur = codes,
                ErisimIzniSonTrh = now.AddMonths(3),
                HesapIslemBslZmn = transactions ? now.AddMonths(-3) : null,
                HesapIslemBtsZmn = transactions ? now.AddMonths(3) : null,
            }),
        };
    }

    public HesapBilgisiRizasiIstegi NewCorporateRequest(string nationalId = "10000000382") => NewRequest() with
    {
        Kmlk = new Kimlik { KmlkTur = "K", KmlkVrs = nationalId, KrmKmlkTur = "V", KrmKmlkVrs = "1234567890", OhkTur = "K" },
    };

    public async Task<HesapBilgisiRizasi> CreateConsentAsync(HesapBilgisiRizasiIstegi? request = null)
    {
        var response = await PostConsentAsync(request);
        Assert.Equal(HttpStatusCode.Created, response.Status);
        return response.Read<HesapBilgisiRizasi>();
    }

    public Task<TppResponse> PostConsentAsync(HesapBilgisiRizasiIstegi? request = null, Action<HttpRequestMessage>? change = null) =>
        SendAsync(HttpMethod.Post, $"{OhvpsPaths.AccountInformation}/hesap-bilgisi-rizasi", request ?? NewRequest(), change: change);

    public Task<TppResponse> RedeemAsync(string consentNo, string authorizationCode, Action<HttpRequestMessage>? change = null) =>
        PostTokenAsync(new ErisimBelirteciIstegi { RizaNo = consentNo, RizaTip = "H", YetTip = "yet_kod", YetKod = authorizationCode }, change);

    public Task<TppResponse> RefreshAsync(string consentNo, string refreshToken) =>
        PostTokenAsync(new ErisimBelirteciIstegi
        {
            RizaNo = consentNo,
            RizaTip = "H",
            YetTip = "yenileme_belirteci",
            YenilemeBelirteci = refreshToken,
        });

    public Task<TppResponse> PostTokenAsync(ErisimBelirteciIstegi request, Action<HttpRequestMessage>? change = null) =>
        SendAsync(HttpMethod.Post, $"{OhvpsPaths.StrongAuthentication}/erisim-belirteci", request, change: change);

    public Task<TppResponse> GetAsync(
        string path, string? accessToken = null, bool automatic = false, Action<HttpRequestMessage>? change = null) =>
        SendAsync(HttpMethod.Get, OhvpsPaths.AccountInformation + path, null, accessToken, automatic, change);

    public Task<TppResponse> DeleteConsentAsync(string consentNo, string? accessToken = null) =>
        SendAsync(HttpMethod.Delete, $"{OhvpsPaths.AccountInformation}/hesap-bilgisi-rizasi/{consentNo}", null, accessToken);

    public async Task<TppResponse> SendAsync(
        HttpMethod method, string path, object? body, string? accessToken = null, bool automatic = false,
        Action<HttpRequestMessage>? change = null)
    {
        _gatewayToken ??= await GetGatewayTokenAsync();
        var now = bank.Clock.GetUtcNow();
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _gatewayToken);
        request.Headers.Add(OhvpsHeaders.RequestId, Guid.NewGuid().ToString());
        request.Headers.Add(OhvpsHeaders.GroupId, Guid.NewGuid().ToString());
        request.Headers.Add(OhvpsHeaders.AspspCode, "9001");
        request.Headers.Add(OhvpsHeaders.TppCode, code);
        request.Headers.Add(OhvpsHeaders.PsuInitiated, automatic ? "H" : "E");
        if (!automatic)
        {
            request.Headers.Add(OhvpsHeaders.PsuFraudCheck, MessageSigner.CreateToken(FraudFlags, key, "https://tpp.test", now));
        }

        if (accessToken is not null)
        {
            request.Headers.Add(OhvpsHeaders.AccessToken, accessToken);
        }

        if (body is not null)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(body, body.GetType(), OhvpsJson.Options);
            request.Content = new ByteArrayContent(bytes);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            request.Headers.Add(OhvpsHeaders.JwsSignature, MessageSigner.Sign(bytes, key, "https://tpp.test", now));
        }

        change?.Invoke(request);
        using var response = await _http.SendAsync(request, TestContext.Current.CancellationToken);
        return new TppResponse(
            response.StatusCode,
            await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken),
            response.Headers.ToDictionary(x => x.Key, x => string.Join(", ", x.Value), StringComparer.OrdinalIgnoreCase));
    }

    public async Task<HttpResponseMessage> RequestGatewayTokenAsync(string secret)
    {
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = $"client-{code}",
            ["client_secret"] = secret,
        });
        return await _http.PostAsync(OhvpsPaths.GatewayToken, form, TestContext.Current.CancellationToken);
    }

    /// <summary>Saat ileri alındığında GEÇİT belirteci de yenilenir.</summary>
    public void ForgetGatewayToken() => _gatewayToken = null;

    private async Task<string> GetGatewayTokenAsync()
    {
        using var response = await RequestGatewayTokenAsync(clientSecret);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonNode>())!["access_token"]!.GetValue<string>();
    }
}

public sealed record TppResponse(HttpStatusCode Status, byte[] Body, IReadOnlyDictionary<string, string> Headers)
{
    public string? ErrorCode => (int)Status >= 400 ? Read<OhvpsErrorBody>().ErrorCode : null;

    public T Read<T>() => JsonSerializer.Deserialize<T>(Body, OhvpsJson.Options)!;

    public void AssertError(OhvpsError expected)
    {
        Assert.Equal(expected.Code, ErrorCode);
        Assert.Equal(expected.HttpCode, (int)Status);
    }
}
