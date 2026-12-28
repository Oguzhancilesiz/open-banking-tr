using System.Text.Json;
using OpenBankingTr.Protocol;

namespace OpenBankingTr.UnitTests;

public sealed class FormatTests
{
    [Theory]
    [InlineData("0", true)]
    [InlineData("100000", true)]
    [InlineData("10.12345", true)]
    [InlineData("10.123456", false)]
    [InlineData("-1", false)]
    [InlineData("1,5", false)]
    [InlineData("1e3", false)]
    [InlineData("1234567890123456789", false)]
    [InlineData("10\n", false)]
    public void Amount_pattern_follows_the_standard(string text, bool valid) =>
        Assert.Equal(valid, OhvpsFormat.TryParseAmount(text, out _));

    [Theory]
    [InlineData("-1000.5", "TRY", "-1000.50")]
    [InlineData("12000", "JPY", "12000")]
    public void Amount_uses_currency_decimals(string value, string currency, string expected) =>
        Assert.Equal(expected, OhvpsFormat.Amount(decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture), currency));

    [Fact]
    public void Iban_and_sensitive_words_are_masked()
    {
        Assert.Equal("TR12******************5678", OhvpsFormat.MaskIban("TR120900100000000000005678"));
        Assert.Equal("EFT ********* kesintisi", OhvpsFormat.MaskDescription("EFT komisyonu kesintisi"));
        Assert.Equal("****** iadesi", OhvpsFormat.MaskDescription("Faizin iadesi"));
        Assert.Equal("Kira ödemesi", OhvpsFormat.MaskDescription("Kira ödemesi"));
    }

    [Fact]
    public void Dates_are_written_in_turkey_time()
    {
        var json = JsonSerializer.Serialize(new DateTimeOffset(2027, 1, 1, 22, 0, 0, TimeSpan.Zero), OhvpsJson.Options);
        Assert.Equal("\"2027-01-02T01:00:00+03:00\"", json);
    }

    [Theory]
    [InlineData("2027-01-02T01:00:00+03:00", true)]
    [InlineData("2027-01-01T22:00:00Z", true)]
    [InlineData("2027-01-02T01:00:00", false)]
    [InlineData("2027-01-02", false)]
    [InlineData("2027-13-02T01:00:00+03:00", false)]
    [InlineData(null, false)]
    public void Dates_need_an_offset(string? text, bool valid) => Assert.Equal(valid, OhvpsTime.TryParse(text, out _));
}
