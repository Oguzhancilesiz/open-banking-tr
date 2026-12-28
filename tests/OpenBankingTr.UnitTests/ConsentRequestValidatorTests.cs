using OpenBankingTr.Bank.Domain;
using OpenBankingTr.Protocol;

namespace OpenBankingTr.UnitTests;

public sealed class ConsentRequestValidatorTests
{
    private static readonly DateTimeOffset Now = new(2027, 3, 10, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Valid_request_is_accepted()
    {
        var result = Validate(Request());
        Assert.Equal(["01", "03", "04", "05"], result.Permissions);
        Assert.Equal("9901", result.TppCode);
    }

    [Fact]
    public void Empty_request_reports_every_missing_field_at_once()
    {
        var error = Fails(new HesapBilgisiRizasiIstegi());
        Assert.Equal(OhvpsError.InvalidFormat, error.Error);
        Assert.Superset(
            new HashSet<string>
            {
                "katilimciBlg.hhsKod", "katilimciBlg.yosKod", "kmlk.kmlkTur", "kmlk.kmlkVrs", "kmlk.ohkTur",
                "gkd", "hspBlg.iznBlg.iznTur", "hspBlg.iznBlg.erisimIzniSonTrh",
            },
            error.FieldErrors!.Select(x => x.Field).ToHashSet());
    }

    [Theory]
    [InlineData("03", "TR.OHVPS.Business.IncorrectPermissionType")] // 01 olmadan
    [InlineData("01,05", "TR.OHVPS.Business.IncorrectPermissionType")] // 04 olmadan 05
    [InlineData("01,06", "TR.OHVPS.Business.IncorrectPermissionType")] // 03 olmadan 06
    [InlineData("01,03,06", "TR.OHVPS.Business.EventSubscriptionNotFound")]
    [InlineData("07", "TR.OHVPS.Business.PermissionTypeNotSupported")] // kartlar kapsam dışı
    [InlineData("01,01", "TR.OHVPS.Resource.InvalidFormat")]
    [InlineData("01,99", "TR.OHVPS.Resource.InvalidFormat")]
    public void Permission_combinations_are_checked(string codes, string expectedCode)
    {
        var list = codes.Split(',');
        var needsDates = list.Contains("04") || list.Contains("05");
        var error = Fails(Request(x => x with
        {
            IznTur = list,
            HesapIslemBslZmn = needsDates ? x.HesapIslemBslZmn : null,
            HesapIslemBtsZmn = needsDates ? x.HesapIslemBtsZmn : null,
        }));
        Assert.Equal(expectedCode, error.Error.Code);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(6, true)]
    [InlineData(7, false)]
    public void Individual_consent_lasts_at_most_six_months(int months, bool valid)
    {
        var request = Request(x => x with { ErisimIzniSonTrh = Now.AddMonths(months) });
        if (valid)
        {
            Validate(request);
        }
        else
        {
            Assert.Contains(Fails(request).FieldErrors!, x => x.Field == "hspBlg.iznBlg.erisimIzniSonTrh");
        }
    }

    [Fact]
    public void Transaction_dates_need_a_transaction_permission() =>
        Assert.Contains(Fails(Request(x => x with { IznTur = ["01"] })).FieldErrors!, x => x.Field == "hspBlg.iznBlg.hesapIslemBslZmn");

    [Fact]
    public void Redirect_address_needs_state() =>
        Assert.Contains(
            Fails(Request() with { Gkd = new Gkd { YetYntm = "Y", YonAdr = "https://tpp.example/donus" } }).FieldErrors!,
            x => x.Field == "gkd.yonAdr");

    [Fact]
    public void Decoupled_authentication_is_not_supported() =>
        Assert.Equal(OhvpsError.DecoupledNotSupported, Fails(Request() with { Gkd = new Gkd { YetYntm = "A" } }).Error);

    [Fact]
    public void Another_tpp_code_in_the_body_is_rejected() =>
        Assert.Equal(OhvpsError.InvalidTpp, Fails(Request() with { KatilimciBlg = new KatilimciBilgisi("9001", "9902") }).Error);

    private static HesapBilgisiRizasiIstegi Request(Func<IzinBilgisi, IzinBilgisi>? change = null)
    {
        var permissions = new IzinBilgisi
        {
            IznTur = ["05", "01", "04", "03"],
            ErisimIzniSonTrh = Now.AddMonths(3),
            HesapIslemBslZmn = Now.AddMonths(-3),
            HesapIslemBtsZmn = Now.AddMonths(3),
        };
        return new HesapBilgisiRizasiIstegi
        {
            KatilimciBlg = new KatilimciBilgisi("9001", "9901"),
            Gkd = new Gkd { YetYntm = "Y", YonAdr = "https://tpp.example/donus?drmKod=abc" },
            Kmlk = new Kimlik { KmlkTur = "K", KmlkVrs = "10000000146", OhkTur = "B" },
            HspBlg = new HesapBilgisi(change?.Invoke(permissions) ?? permissions),
        };
    }

    private static ConsentRequest Validate(HesapBilgisiRizasiIstegi request) =>
        ConsentRequestValidator.Validate(request, "9001", "9901", Now);

    private static OhvpsException Fails(HesapBilgisiRizasiIstegi request) => Assert.Throws<OhvpsException>(() => Validate(request));
}
