using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using OpenBankingTr.Protocol;

namespace OpenBankingTr.Tpp;

/// <summary>Rıza akışının YÖS tarafı: başlat, dönüşü doğrula, belirteci taze tut, iptal et.</summary>
public sealed class BankConnection(BankClient bank, BankLinkStore store, IOptions<TppOptions> options, TimeProvider clock) : IDisposable
{
    public const string CallbackPath = "/baglan/donus";

    private static readonly string[] Permissions =
        [IzinTur.TemelHesap, IzinTur.AyrintiliHesap, IzinTur.Bakiye, IzinTur.TemelIslem, IzinTur.AyrintiliIslem];

    private readonly SemaphoreSlim _refreshLock = new(1, 1);

    /// <summary>Rızayı oluşturur ve müşterinin gideceği banka adresini döner.</summary>
    public async Task<string> StartAsync(Kimlik identity, int months, CancellationToken cancellationToken)
    {
        var state = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(24));
        var today = OhvpsTime.StartOfDay(clock.GetUtcNow());
        var consent = await bank.CreateConsentAsync(new HesapBilgisiRizasiIstegi
        {
            KatilimciBlg = new KatilimciBilgisi(options.Value.AspspCode, options.Value.Code),
            Gkd = new Gkd
            {
                YetYntm = GkdTur.Yonlendirmeli,
                YonAdr = $"{options.Value.PublicBaseUrl.TrimEnd('/')}{CallbackPath}?drmKod={state}",
            },
            Kmlk = identity,
            HspBlg = new HesapBilgisi(new IzinBilgisi
            {
                IznTur = Permissions,
                ErisimIzniSonTrh = today.AddMonths(months),
                HesapIslemBslZmn = today.AddMonths(-3),
                HesapIslemBtsZmn = today.AddMonths(months),
            }),
        }, cancellationToken);

        store.Start(new BankLink
        {
            ConsentNo = consent.RzBlg.RizaNo,
            IsCorporate = identity.OhkTur == OhkTur.Kurumsal,
            State = state,
            AccessUntil = consent.HspBlg.IznBlg!.ErisimIzniSonTrh!.Value,
        });
        return consent.Gkd.HhsYonAdr ?? throw new BankException("MissingRedirect", "Banka yönlendirme adresi vermedi.");
    }

    /// <summary>
    /// Banka dönüşü. drmKod bu tarayıcının başlattığı istekle eşleşmiyorsa hiçbir şey yapılmaz;
    /// aksi halde saldırgan kendi yetki kodunu kurbanın oturumuna bağlayabilirdi (CSRF).
    /// </summary>
    public async Task<string?> CompleteAsync(BankCallback callback, CancellationToken cancellationToken)
    {
        var link = store.Current;
        if (link?.State is null || !AreEqual(link.State, callback.State) || !AreEqual(link.ConsentNo, callback.ConsentNo))
        {
            return "Bu dönüş, senin başlattığın bir bağlantıya ait değil. Lütfen yeniden başla.";
        }

        if (callback.Status != RizaDurumu.Yetkilendirildi || string.IsNullOrEmpty(callback.Code))
        {
            store.Remove();
            return DescribeCancellation(callback.CancelCode);
        }

        store.Update(link with { State = null }); // tek kullanımlık
        var token = await bank.GetTokenAsync(new ErisimBelirteciIstegi
        {
            RizaNo = link.ConsentNo,
            RizaTip = RizaTip.HesapBilgisi,
            YetTip = YetTip.YetkiKodu,
            YetKod = callback.Code,
        }, cancellationToken);
        store.Update(WithToken(link, token));
        return null;
    }

    public async Task<string> GetAccessTokenAsync(BankLink link, CancellationToken cancellationToken)
    {
        if (IsFresh(link))
        {
            return link.AccessToken!;
        }

        await _refreshLock.WaitAsync(cancellationToken);
        try
        {
            var latest = store.Current ?? link;
            if (IsFresh(latest))
            {
                return latest.AccessToken!;
            }

            var token = await bank.GetTokenAsync(new ErisimBelirteciIstegi
            {
                RizaNo = latest.ConsentNo,
                RizaTip = RizaTip.HesapBilgisi,
                YetTip = YetTip.YenilemeBelirteci,
                YenilemeBelirteci = latest.RefreshToken,
            }, cancellationToken);
            store.Update(WithToken(latest, token));
            return token.Belirtec;
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken)
    {
        if (store.Current is { IsConnected: true } link)
        {
            try
            {
                await bank.CancelConsentAsync(link.ConsentNo, await GetAccessTokenAsync(link, cancellationToken), cancellationToken);
            }
            catch (BankException e) when (e.Code == OhvpsError.ConsentRevoked.Code)
            {
                // Müşteri izni bankadan zaten iptal etmiş; sonuç aynı.
            }
        }

        store.Remove();
    }

    public void Dispose() => _refreshLock.Dispose();

    private bool IsFresh(BankLink link) => link.AccessTokenExpiresAt > clock.GetUtcNow().AddMinutes(1);

    private BankLink WithToken(BankLink link, ErisimBelirteci token) => link with
    {
        State = null,
        AccessToken = token.Belirtec,
        AccessTokenExpiresAt = clock.GetUtcNow().AddSeconds(token.GecerlilikSuresi),
        RefreshToken = token.YenilemeBelirteci,
    };

    private static bool AreEqual(string expected, string? actual) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(actual ?? ""));

    private static string DescribeCancellation(string? code) => code switch
    {
        RizaIptalDetayKodu.KullaniciVazgecti => "Paylaşımdan vazgeçtin. Hiçbir bilgi alınmadı.",
        RizaIptalDetayKodu.KimlikUyusmazligi => "Bankaya giriş yapan kişi ile burada yazdığın kimlik aynı değil.",
        RizaIptalDetayKodu.UygunUrunYok => "Bankada paylaşılabilecek açık bir hesabın bulunamadı.",
        RizaIptalDetayKodu.HesapYetkiSorunu => "Bu kurumun hesaplarını paylaşma yetkin yok.",
        RizaIptalDetayKodu.MukerrerRizaNo => "Bu bağlantı daha önce kullanılmış. Güvenliğin için iptal edildi, yeniden başlat.",
        _ => "Banka paylaşımı tamamlayamadı. Yeniden deneyebilirsin.",
    };
}

public sealed record BankCallback(string? State, string? ConsentNo, string? Status, string? Code, string? CancelCode);
