using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace OpenBankingTr.Bank.Domain;

/// <summary>256 bit rastgele, anlam taşımayan belirteç. Veritabanında yalnız SHA-256 özeti durur.</summary>
public static class OpaqueToken
{
    public static string Create() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    public static byte[] Hash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));
}
