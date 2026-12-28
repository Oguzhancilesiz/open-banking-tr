using System.Globalization;
using OpenBankingTr.Bank.Domain;
using OpenBankingTr.Protocol;

namespace OpenBankingTr.Bank.Api;

/// <summary>Sorgu parametrelerini okur; tüm hataları toplayıp tek bir InvalidFormat yanıtında bildirir.</summary>
public sealed class QueryReader(IQueryCollection query)
{
    private readonly List<FieldError> _errors = [];

    public Paging ReadPaging(string sortField)
    {
        var page = ReadNumber("syfNo", defaultValue: 1, max: 1_000_000);
        var size = ReadNumber("syfKytSayi", defaultValue: Paging.MaxSize, max: Paging.MaxSize);
        if (Get("srlmKrtr") is { } sort && sort != sortField)
        {
            Invalid("srlmKrtr", $"{sortField} olmalı", $"must be {sortField}");
        }

        var order = Get("srlmYon") ?? "A";
        if (order is not ("A" or "Y"))
        {
            Invalid("srlmYon", "A (azalan) veya Y (yükselen) olmalı", "must be A (descending) or Y (ascending)");
        }

        return new Paging(page, size, Descending: order == "A");
    }

    public Paging ReadAccountPaging()
    {
        var paging = ReadPaging("hspRef");
        ThrowIfInvalid();
        return paging;
    }

    public TransactionQuery ReadTransactionQuery()
    {
        var from = ReadTime("hesapIslemBslTrh");
        var to = ReadTime("hesapIslemBtsTrh");
        var min = ReadAmount("minIslTtr");
        var max = ReadAmount("mksIslTtr");
        var direction = Get("brcAlc");
        if (direction is not (null or BrcAlc.Borc or BrcAlc.Alacak))
        {
            Invalid("brcAlc", "B veya A olmalı", "must be B or A");
        }

        var paging = ReadPaging("islGrckZaman");
        ThrowIfInvalid();
        return new TransactionQuery(from, to, min, max, direction, paging);
    }

    private string? Get(string name) => query[name].ToString() is { Length: > 0 } value ? value : null;

    private int ReadNumber(string name, int defaultValue, int max)
    {
        if (Get(name) is not { } text)
        {
            return defaultValue;
        }

        if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value >= 1 && value <= max)
        {
            return value;
        }

        Invalid(name, $"1 ile {max} arasında olmalı", $"must be between 1 and {max}");
        return defaultValue;
    }

    private DateTimeOffset ReadTime(string name)
    {
        if (Get(name) is not { } text)
        {
            _errors.Add(FieldError.Missing(name));
        }
        else if (OhvpsTime.TryParse(text, out var value))
        {
            return value;
        }
        else
        {
            Invalid(name, "yyyy-MM-dd'T'HH:mm:ssXXX biçiminde olmalı", "must match yyyy-MM-dd'T'HH:mm:ssXXX");
        }

        return default;
    }

    private decimal? ReadAmount(string name)
    {
        if (Get(name) is not { } text)
        {
            return null;
        }

        if (OhvpsFormat.TryParseAmount(text, out var value))
        {
            return value;
        }

        Invalid(name, "geçerli bir tutar olmalı", "must be a valid amount");
        return null;
    }

    private void Invalid(string field, string tr, string en) => _errors.Add(FieldError.Invalid(field, tr, en));

    private void ThrowIfInvalid()
    {
        if (_errors.Count > 0)
        {
            throw new OhvpsException(OhvpsError.InvalidFormat, _errors);
        }
    }
}
