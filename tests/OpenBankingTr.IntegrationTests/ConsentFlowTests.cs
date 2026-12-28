using System.Net;
using Microsoft.EntityFrameworkCore;
using OpenBankingTr.IntegrationTests.Infrastructure;
using OpenBankingTr.Protocol;

namespace OpenBankingTr.IntegrationTests;

public sealed class ConsentFlowTests(PostgresFixture postgres) : BankTest(postgres)
{
    [Fact]
    public async Task Consent_goes_from_waiting_to_used()
    {
        var consent = await Tpp.CreateConsentAsync();
        Assert.Equal("B", consent.RzBlg.RizaDrm);
        Assert.StartsWith($"{BankFactory.Address}/gkd/giris?rizaNo=", consent.Gkd.HhsYonAdr, StringComparison.Ordinal);

        using var browser = OpenBrowser();
        var query = await browser.ApproveAsync(consent, "10000001");
        Assert.Equal("state-123", query["drmKod"]);
        Assert.Equal(consent.RzBlg.RizaNo, query["rizaNo"]);
        Assert.Equal("H", query["rizaTip"]);
        await AssertConsentAsync(consent.RzBlg.RizaNo, "Y");

        var token = (await Tpp.RedeemAsync(consent.RzBlg.RizaNo, query["yetKod"]!)).Read<ErisimBelirteci>();
        Assert.Equal(24 * 60 * 60, token.GecerlilikSuresi);
        await AssertConsentAsync(consent.RzBlg.RizaNo, "K");
    }

    [Fact]
    public async Task Secrets_are_stored_only_as_hashes()
    {
        var (consentNo, token) = await ConnectAsync();
        var dump = await Bank.QueryAsync(async db =>
        {
            var stored = await db.Tokens.AsNoTracking().ToListAsync(Cancellation);
            var responses = await db.IdempotentResponses.AsNoTracking().ToListAsync(Cancellation);
            return string.Join('\n', stored.Select(x => Convert.ToHexString(x.Hash)))
                + string.Join('\n', responses.Select(x => System.Text.Encoding.Latin1.GetString(x.ProtectedBody)));
        });
        Assert.DoesNotContain(token.Belirtec, dump, StringComparison.Ordinal);
        Assert.DoesNotContain(token.YenilemeBelirteci, dump, StringComparison.Ordinal);
        Assert.DoesNotContain(consentNo, dump, StringComparison.Ordinal);
    }

    [Fact]
    public async Task New_request_replaces_a_waiting_one_but_not_an_active_one()
    {
        var first = await Tpp.CreateConsentAsync();
        var second = await Tpp.CreateConsentAsync();
        await AssertConsentAsync(first.RzBlg.RizaNo, "I", "01");
        await AssertConsentAsync(second.RzBlg.RizaNo, "B");

        await ConnectAsync();
        (await Tpp.PostConsentAsync()).AssertError(OhvpsError.ConsentAlreadyExists);
    }

    [Fact]
    public async Task Concurrent_requests_leave_one_waiting_consent()
    {
        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Tpp.PostConsentAsync()));
        Assert.All(responses, x => Assert.Equal(HttpStatusCode.Created, x.Status));
        Assert.Equal(1, await Bank.QueryAsync(db => db.Consents.CountAsync(x => x.Status == "B", Cancellation)));
    }

    [Fact]
    public async Task Updating_a_consent_closes_the_old_one_when_the_new_one_is_used()
    {
        var (oldNo, oldToken) = await ConnectAsync();
        var (newNo, code) = await AuthorizeAsync(Tpp.NewRequest("01") with { OncekiRizaNo = oldNo });
        await AssertConsentAsync(oldNo, "K"); // yenisi devreye girene kadar eskisi çalışır

        // Yanlış kod eski rızayı düşürmemeli.
        (await Tpp.RedeemAsync(newNo, "wrong")).AssertError(OhvpsError.InvalidToken);
        await AssertConsentAsync(oldNo, "K");

        Assert.Equal(HttpStatusCode.OK, (await Tpp.RedeemAsync(newNo, code)).Status);
        await AssertConsentAsync(oldNo, "I", "15");
        await AssertConsentAsync(newNo, "K");
        (await Tpp.GetAsync("/hesaplar", oldToken.Belirtec)).AssertError(OhvpsError.ConsentRevoked);
    }

    [Fact]
    public async Task Only_a_used_consent_of_the_same_customer_can_be_updated()
    {
        var waiting = await Tpp.CreateConsentAsync();
        (await Tpp.PostConsentAsync(Tpp.NewRequest() with { OncekiRizaNo = waiting.RzBlg.RizaNo }))
            .AssertError(OhvpsError.ConsentStatusNotForUpdate);
        (await Tpp.PostConsentAsync(Tpp.NewCorporateRequest() with { OncekiRizaNo = waiting.RzBlg.RizaNo }))
            .AssertError(OhvpsError.CustomerNotFound);
        (await Tpp.PostConsentAsync(Tpp.NewRequest() with { OncekiRizaNo = Guid.NewGuid().ToString() }))
            .AssertError(OhvpsError.NotFound);
    }

    [Fact]
    public async Task Repeating_a_request_id_returns_the_same_response_for_five_minutes()
    {
        var requestId = Guid.NewGuid().ToString();
        var request = Tpp.NewRequest();
        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Tpp.PostConsentAsync(request, UseRequestId)));
        Assert.Single(responses.Select(x => x.Read<HesapBilgisiRizasi>().RzBlg.RizaNo).Distinct());

        Bank.Clock.Advance(TimeSpan.FromMinutes(5));
        var later = await Tpp.PostConsentAsync(request, UseRequestId);
        Assert.NotEqual(responses[0].Read<HesapBilgisiRizasi>().RzBlg.RizaNo, later.Read<HesapBilgisiRizasi>().RzBlg.RizaNo);

        void UseRequestId(HttpRequestMessage message)
        {
            message.Headers.Remove(OhvpsHeaders.RequestId);
            message.Headers.Add(OhvpsHeaders.RequestId, requestId);
        }
    }

    [Fact]
    public async Task Tpp_cancels_with_a_matching_access_token()
    {
        var (consentNo, token) = await ConnectAsync();
        (await Tpp.DeleteConsentAsync(consentNo)).AssertError(OhvpsError.InvalidToken);

        Assert.Equal(HttpStatusCode.NoContent, (await Tpp.DeleteConsentAsync(consentNo, token.Belirtec)).Status);
        await AssertConsentAsync(consentNo, "I", "03");
        (await Tpp.GetAsync("/hesaplar", token.Belirtec)).AssertError(OhvpsError.ConsentRevoked);
        (await Tpp.RefreshAsync(consentNo, token.YenilemeBelirteci)).AssertError(OhvpsError.ConsentRevoked);
        (await Tpp.DeleteConsentAsync(consentNo, token.Belirtec)).AssertError(OhvpsError.ConsentRevoked);
    }

    [Fact]
    public async Task Timeouts_are_visible_before_and_after_housekeeping()
    {
        var consent = await Tpp.CreateConsentAsync();
        Bank.Clock.Advance(TimeSpan.FromMinutes(5));
        await AssertConsentAsync(consent.RzBlg.RizaNo, "I", "04");
        Assert.Equal("B", await StoredStatusAsync());

        await Bank.RunHousekeepingAsync();
        Assert.Equal("I", await StoredStatusAsync());

        Task<string> StoredStatusAsync() => Bank.QueryAsync(db => db.Consents.Select(x => x.Status).SingleAsync(Cancellation));
    }

    [Fact]
    public async Task Consent_ends_on_its_last_day()
    {
        var (consentNo, token) = await ConnectAsync();
        Bank.Clock.Advance(TimeSpan.FromDays(100));
        Tpp.ForgetGatewayToken();
        await AssertConsentAsync(consentNo, "S");
        (await Tpp.RefreshAsync(consentNo, token.YenilemeBelirteci)).AssertError(OhvpsError.ConsentRevoked);
    }

    [Fact]
    public async Task Audit_trail_is_append_only()
    {
        await ConnectAsync();
        var types = await Bank.QueryAsync(db => db.AuditEvents.OrderBy(x => x.Id).Select(x => x.Type).ToListAsync(Cancellation));
        Assert.Equal(["consent.created", "sca.completed", "consent.authorized", "consent.used"], types);

        await Assert.ThrowsAsync<Npgsql.PostgresException>(() =>
            Bank.QueryAsync(db => db.AuditEvents.ExecuteDeleteAsync(Cancellation)));
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() =>
            Bank.QueryAsync(db => db.AuditEvents.ExecuteUpdateAsync(x => x.SetProperty(e => e.Detail, "changed"), Cancellation)));
    }
}
