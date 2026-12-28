using Microsoft.Extensions.Options;
using OpenBankingTr.Bank.Gateway;
using OpenBankingTr.Bank.Security;
using OpenBankingTr.Protocol;

namespace OpenBankingTr.Bank.Api;

/// <summary>
/// /ohvps altındaki her istek için ortak kurallar: başlık kontrolleri, GEÇİT belirteci, mesaj imzası,
/// PSU-Fraud-Check ve standart hata nesnesi. Uçlar yalnız kendi iş kurallarını taşır.
/// </summary>
public sealed class OhvpsMiddleware(
    RequestDelegate next, IOptions<BankOptions> options, KeyStore keys, TimeProvider clock, ILogger<OhvpsMiddleware> logger)
{
    private const int MaxBodySize = 64 * 1024;
    private static readonly string[] RequiredFraudFlags = ["FirstLoginFlag", "DeviceFirstLoginFlag", "LastPasswordChangeFlag"];

    public async Task InvokeAsync(HttpContext http, OhvpsContext context, GatewayTokens gateway)
    {
        http.Response.Headers.CacheControl = "no-store";
        EchoHeaders(http);

        using var scope = logger.BeginScope(new Dictionary<string, object?>
        {
            ["RequestId"] = Printable(http, OhvpsHeaders.RequestId),
            ["GroupId"] = Printable(http, OhvpsHeaders.GroupId),
            ["TppCode"] = Printable(http, OhvpsHeaders.TppCode),
        });

        try
        {
            await AuthenticateAsync(http, context, gateway);
            await ReadAndVerifyBodyAsync(http, context);
            await next(http);

            if (!http.Response.HasStarted && http.Response.StatusCode is 404 or 405)
            {
                var error = http.Response.StatusCode == 404 ? OhvpsError.NotFound : OhvpsError.MethodNotAllowed;
                await WriteErrorAsync(http, new OhvpsException(error));
            }
        }
        catch (OhvpsException e) when (!http.Response.HasStarted)
        {
            logger.LogInformation("Rejected {Method} {Path}: {ErrorCode}", http.Request.Method, http.Request.Path, e.Error.Code);
            await WriteErrorAsync(http, e);
        }
        catch (BadHttpRequestException) when (!http.Response.HasStarted)
        {
            await WriteErrorAsync(http, new OhvpsException(OhvpsError.InvalidFormat, [FieldError.Missing("body")]));
        }
        catch (Exception e) when (!http.Response.HasStarted && !http.RequestAborted.IsCancellationRequested)
        {
            logger.LogError(e, "Unhandled error on {Method} {Path}", http.Request.Method, http.Request.Path);
            await WriteErrorAsync(http, new OhvpsException(OhvpsError.InternalError));
        }
    }

    private async Task AuthenticateAsync(HttpContext http, OhvpsContext context, GatewayTokens gateway)
    {
        var headers = http.Request.Headers;
        var errors = new List<FieldError>();
        context.RequestId = Required(OhvpsHeaders.RequestId, 36);
        context.GroupId = Required(OhvpsHeaders.GroupId, 36);
        var aspspCode = Required(OhvpsHeaders.AspspCode, 4);
        var tppCode = Required(OhvpsHeaders.TppCode, 4);
        var initiated = Required(OhvpsHeaders.PsuInitiated, 1);

        // "O" (olay bildirimi) sorgu limitlerini aşar. Olay aboneliği servisi olmadığından kabul edilmez.
        if (initiated is not ("" or PsuInitiated.Kullanici or PsuInitiated.Sistem))
        {
            errors.Add(FieldError.Invalid(OhvpsHeaders.PsuInitiated, "E veya H olmalı", "must be E or H"));
        }

        if (errors.Count > 0)
        {
            throw new OhvpsException(OhvpsError.InvalidFormat, errors);
        }

        if (aspspCode != options.Value.AspspCode)
        {
            throw new OhvpsException(OhvpsError.InvalidAspsp);
        }

        const string scheme = "Bearer ";
        var authorization = headers.Authorization.ToString();
        var tpp = authorization.StartsWith(scheme, StringComparison.OrdinalIgnoreCase)
            ? await gateway.ValidateAsync(authorization[scheme.Length..])
            : null;
        if (tpp is null)
        {
            throw new OhvpsException(OhvpsError.InvalidToken);
        }

        // Başlıktaki kod beyandır; kimliği belirteç kanıtlar.
        if (tpp.Code != tppCode)
        {
            throw new OhvpsException(OhvpsError.InvalidTpp);
        }

        if (!tpp.Roles.Contains(TppRoles.AccountInformation))
        {
            throw new OhvpsException(OhvpsError.InvalidTppRole);
        }

        context.Tpp = tpp;
        context.InitiatedByUser = initiated == PsuInitiated.Kullanici;
        context.AccessToken = headers[OhvpsHeaders.AccessToken].ToString() is { Length: > 0 } token ? token : null;

        if (context.InitiatedByUser)
        {
            await VerifyFraudCheckAsync(headers[OhvpsHeaders.PsuFraudCheck].ToString(), tpp.Code);
        }

        string Required(string name, int maxLength)
        {
            var value = headers[name].ToString();
            if (value.Length == 0)
            {
                errors.Add(FieldError.Missing(name));
            }
            else if (value.Length > maxLength || !value.All(c => c is > ' ' and <= '~'))
            {
                errors.Add(FieldError.Invalid(name, $"en fazla {maxLength} karakter olmalı", $"must be at most {maxLength} characters"));
                return "";
            }

            return value;
        }
    }

    private async Task VerifyFraudCheckAsync(string token, string tppCode)
    {
        if (token.Length == 0)
        {
            throw new OhvpsException(OhvpsError.InvalidFormat, [FieldError.Missing(OhvpsHeaders.PsuFraudCheck)]);
        }

        var now = clock.GetUtcNow();
        var claims = await MessageSigner.ReadTokenAsync(token, keys.GetTppPublicKey(tppCode), now)
            ?? await MessageSigner.ReadTokenAsync(token, keys.ReloadTppPublicKey(tppCode), now)
            ?? throw new OhvpsException(OhvpsError.InvalidSignature);

        // ZmnAralik: 0-5 arası tek haneli kod.
        var missing = RequiredFraudFlags.Where(flag =>
            !claims.TryGetValue(flag, out var value) || value is not string { Length: 1 } text || text[0] is < '0' or > '5');
        if (missing.FirstOrDefault() is { } field)
        {
            throw OhvpsException.InvalidField($"{OhvpsHeaders.PsuFraudCheck}.{field}", "0 ile 5 arasında olmalı", "must be between 0 and 5");
        }
    }

    private async Task ReadAndVerifyBodyAsync(HttpContext http, OhvpsContext context)
    {
        if (!HttpMethods.IsPost(http.Request.Method))
        {
            return;
        }

        if (!http.Request.HasJsonContentType())
        {
            throw new OhvpsException(OhvpsError.UnsupportedMediaType);
        }

        context.Body = await ReadBodyAsync(http);

        var signature = http.Request.Headers[OhvpsHeaders.JwsSignature].ToString();
        if (signature.Length == 0)
        {
            throw new OhvpsException(OhvpsError.MissingSignature);
        }

        var code = context.Tpp.Code;
        var now = clock.GetUtcNow();
        if (!await MessageSigner.VerifyAsync(signature, context.Body, keys.GetTppPublicKey(code), now)
            && !await MessageSigner.VerifyAsync(signature, context.Body, keys.ReloadTppPublicKey(code), now))
        {
            throw new OhvpsException(OhvpsError.InvalidSignature);
        }
    }

    private static async Task<byte[]> ReadBodyAsync(HttpContext http)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[8 * 1024];
        int read;
        while ((read = await http.Request.Body.ReadAsync(chunk, http.RequestAborted)) > 0)
        {
            if (buffer.Length + read > MaxBodySize)
            {
                throw OhvpsException.InvalidField("body", "istek gövdesi çok büyük", "request body is too large");
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private Task WriteErrorAsync(HttpContext http, OhvpsException exception)
    {
        var error = exception.Error;
        if (exception.RetryAfterSeconds is { } seconds)
        {
            http.Response.Headers[OhvpsHeaders.RateLimitReset] = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        var body = new OhvpsErrorBody
        {
            Path = http.Request.Path,
            Id = Guid.NewGuid().ToString(),
            Timestamp = clock.GetUtcNow(),
            HttpCode = error.HttpCode,
            HttpMessage = Microsoft.AspNetCore.WebUtilities.ReasonPhrases.GetReasonPhrase(error.HttpCode),
            MoreInformation = error.Message,
            MoreInformationTr = error.MessageTr,
            ErrorCode = error.Code,
            FieldErrors = exception.FieldErrors,
        };

        // Gövdesi olan 4xx yanıtları imzalanır; 5xx yanıtlarında imza beklenmez (Tablo 3).
        return new OhvpsResult(error.HttpCode, body, sign: error.HttpCode < 500).ExecuteAsync(http);
    }

    private static void EchoHeaders(HttpContext http)
    {
        foreach (var name in new[] { OhvpsHeaders.RequestId, OhvpsHeaders.GroupId, OhvpsHeaders.AspspCode, OhvpsHeaders.TppCode })
        {
            if (Printable(http, name) is { } value)
            {
                http.Response.Headers[name] = value;
            }
        }
    }

    private static string? Printable(HttpContext http, string name)
    {
        var value = http.Request.Headers[name].ToString();
        return value.Length is > 0 and <= 36 && value.All(c => c is > ' ' and <= '~') ? value : null;
    }
}
