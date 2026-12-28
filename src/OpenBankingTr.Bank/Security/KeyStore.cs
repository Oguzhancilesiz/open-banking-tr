using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.Extensions.Options;

namespace OpenBankingTr.Bank.Security;

/// <summary>Anahtarları salt okunur bağlanan klasörden okur; repoda veya ayarlarda anahtar yoktur.</summary>
public sealed class KeyStore : IDisposable
{
    private readonly string _path;
    private readonly ConcurrentDictionary<string, RSA> _publicKeys = new();

    public KeyStore(IOptions<BankOptions> options)
    {
        _path = options.Value.SecretsPath;
        SigningKey = ReadPem("bank-private.pem");
        GatewayKey = ReadPem("gateway-private.pem");
    }

    /// <summary>Bankanın yanıtları imzaladığı özel anahtar.</summary>
    public RSA SigningKey { get; }

    /// <summary>GEÇİT taklidinin istemci belirteçlerini imzaladığı anahtar.</summary>
    public RSA GatewayKey { get; }

    public RSA GetTppPublicKey(string tppCode) =>
        _publicKeys.GetOrAdd(tppCode, code => ReadPem($"tpp-{code}-public.pem"));

    /// <summary>EK-5: doğrulama başarısızsa anahtar yenilenmiş olabilir, bir kez tazesi okunur.</summary>
    public RSA ReloadTppPublicKey(string tppCode) => _publicKeys[tppCode] = ReadPem($"tpp-{tppCode}-public.pem");

    public byte[] GetClientSecretHash(string tppCode) =>
        Convert.FromHexString(File.ReadAllText(Path.Combine(_path, $"tpp-{tppCode}-client-secret.sha256")).Trim());

    public void Dispose()
    {
        SigningKey.Dispose();
        GatewayKey.Dispose();
        foreach (var key in _publicKeys.Values)
        {
            key.Dispose();
        }
    }

    private RSA ReadPem(string fileName)
    {
        var rsa = RSA.Create();
        rsa.ImportFromPem(File.ReadAllText(Path.Combine(_path, fileName)));
        return rsa;
    }
}
