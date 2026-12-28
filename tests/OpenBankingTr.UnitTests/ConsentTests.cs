using OpenBankingTr.Bank.Domain;
using OpenBankingTr.Protocol;

namespace OpenBankingTr.UnitTests;

public sealed class ConsentTests
{
    private static readonly DateTimeOffset Now = new(2027, 3, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid[] Accounts = [Guid.NewGuid()];

    [Fact]
    public void Happy_path_goes_from_waiting_to_used_to_ended()
    {
        var consent = NewConsent();
        Assert.Equal("B", consent.Status);

        var code = consent.Authorize(Accounts, Now.AddMinutes(1));
        Assert.Equal("Y", consent.Status);

        consent.RedeemAuthorizationCode(code, Now.AddMinutes(2));
        Assert.Equal("K", consent.Status);
        Assert.Null(consent.AuthorizationCodeHash);

        Assert.False(consent.ApplyTimeouts(consent.AccessUntil.AddSeconds(-1)));
        Assert.True(consent.ApplyTimeouts(consent.AccessUntil));
        Assert.Equal("S", consent.Status);
        Assert.Null(consent.CancelCode);
    }

    [Fact]
    public void Waiting_consent_times_out_with_code_04()
    {
        var consent = NewConsent();
        Assert.False(consent.ApplyTimeouts(Now.AddMinutes(5).AddTicks(-1)));
        Assert.True(consent.ApplyTimeouts(Now.AddHours(3)));
        Assert.Equal(("I", "04"), (consent.Status, consent.CancelCode));
        Assert.Equal(Now.AddMinutes(5), consent.UpdatedAt); // zamanlayıcının çalıştığı an değil
    }

    [Fact]
    public void Unused_authorization_code_times_out_with_code_05()
    {
        var consent = NewConsent();
        var code = consent.Authorize(Accounts, Now);
        consent.ApplyTimeouts(Now.AddMinutes(5));
        Assert.Equal(("I", "05"), (consent.Status, consent.CancelCode));
        AssertError(OhvpsError.ConsentRevoked, () => consent.RedeemAuthorizationCode(code, Now.AddMinutes(5)));
    }

    [Fact]
    public void Authorization_code_works_once()
    {
        var consent = NewConsent();
        var code = consent.Authorize(Accounts, Now);
        AssertError(OhvpsError.InvalidToken, () => consent.RedeemAuthorizationCode("wrong", Now));
        consent.RedeemAuthorizationCode(code, Now);
        AssertError(OhvpsError.ConsentMismatch, () => consent.RedeemAuthorizationCode(code, Now));
    }

    [Fact]
    public void Closed_consent_cannot_change_again()
    {
        var consent = NewConsent();
        consent.Cancel(RizaIptalDetayKodu.KullaniciVazgecti, Now);
        AssertError(OhvpsError.ConsentRevoked, () => consent.Cancel(RizaIptalDetayKodu.KullaniciYosUzerinden, Now));
        Assert.Throws<InvalidOperationException>(() => consent.Authorize(Accounts, Now));
        Assert.Equal("13", consent.CancelCode);
    }

    [Theory]
    [InlineData(true, false, "2027-02-01T00:00:00+03:00", "2027-03-01T00:00:00+03:00", true)]
    [InlineData(true, false, "2027-02-01T00:00:00+03:00", "2027-03-01T00:00:01+03:00", false)]
    [InlineData(true, true, "2027-02-01T00:00:00+03:00", "2027-02-08T00:00:00+03:00", true)]
    [InlineData(true, true, "2027-02-01T00:00:00+03:00", "2027-02-09T00:00:00+03:00", false)]
    [InlineData(false, false, "2027-02-01T00:00:00+03:00", "2027-02-02T00:00:00+03:00", true)]
    [InlineData(false, false, "2027-02-01T00:00:00+03:00", "2027-02-02T00:00:01+03:00", false)]
    [InlineData(true, false, "2027-02-02T00:00:00+03:00", "2027-02-01T00:00:00+03:00", false)]
    [InlineData(true, false, "2026-12-01T00:00:00+03:00", "2026-12-10T00:00:00+03:00", false)] // rıza aralığının dışında
    public void Transaction_window_depends_on_customer_and_initiator(bool byUser, bool corporate, string from, string to, bool allowed)
    {
        Assert.True(OhvpsTime.TryParse(from, out var start));
        Assert.True(OhvpsTime.TryParse(to, out var end));
        var query = new TransactionQuery(start, end, null, null, null, new Paging(1, 100, true));
        var consent = NewConsent(corporate);

        if (allowed)
        {
            query.EnsureAllowed(consent, byUser);
        }
        else
        {
            AssertError(OhvpsError.InvalidStartEndTime, () => query.EnsureAllowed(consent, byUser));
        }
    }

    [Fact]
    public void Customer_is_locked_after_five_failures()
    {
        var customer = new Customer { Id = Guid.NewGuid(), CustomerNo = "1", FullName = "Test" };
        for (var i = 0; i < 4; i++)
        {
            customer.RegisterFailedLogin(Now);
        }

        Assert.False(customer.IsLocked(Now));
        customer.RegisterFailedLogin(Now);
        Assert.True(customer.IsLocked(Now.AddMinutes(14)));
        Assert.False(customer.IsLocked(Now.AddMinutes(15)));
    }

    private static void AssertError(OhvpsError expected, Action action) =>
        Assert.Equal(expected, Assert.Throws<OhvpsException>(action).Error);

    private static Consent NewConsent(bool corporate = false) => Consent.Create(
        new ConsentRequest
        {
            TppCode = "9901",
            IdentityType = "K",
            IdentityValue = "10000000146",
            RedirectUri = "https://tpp.example/donus?drmKod=1",
            Permissions = ["01", "04"],
            AccessUntil = Now.AddMonths(3),
            TransactionsFrom = Now.AddMonths(-2),
            TransactionsTo = Now.AddMonths(3),
        },
        new ConsentOwner(Guid.NewGuid(), corporate ? Guid.NewGuid() : null),
        Now);
}
