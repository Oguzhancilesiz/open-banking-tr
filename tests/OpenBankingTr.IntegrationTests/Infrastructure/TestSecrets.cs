using System.Security.Cryptography;
using System.Text;

namespace OpenBankingTr.IntegrationTests.Infrastructure;

/// <summary>Test çalışması başına üretilen anahtarlar; repoda hiçbir anahtar yoktur.</summary>
public static class TestSecrets
{
    public const string ClientSecret = "integration-test-secret";
    public const string OtherClientSecret = "integration-test-other-secret";

    public static readonly RSA BankKey = RSA.Create(2048);
    public static readonly RSA TppKey = RSA.Create(2048);
    public static readonly RSA OtherTppKey = RSA.Create(2048);

    public static string BankPath { get; } = CreateBankFolder();

    public static string TppPath { get; } = CreateTppFolder();

    private static string CreateBankFolder()
    {
        var path = Directory.CreateTempSubdirectory("ohvps-bank-").FullName;
        using var gateway = RSA.Create(2048);
        File.WriteAllText(Path.Combine(path, "bank-private.pem"), BankKey.ExportPkcs8PrivateKeyPem());
        File.WriteAllText(Path.Combine(path, "gateway-private.pem"), gateway.ExportPkcs8PrivateKeyPem());
        WriteTpp("9901", TppKey, ClientSecret);
        WriteTpp("9902", OtherTppKey, OtherClientSecret);
        WriteTpp("9903", OtherTppKey, OtherClientSecret);
        return path;

        void WriteTpp(string code, RSA key, string secret)
        {
            File.WriteAllText(Path.Combine(path, $"tpp-{code}-public.pem"), key.ExportSubjectPublicKeyInfoPem());
            File.WriteAllText(
                Path.Combine(path, $"tpp-{code}-client-secret.sha256"),
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret))));
        }
    }

    private static string CreateTppFolder()
    {
        var path = Directory.CreateTempSubdirectory("ohvps-tpp-").FullName;
        File.WriteAllText(Path.Combine(path, "tpp-private.pem"), TppKey.ExportPkcs8PrivateKeyPem());
        File.WriteAllText(Path.Combine(path, "bank-public.pem"), BankKey.ExportSubjectPublicKeyInfoPem());
        File.WriteAllText(Path.Combine(path, "client-secret.txt"), ClientSecret);
        return path;
    }
}
