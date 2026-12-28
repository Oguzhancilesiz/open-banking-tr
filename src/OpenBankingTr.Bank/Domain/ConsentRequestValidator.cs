using System.Text.RegularExpressions;
using OpenBankingTr.Protocol;

namespace OpenBankingTr.Bank.Domain;

/// <summary>POST /hesap-bilgisi-rizasi kuralları (bölüm 9.1). Veritabanına ihtiyaç duymaz.</summary>
public static partial class ConsentRequestValidator
{
    private const string ObjectName = "hesapBilgisiRizasiIstegi";
    private const string PermissionsField = "hspBlg.iznBlg.iznTur";
    private const string AccessUntilField = "hspBlg.iznBlg.erisimIzniSonTrh";
    private const string FromField = "hspBlg.iznBlg.hesapIslemBslZmn";
    private const string ToField = "hspBlg.iznBlg.hesapIslemBtsZmn";

    public static ConsentRequest Validate(
        HesapBilgisiRizasiIstegi request, string aspspCode, string tppCode, DateTimeOffset now)
    {
        var errors = new List<FieldError>();
        var parties = request.KatilimciBlg;
        var identity = request.Kmlk;
        var permissions = request.HspBlg?.IznBlg;

        Require(parties?.HhsKod, "katilimciBlg.hhsKod");
        Require(parties?.YosKod, "katilimciBlg.yosKod");
        ValidateIdentity(identity, Require, Invalid);
        ValidateSca(request.Gkd, Require, Invalid);

        Guid? previousConsentId = null;
        if (request.OncekiRizaNo is { } previous)
        {
            if (Guid.TryParse(previous, out var parsed))
            {
                previousConsentId = parsed;
            }
            else
            {
                Invalid("oncekiRizaNo", "geçerli bir rıza numarası değil", "is not a valid consent id");
            }
        }

        var codes = permissions?.IznTur ?? [];
        if (codes.Count == 0)
        {
            Missing(PermissionsField);
        }
        else if (codes.Any(code => code is null || !IzinTur.Aciklamalar.ContainsKey(code)) || codes.Distinct().Count() != codes.Count)
        {
            Invalid(PermissionsField, "bilinmeyen veya tekrarlanan izin türü", "unknown or duplicate permission type");
        }

        ValidateDates(permissions, codes, identity?.OhkTur == OhkTur.Kurumsal, now, Missing, Invalid);

        if (errors.Count > 0)
        {
            throw new OhvpsException(OhvpsError.InvalidFormat, errors);
        }

        if (parties!.HhsKod != aspspCode)
        {
            throw new OhvpsException(OhvpsError.InvalidAspsp);
        }

        if (parties.YosKod != tppCode)
        {
            throw new OhvpsException(OhvpsError.InvalidTpp);
        }

        ValidatePermissionCombination(codes);

        return new ConsentRequest
        {
            TppCode = tppCode,
            IdentityType = identity!.KmlkTur!,
            IdentityValue = identity.KmlkVrs!,
            CompanyIdentityType = identity.KrmKmlkTur,
            CompanyIdentityValue = identity.KrmKmlkVrs,
            RedirectUri = request.Gkd!.YonAdr!,
            Permissions = [.. codes.Order(StringComparer.Ordinal)],
            AccessUntil = permissions!.ErisimIzniSonTrh!.Value,
            TransactionsFrom = permissions.HesapIslemBslZmn,
            TransactionsTo = permissions.HesapIslemBtsZmn,
            PreviousConsentId = previousConsentId,
        };

        void Missing(string field) => errors.Add(FieldError.Missing(field, ObjectName));
        void Invalid(string field, string tr, string en) => errors.Add(FieldError.Invalid(field, tr, en, ObjectName));
        void Require(string? value, string field)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                Missing(field);
            }
        }
    }

    private static void ValidateIdentity(Kimlik? identity, Action<string?, string> require, Action<string, string, string> invalid)
    {
        require(identity?.KmlkTur, "kmlk.kmlkTur");
        require(identity?.KmlkVrs, "kmlk.kmlkVrs");
        require(identity?.OhkTur, "kmlk.ohkTur");

        if (identity is { KmlkTur.Length: > 0, KmlkVrs.Length: > 0 } && !IsValidIdentity(identity.KmlkTur, identity.KmlkVrs))
        {
            invalid("kmlk.kmlkVrs", "kimlik türüyle uyumlu değil", "does not match the identity type");
        }

        switch (identity?.OhkTur)
        {
            case OhkTur.Kurumsal:
                require(identity.KrmKmlkTur, "kmlk.krmKmlkTur");
                require(identity.KrmKmlkVrs, "kmlk.krmKmlkVrs");
                if (identity is { KrmKmlkTur.Length: > 0, KrmKmlkVrs.Length: > 0 }
                    && !IsValidCompanyIdentity(identity.KrmKmlkTur, identity.KrmKmlkVrs))
                {
                    invalid("kmlk.krmKmlkVrs", "kurum kimlik türüyle uyumlu değil", "does not match the institution identity type");
                }

                break;
            case OhkTur.Bireysel:
                if (identity.KrmKmlkTur is not null || identity.KrmKmlkVrs is not null)
                {
                    invalid("kmlk.krmKmlkVrs", "bireysel rızada gönderilmemeli", "must not be sent for an individual consent");
                }

                break;
            case { Length: > 0 }:
                invalid("kmlk.ohkTur", "B veya K olmalı", "must be B or K");
                break;
        }
    }

    private static void ValidateSca(Gkd? sca, Action<string?, string> require, Action<string, string, string> invalid)
    {
        if (sca is null)
        {
            require(null, "gkd");
            return;
        }

        if (sca.YetYntm == GkdTur.Ayrik)
        {
            throw new OhvpsException(OhvpsError.DecoupledNotSupported);
        }

        if (sca.YetYntm is not (null or GkdTur.Yonlendirmeli))
        {
            invalid("gkd.yetYntm", "Y veya A olmalı", "must be Y or A");
        }

        require(sca.YonAdr, "gkd.yonAdr");
        if (sca.YonAdr is { Length: > 0 } address
            && (address.Length > 1024
                || !Uri.TryCreate(address, UriKind.Absolute, out var uri)
                || uri.Fragment.Length > 0
                || !StateParameter().IsMatch(uri.Query)))
        {
            // drmKod, OAuth2'deki state parametresidir (bölüm 5.3); onsuz akış CSRF'e açıktır.
            invalid("gkd.yonAdr", "drmKod parametresi içeren geçerli bir adres olmalı", "must be a valid address with a drmKod parameter");
        }
    }

    private static void ValidateDates(
        IzinBilgisi? permissions,
        IReadOnlyList<string> codes,
        bool corporate,
        DateTimeOffset now,
        Action<string> missing,
        Action<string, string, string> invalid)
    {
        var local = OhvpsTime.ToTurkey(now);

        if (permissions?.ErisimIzniSonTrh is not { } accessUntil)
        {
            missing(AccessUntilField);
        }
        else if (accessUntil < now.AddDays(1) || accessUntil > EndOfDay(local.AddMonths(corporate ? 12 : 6)))
        {
            invalid(AccessUntilField,
                corporate ? "en az 1 gün, en fazla 12 ay sonrası olmalı" : "en az 1 gün, en fazla 6 ay sonrası olmalı",
                "is outside the allowed consent duration");
        }

        var wantsTransactions = codes.Contains(IzinTur.TemelIslem) || codes.Contains(IzinTur.AyrintiliIslem);
        var earliest = OhvpsTime.StartOfDay(local.AddMonths(-12));
        var latest = EndOfDay(local.AddMonths(12));
        foreach (var (field, value) in new[] { (FromField, permissions?.HesapIslemBslZmn), (ToField, permissions?.HesapIslemBtsZmn) })
        {
            if (!wantsTransactions && value is not null)
            {
                invalid(field, "işlem izni seçilmediğinde gönderilmemeli", "must not be sent without a transaction permission");
            }
            else if (wantsTransactions && value is null)
            {
                missing(field);
            }
            else if (value < earliest || value > latest)
            {
                invalid(field, "en fazla 12 ay geçmiş veya gelecek olabilir", "must be within 12 months");
            }
        }

        if (wantsTransactions && permissions?.HesapIslemBslZmn >= permissions?.HesapIslemBtsZmn)
        {
            invalid(ToField, "başlangıç zamanından sonra olmalı", "must be after the start time");
        }
    }

    private static void ValidatePermissionCombination(IReadOnlyList<string> codes)
    {
        bool Has(string code) => codes.Contains(code);
        var hasAccount = Has(IzinTur.TemelHesap);
        var hasCard = Has(IzinTur.TemelKart);

        var incorrect =
            (!hasAccount && !hasCard)
            || (!hasAccount && codes.Any(code => code is IzinTur.AyrintiliHesap or IzinTur.Bakiye or IzinTur.TemelIslem
                or IzinTur.AyrintiliIslem or IzinTur.AnlikBakiyeBildirimi))
            || (!hasCard && (Has(IzinTur.DetayliKart) || Has(IzinTur.AyrintiliKartIslem)))
            || (Has(IzinTur.AnlikBakiyeBildirimi) && !Has(IzinTur.Bakiye))
            || (Has(IzinTur.AyrintiliIslem) && !Has(IzinTur.TemelIslem));
        if (incorrect)
        {
            throw new OhvpsException(OhvpsError.IncorrectPermissionType);
        }

        if (hasCard)
        {
            throw new OhvpsException(OhvpsError.PermissionTypeNotSupported);
        }

        // Bu demoda olay aboneliği servisi yok, dolayısıyla hiçbir YÖS'ün aboneliği olamaz.
        if (Has(IzinTur.AnlikBakiyeBildirimi))
        {
            throw new OhvpsException(OhvpsError.EventSubscriptionNotFound);
        }
    }

    private static bool IsValidIdentity(string type, string value) => type switch
    {
        KimlikTur.Tckn or KimlikTur.Ykn => ElevenDigits().IsMatch(value),
        KimlikTur.Pasaport => value.Length is >= 7 and <= 9,
        KimlikTur.MusteriNo => value.Length <= 30,
        _ => false,
    };

    private static bool IsValidCompanyIdentity(string type, string value) => type switch
    {
        KurumKimlikTur.Tckn => ElevenDigits().IsMatch(value),
        KurumKimlikTur.Vkn => value.Length == 10,
        KurumKimlikTur.MusteriNo => value.Length <= 30,
        _ => false,
    };

    private static DateTimeOffset EndOfDay(DateTimeOffset value) => OhvpsTime.StartOfDay(value).AddDays(1);

    [GeneratedRegex(@"\A[0-9]{11}\z")]
    private static partial Regex ElevenDigits();

    [GeneratedRegex(@"[?&]drmKod=[^&]+")]
    private static partial Regex StateParameter();
}
