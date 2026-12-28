using OpenBankingTr.Protocol;

namespace OpenBankingTr.Bank.Api;

public static class OhvpsEndpoints
{
    public static void MapOhvps(this IEndpointRouteBuilder app)
    {
        var accounts = app.MapGroup(OhvpsPaths.AccountInformation)
            .AddEndpointFilter<TransactionFilter>()
            .WithTags("Hesap Bilgisi Hizmeti");

        accounts.MapPost("/hesap-bilgisi-rizasi", async (ConsentService consents, OhvpsContext ohvps, CancellationToken ct) =>
                OhvpsResult.SignedCreated(await consents.CreateAsync(ohvps.ReadBody<HesapBilgisiRizasiIstegi>(), ct)))
            .AddEndpointFilter<IdempotencyFilter>()
            .Accepts<HesapBilgisiRizasiIstegi>("application/json")
            .Produces<HesapBilgisiRizasi>(StatusCodes.Status201Created)
            .WithSummary("Hesap bilgisi rızası oluşturur (B: yetki bekleniyor)");

        accounts.MapGet("/hesap-bilgisi-rizasi/{rizaNo}", async (
                string rizaNo, ConsentService consents, AutomaticQueryLimiter limiter, CancellationToken ct) =>
            {
                var consent = await consents.GetAsync(rizaNo, ct);
                await limiter.CountConsentQueryAsync(consent.RzBlg.RizaNo, ct);
                return OhvpsResult.SignedOk(consent);
            })
            .Produces<HesapBilgisiRizasi>()
            .WithSummary("Rızanın güncel durumunu döner");

        accounts.MapDelete("/hesap-bilgisi-rizasi/{rizaNo}", async (string rizaNo, ConsentService consents, CancellationToken ct) =>
            {
                await consents.CancelAsync(rizaNo, ct);
                return OhvpsResult.NoContent();
            })
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Rızayı YÖS üzerinden iptal eder (I/03)");

        accounts.MapGet("/hesaplar", async (AccountQueries queries, CancellationToken ct) =>
                OhvpsResult.Ok(await queries.ListAccountsAsync(ct)))
            .Produces<IReadOnlyList<HesapBilgileri>>()
            .WithSummary("Rıza verilen hesaplar");

        accounts.MapGet("/hesaplar/{hspRef}", async (string hspRef, AccountQueries queries, CancellationToken ct) =>
                OhvpsResult.Ok(await queries.GetAccountAsync(hspRef, ct)))
            .Produces<HesapBilgileri>()
            .WithSummary("Tek hesap");

        accounts.MapGet("/bakiye", async (AccountQueries queries, CancellationToken ct) =>
                OhvpsResult.Ok(await queries.ListBalancesAsync(ct)))
            .Produces<IReadOnlyList<BakiyeBilgileri>>()
            .WithSummary("Rıza verilen tüm hesapların bakiyeleri");

        accounts.MapGet("/hesaplar/{hspRef}/bakiye", async (string hspRef, AccountQueries queries, CancellationToken ct) =>
                OhvpsResult.Ok(await queries.GetBalanceAsync(hspRef, ct)))
            .Produces<BakiyeBilgileri>()
            .WithSummary("Tek hesabın bakiyesi");

        accounts.MapGet("/hesaplar/{hspRef}/islemler", async (string hspRef, AccountQueries queries, CancellationToken ct) =>
                OhvpsResult.Ok(await queries.ListTransactionsAsync(hspRef, ct)))
            .Produces<IslemBilgileri>()
            .WithSummary("Hesap hareketleri (sayfalı)");

        app.MapGroup(OhvpsPaths.StrongAuthentication)
            .AddEndpointFilter<TransactionFilter>()
            .WithTags("Güçlü Kimlik Doğrulama")
            .MapPost("/erisim-belirteci", async (TokenService tokens, OhvpsContext ohvps, CancellationToken ct) =>
                OhvpsResult.SignedOk(await tokens.ExchangeAsync(ohvps.ReadBody<ErisimBelirteciIstegi>(), ct)))
            .AddEndpointFilter<IdempotencyFilter>()
            .Accepts<ErisimBelirteciIstegi>("application/json")
            .Produces<ErisimBelirteci>()
            .WithSummary("Yetkilendirme kodu veya yenileme belirteci ile erişim belirteci alır");
    }
}
