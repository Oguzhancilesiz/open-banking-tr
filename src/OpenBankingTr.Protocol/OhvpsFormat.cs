using System.Globalization;
using System.Text.RegularExpressions;

namespace OpenBankingTr.Protocol;

public static partial class OhvpsFormat
{
    /// <summary>ISO 4217 ondalık basamak sayısıyla tutar metni ("-1000.50", JPY için "12000").</summary>
    public static string Amount(decimal value, string currency) =>
        value.ToString(currency == "JPY" ? "F0" : "F2", CultureInfo.InvariantCulture);

    /// <summary>^\d{1,18}$ | ^\d{1,18}\.\d{1,5}$</summary>
    public static bool TryParseAmount(string text, out decimal value)
    {
        value = 0;
        return AmountPattern().IsMatch(text)
            && decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>Bölüm 3.19: IBAN'ın ilk 4 ve son 4 karakteri açık kalır.</summary>
    public static string MaskIban(string iban) =>
        iban.Length <= 8 ? iban : string.Concat(iban.AsSpan(0, 4), new string('*', iban.Length - 8), iban.AsSpan(iban.Length - 4));

    /// <summary>Tablo 19 islAcklm: faiz ve komisyon gibi hassas kelimeler tümüyle maskelenir.</summary>
    public static string MaskDescription(string description) =>
        SensitiveWords().Replace(description, match => new string('*', match.Length));

    [GeneratedRegex(@"\A[0-9]{1,18}(\.[0-9]{1,5})?\z")]
    private static partial Regex AmountPattern();

    [GeneratedRegex(@"\b(faiz|komisyon)\w*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SensitiveWords();
}
