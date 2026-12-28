using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using OpenBankingTr.Protocol;

namespace OpenBankingTr.Tpp;

/// <summary>
/// Bankanın ÖHVPS API'sini çağırır: GEÇİT belirtecini alır, istekleri imzalar, yanıt imzalarını doğrular.
/// İmzası doğrulanamayan rıza veya belirteç yanıtı kullanılmaz.
/// </summary>
public sealed class BankClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly TppOptions _options;
    private readonly TimeProvider _clock;
    private readonly RSA _privateKey;
    private readonly RSA _bankPublicKey;
    private readonly string _clientSecret;
    private readonly SemaphoreSlim _gatewayLock = new(1, 1);
    private (string Token, DateTimeOffset ExpiresAt) _gatewayToken;

    public BankClient(IHttpClientFactory factory, IOptions<TppOptions> options, TimeProvider clock)
    {
        _http = factory.CreateClient(nameof(BankClient));
        _options = options.Value;
        _clock = clock;
        _privateKey = ReadPem("tpp-private.pem");
        _bankPublicKey = ReadPem("bank-public.pem");
        _clientSecret = File.ReadAllText(Path.Combine(_options.SecretsPath, "client-secret.txt")).Trim();
    }

    public Task<HesapBilgisiRizasi> CreateConsentAsync(HesapBilgisiRizasiIstegi request, CancellationToken cancellationToken) =>
        SendAsync<HesapBilgisiRizasi>(
            HttpMethod.Post, $"{OhvpsPaths.AccountInformation}/hesap-bilgisi-rizasi", request, null, true, cancellationToken);

    public Task<ErisimBelirteci> GetTokenAsync(ErisimBelirteciIstegi request, CancellationToken cancellationToken) =>
        SendAsync<ErisimBelirteci>(
            HttpMethod.Post, $"{OhvpsPaths.StrongAuthentication}/erisim-belirteci", request, null, true, cancellationToken);

    public async Task CancelConsentAsync(string consentNo, string accessToken, CancellationToken cancellationToken)
    {
        using var response = await SendRawAsync(
            HttpMethod.Delete, $"{OhvpsPaths.AccountInformation}/hesap-bilgisi-rizasi/{consentNo}", null, accessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public Task<List<HesapBilgileri>> GetAccountsAsync(string accessToken, CancellationToken cancellationToken) =>
        GetAsync<List<HesapBilgileri>>("/hesaplar?srlmYon=Y", accessToken, cancellationToken);

    public Task<List<BakiyeBilgileri>> GetBalancesAsync(string accessToken, CancellationToken cancellationToken) =>
        GetAsync<List<BakiyeBilgileri>>("/bakiye", accessToken, cancellationToken);

    public async Task<(IslemBilgileri Transactions, int Total)> GetTransactionsAsync(
        string accountRef, DateTimeOffset from, DateTimeOffset to, int page, int size, string accessToken, CancellationToken cancellationToken)
    {
        var path = QueryHelpers.AddQueryString(
            $"{OhvpsPaths.AccountInformation}/hesaplar/{Uri.EscapeDataString(accountRef)}/islemler",
            new Dictionary<string, string?>
            {
                ["hesapIslemBslTrh"] = OhvpsTime.Format(from),
                ["hesapIslemBtsTrh"] = OhvpsTime.Format(to),
                ["syfNo"] = page.ToString(CultureInfo.InvariantCulture),
                ["syfKytSayi"] = size.ToString(CultureInfo.InvariantCulture),
            });
        using var response = await SendRawAsync(HttpMethod.Get, path, null, accessToken, cancellationToken);
        var body = await EnsureSuccessAsync(response, cancellationToken);
        var total = response.Headers.TryGetValues(OhvpsHeaders.TotalCount, out var values)
            ? int.Parse(values.First(), CultureInfo.InvariantCulture)
            : 0;
        return (Read<IslemBilgileri>(body), total);
    }

    public void Dispose()
    {
        _privateKey.Dispose();
        _bankPublicKey.Dispose();
        _gatewayLock.Dispose();
    }

    private Task<T> GetAsync<T>(string path, string accessToken, CancellationToken cancellationToken) =>
        SendAsync<T>(HttpMethod.Get, OhvpsPaths.AccountInformation + path, null, accessToken, false, cancellationToken);

    private async Task<T> SendAsync<T>(
        HttpMethod method, string path, object? body, string? accessToken, bool signedResponse, CancellationToken cancellationToken)
    {
        using var response = await SendRawAsync(method, path, body, accessToken, cancellationToken);
        var bytes = await EnsureSuccessAsync(response, cancellationToken);
        if (signedResponse)
        {
            var signature = response.Headers.TryGetValues(OhvpsHeaders.JwsSignature, out var values) ? values.First() : "";
            if (!await MessageSigner.VerifyAsync(signature, bytes, _bankPublicKey, _clock.GetUtcNow()))
            {
                throw new BankException("ResponseSignature", "Bankanın yanıt imzası doğrulanamadı.");
            }
        }

        return Read<T>(bytes);
    }

    private async Task<HttpResponseMessage> SendRawAsync(
        HttpMethod method, string path, object? body, string? accessToken, CancellationToken cancellationToken)
    {
        var now = _clock.GetUtcNow();
        using var request = new HttpRequestMessage(method, path);
        var headers = request.Headers;
        headers.Authorization = new AuthenticationHeaderValue("Bearer", await GetGatewayTokenAsync(cancellationToken));
        headers.Add(OhvpsHeaders.RequestId, Guid.NewGuid().ToString());
        headers.Add(OhvpsHeaders.GroupId, Guid.NewGuid().ToString());
        headers.Add(OhvpsHeaders.AspspCode, _options.AspspCode);
        headers.Add(OhvpsHeaders.TppCode, _options.Code);
        headers.Add(OhvpsHeaders.PsuInitiated, PsuInitiated.Kullanici);
        headers.Add(OhvpsHeaders.PsuFraudCheck, MessageSigner.CreateToken(FraudSignals, _privateKey, _options.PublicBaseUrl, now));
        if (accessToken is not null)
        {
            headers.Add(OhvpsHeaders.AccessToken, accessToken);
        }

        if (body is not null)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(body, body.GetType(), OhvpsJson.Options);
            request.Content = new ByteArrayContent(bytes);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            headers.Add(OhvpsHeaders.JwsSignature, MessageSigner.Sign(bytes, _privateKey, _options.PublicBaseUrl, now));
        }

        try
        {
            return await _http.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException e)
        {
            throw new BankException("Unreachable", "Bankaya şu anda ulaşılamıyor.", e);
        }
    }

    /// <summary>Demo uygulamasında üyelik ve cihaz geçmişi yok; sinyallerin hepsi "0: kayıt yok" gider.</summary>
    private static Dictionary<string, object> FraudSignals => new()
    {
        ["FirstLoginFlag"] = "0",
        ["DeviceFirstLoginFlag"] = "0",
        ["LastPasswordChangeFlag"] = "0",
    };

    private async Task<string> GetGatewayTokenAsync(CancellationToken cancellationToken)
    {
        await _gatewayLock.WaitAsync(cancellationToken);
        try
        {
            var now = _clock.GetUtcNow();
            if (_gatewayToken.ExpiresAt > now.AddMinutes(1))
            {
                return _gatewayToken.Token;
            }

            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = _options.ClientId,
                ["client_secret"] = _clientSecret,
            });
            using var response = await _http.PostAsync(OhvpsPaths.GatewayToken, form, cancellationToken);
            response.EnsureSuccessStatusCode();
            var token = await response.Content.ReadFromJsonAsync<GatewayToken>(cancellationToken);
            _gatewayToken = (token!.AccessToken, now.AddSeconds(token.ExpiresIn));
            return token.AccessToken;
        }
        catch (HttpRequestException e)
        {
            throw new BankException("Unreachable", "Bankaya şu anda ulaşılamıyor.", e);
        }
        finally
        {
            _gatewayLock.Release();
        }
    }

    private static async Task<byte[]> EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var body = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        if (response.IsSuccessStatusCode)
        {
            return body;
        }

        OhvpsErrorBody? error = null;
        try
        {
            error = JsonSerializer.Deserialize<OhvpsErrorBody>(body, OhvpsJson.Options);
        }
        catch (JsonException)
        {
            // Hata gövdesi bankadan değil aradaki bir sunucudan gelmiş olabilir.
        }

        throw new BankException(
            error?.ErrorCode ?? $"Http{(int)response.StatusCode}", error?.MoreInformationTr ?? "Banka isteği yanıtlayamadı.");
    }

    private static T Read<T>(byte[] body) =>
        JsonSerializer.Deserialize<T>(body, OhvpsJson.Options) ?? throw new BankException("EmptyResponse", "Banka boş yanıt döndü.");

    private RSA ReadPem(string fileName)
    {
        var rsa = RSA.Create();
        rsa.ImportFromPem(File.ReadAllText(Path.Combine(_options.SecretsPath, fileName)));
        return rsa;
    }

    private sealed record GatewayToken(
        [property: JsonPropertyName("access_token")] string AccessToken,
        [property: JsonPropertyName("expires_in")] int ExpiresIn);
}

public sealed class BankException(string code, string message, Exception? inner = null) : Exception(message, inner)
{
    public string Code { get; } = code;
}
