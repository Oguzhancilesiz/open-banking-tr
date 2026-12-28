namespace OpenBankingTr.Protocol;

/// <summary>TR.OHVPS.DataCode.RizaDurumu (hesap bilgisi hizmetinde kullanılanlar).</summary>
public static class RizaDurumu
{
    public const string YetkiBekleniyor = "B";
    public const string Yetkilendirildi = "Y";
    public const string YetkiKullanildi = "K";
    public const string YetkiSonlandirildi = "S";
    public const string YetkiIptal = "I";
}

/// <summary>TR.OHVPS.DataCode.RizaIptDtyKod</summary>
public static class RizaIptalDetayKodu
{
    public const string YeniRizaTalebi = "01";
    public const string KullaniciHhsUzerinden = "02";
    public const string KullaniciYosUzerinden = "03";
    public const string SureAsimiYetkiBekleniyor = "04";
    public const string SureAsimiYetkilendirildi = "05";
    public const string MukerrerRizaNo = "07";
    public const string KimlikUyusmazligi = "08";
    public const string UygunUrunYok = "09";
    public const string HesapYetkiSorunu = "11";
    public const string HhsKontrolleriAsilamadi = "12";
    public const string KullaniciVazgecti = "13";
    public const string RizaGuncelleme = "15";
}

/// <summary>TR.OHVPS.DataCode.IzinTur</summary>
public static class IzinTur
{
    public const string TemelHesap = "01";
    public const string AyrintiliHesap = "02";
    public const string Bakiye = "03";
    public const string TemelIslem = "04";
    public const string AyrintiliIslem = "05";
    public const string AnlikBakiyeBildirimi = "06";
    public const string TemelKart = "07";
    public const string DetayliKart = "08";
    public const string AyrintiliKartIslem = "09";

    public static readonly IReadOnlyDictionary<string, string> Aciklamalar = new Dictionary<string, string>
    {
        [TemelHesap] = "Temel hesap bilgisi",
        [AyrintiliHesap] = "Ayrıntılı hesap bilgisi",
        [Bakiye] = "Bakiye bilgisi",
        [TemelIslem] = "Temel işlem bilgisi",
        [AyrintiliIslem] = "Ayrıntılı işlem bilgisi",
        [AnlikBakiyeBildirimi] = "Anlık bakiye bildirimi",
        [TemelKart] = "Temel kart bilgisi",
        [DetayliKart] = "Detaylı kart bilgisi",
        [AyrintiliKartIslem] = "Ayrıntılı kart işlem bilgisi",
    };
}

public static class OhkTur
{
    public const string Bireysel = "B";
    public const string Kurumsal = "K";
}

public static class KimlikTur
{
    public const string Tckn = "K";
    public const string MusteriNo = "M";
    public const string Ykn = "Y";
    public const string Pasaport = "P";
}

public static class KurumKimlikTur
{
    public const string Tckn = "K";
    public const string MusteriNo = "M";
    public const string Vkn = "V";
}

public static class GkdTur
{
    public const string Yonlendirmeli = "Y";
    public const string Ayrik = "A";
}

public static class PsuInitiated
{
    public const string Kullanici = "E";
    public const string Sistem = "H";
}

public static class YetTip
{
    public const string YetkiKodu = "yet_kod";
    public const string YenilemeBelirteci = "yenileme_belirteci";
}

public static class RizaTip
{
    public const string HesapBilgisi = "H";
}

public static class BrcAlc
{
    public const string Borc = "B";
    public const string Alacak = "A";
}

public static class HesapDurumu
{
    public const string Aktif = "AKTIF";
    public const string Pasif = "PASIF";
    public const string Kapali = "KAPALI";
}
