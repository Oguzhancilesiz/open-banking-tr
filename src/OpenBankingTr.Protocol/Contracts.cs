using System.Text.Json.Serialization;

namespace OpenBankingTr.Protocol;

// Alan adları ÖHVPS 2.0.1 tablolarındaki JSON adlarıyla birebir aynıdır (camelCase politikasıyla yazılır).
// İstek nesnelerinde her alan null olabilir: eksik alanı biz tespit eder, fieldErrors içinde bildiririz.

public sealed record KatilimciBilgisi(string? HhsKod, string? YosKod);

public sealed record Gkd
{
    public string? YetYntm { get; init; }
    public string? YonAdr { get; init; }
    public string? HhsYonAdr { get; init; }
    public DateTimeOffset? YetTmmZmn { get; init; }
}

public sealed record Kimlik
{
    public string? KmlkTur { get; init; }
    public string? KmlkVrs { get; init; }
    public string? KrmKmlkTur { get; init; }
    public string? KrmKmlkVrs { get; init; }
    public string? OhkTur { get; init; }
}

public sealed record IzinBilgisi
{
    public IReadOnlyList<string>? IznTur { get; init; }
    public DateTimeOffset? ErisimIzniSonTrh { get; init; }
    public DateTimeOffset? HesapIslemBslZmn { get; init; }
    public DateTimeOffset? HesapIslemBtsZmn { get; init; }
}

public sealed record HesapBilgisi(IzinBilgisi? IznBlg);

/// <summary>Tablo 12</summary>
public sealed record HesapBilgisiRizasiIstegi
{
    public string? OncekiRizaNo { get; init; }
    public KatilimciBilgisi? KatilimciBlg { get; init; }
    public Gkd? Gkd { get; init; }
    public Kimlik? Kmlk { get; init; }
    public HesapBilgisi? HspBlg { get; init; }
}

public sealed record RizaBilgileri
{
    public required string RizaNo { get; init; }
    public required DateTimeOffset OlusZmn { get; init; }
    public required DateTimeOffset GnclZmn { get; init; }
    public required string RizaDrm { get; init; }
    public string? RizaIptDtyKod { get; init; }
}

/// <summary>Tablo 13</summary>
public sealed record HesapBilgisiRizasi
{
    public string? OncekiRizaNo { get; init; }
    public required RizaBilgileri RzBlg { get; init; }
    public required Kimlik Kmlk { get; init; }
    public required KatilimciBilgisi KatilimciBlg { get; init; }
    public required Gkd Gkd { get; init; }
    public required HesapBilgisi HspBlg { get; init; }
}

public sealed record ErisimBelirteciIstegi
{
    public string? RizaNo { get; init; }
    public string? RizaTip { get; init; }
    public string? YetTip { get; init; }
    public string? YetKod { get; init; }
    public string? YenilemeBelirteci { get; init; }
}

public sealed record ErisimBelirteci
{
    /// <summary>C# üye adı tip adıyla aynı olamayacağı için JSON adı ayrıca verilir.</summary>
    [JsonPropertyName("erisimBelirteci")]
    public required string Belirtec { get; init; }
    public required long GecerlilikSuresi { get; init; }
    public required string YenilemeBelirteci { get; init; }
    public required long YenilemeBelirteciGecerlilikSuresi { get; init; }
}

public sealed record HesapTemel
{
    public required string HspRef { get; init; }
    public string? HspNo { get; init; }
    public required string HspShb { get; init; }
    public string? SubeAdi { get; init; }
    public string? KisaAd { get; init; }
    public required string PrBrm { get; init; }
    public required string HspTur { get; init; }
    public required string HspTip { get; init; }
    public string? HspUrunAdi { get; init; }
    public required string HspDrm { get; init; }
}

public sealed record HesapDetay(DateTimeOffset HspAclsTrh);

/// <summary>Tablo 15</summary>
public sealed record HesapBilgileri
{
    public required string RizaNo { get; init; }
    public required HesapTemel HspTml { get; init; }
    public HesapDetay? HspDty { get; init; }
}

public sealed record KrediliHesap(string KulKrdTtr, string KrdDhlGstr);

public sealed record Bakiye
{
    public required string BkyTtr { get; init; }
    public string? BlkTtr { get; init; }
    public required string PrBrm { get; init; }
    public required DateTimeOffset BkyZmn { get; init; }
    public KrediliHesap? KrdHsp { get; init; }
}

/// <summary>Tablo 17</summary>
public sealed record BakiyeBilgileri(string HspRef, Bakiye Bky);

public sealed record IslemTemel
{
    public required string IslNo { get; init; }
    public required string RefNo { get; init; }
    public required string IslTtr { get; init; }
    public required string GnclBky { get; init; }
    public required string PrBrm { get; init; }
    public required DateTimeOffset IslGrckZaman { get; init; }
    public required string Kanal { get; init; }
    public required string BrcAlc { get; init; }
    public required string IslTur { get; init; }
    public required string IslAmc { get; init; }
}

public sealed record KarsiTaraf([property: JsonPropertyName("krsMskIBAN")] string? KrsMskIban, string? KrsUnvan);

public sealed record IslemDetay(string IslAcklm, KarsiTaraf? KrsTrf);

public sealed record Islem(IslemTemel IslTml, IslemDetay? IslDty);

/// <summary>Tablo 19</summary>
public sealed record IslemBilgileri(string HspRef, IReadOnlyList<Islem> Isller);
