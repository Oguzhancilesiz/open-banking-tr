using System.Globalization;

namespace OpenBankingTr.Tpp;

public static class Display
{
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    /// <summary>API'deki "1840.20" metnini "1.840,20" olarak gösterir.</summary>
    public static string Amount(string value) =>
        decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount) ? amount.ToString("N2", Turkish) : value;
}
