using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenBankingTr.Protocol;

public static class OhvpsJson
{
    public static readonly JsonSerializerOptions Options = Create();

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            // Yanıtlar HTML içine gömülmez; Türkçe harfler ve "+03:00" kaçışsız yazılır.
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
        options.Converters.Add(new OhvpsDateTimeConverter());
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }

    /// <summary>"yyyy-MM-dd'T'HH:mm:ssXXX" (bölüm 3.7), Türkiye saatiyle yazılır.</summary>
    private sealed class OhvpsDateTimeConverter : JsonConverter<DateTimeOffset>
    {
        public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.String && OhvpsTime.TryParse(reader.GetString(), out var value)
                ? value
                : throw new JsonException("Tarih yyyy-MM-dd'T'HH:mm:ssXXX biçiminde olmalı.");

        public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
            writer.WriteStringValue(OhvpsTime.Format(value));
    }
}

public static class OhvpsTime
{
    /// <summary>Türkiye 2016'dan beri yıl boyu UTC+3 kullanır.</summary>
    public static readonly TimeSpan TurkeyOffset = TimeSpan.FromHours(3);

    private const string Pattern = "yyyy-MM-dd'T'HH:mm:sszzz";

    public static DateTimeOffset ToTurkey(DateTimeOffset value) => value.ToOffset(TurkeyOffset);

    /// <summary>Verilen anın Türkiye takvimindeki gününün başlangıcı.</summary>
    public static DateTimeOffset StartOfDay(DateTimeOffset value) => new(ToTurkey(value).Date, TurkeyOffset);

    public static string Format(DateTimeOffset value) => ToTurkey(value).ToString(Pattern, CultureInfo.InvariantCulture);

    public static bool TryParse(string? text, out DateTimeOffset value)
    {
        if (text is { Length: 20 } && text[^1] == 'Z')
        {
            text = string.Concat(text.AsSpan(0, 19), "+00:00");
        }

        return DateTimeOffset.TryParseExact(text, Pattern, CultureInfo.InvariantCulture, DateTimeStyles.None, out value);
    }
}
