using System.Globalization;
using Microsoft.EntityFrameworkCore;
using OpenBankingTr.Bank.Data;
using OpenBankingTr.Bank.Domain;
using OpenBankingTr.Bank.Security;
using OpenBankingTr.Protocol;

namespace OpenBankingTr.Bank.Api;

/// <summary>Hesap, bakiye ve işlem sorguları. Yalnız rızada seçilen hesaplara ve verilen izinlere cevap verir.</summary>
public sealed class AccountQueries(
    BankDbContext db, OhvpsContext ohvps, IHttpContextAccessor http, AutomaticQueryLimiter limiter, AuditLog audit, TimeProvider clock)
{
    private HttpContext Http => http.HttpContext!;

    public async Task<IReadOnlyList<HesapBilgileri>> ListAccountsAsync(CancellationToken cancellationToken)
    {
        var paging = new QueryReader(Http.Request.Query).ReadAccountPaging();
        var consent = await AuthorizeAsync(cancellationToken, IzinTur.TemelHesap);
        await limiter.CountAccountsQueryAsync(consent, "*", cancellationToken);
        var accounts = await ReadPageAsync(ConsentedAccounts(consent), paging, cancellationToken);
        audit.Add(AuditTypes.AccountsRead, consent);
        return [.. accounts.Select(account => ToAccount(account, consent))];
    }

    public async Task<HesapBilgileri> GetAccountAsync(string accountRef, CancellationToken cancellationToken)
    {
        var consent = await AuthorizeAsync(cancellationToken, IzinTur.TemelHesap);
        var account = await FindAccountAsync(consent, accountRef, cancellationToken);
        await limiter.CountAccountsQueryAsync(consent, accountRef, cancellationToken);
        audit.Add(AuditTypes.AccountsRead, consent, accountRef);
        return ToAccount(account, consent);
    }

    public async Task<IReadOnlyList<BakiyeBilgileri>> ListBalancesAsync(CancellationToken cancellationToken)
    {
        var paging = new QueryReader(Http.Request.Query).ReadAccountPaging();
        var consent = await AuthorizeAsync(cancellationToken, IzinTur.Bakiye);
        await limiter.CountBalanceQueryAsync(consent, "*", cancellationToken);
        var accounts = await ReadPageAsync(ConsentedAccounts(consent), paging, cancellationToken);
        audit.Add(AuditTypes.BalancesRead, consent);
        return [.. accounts.Select(ToBalance)];
    }

    public async Task<BakiyeBilgileri> GetBalanceAsync(string accountRef, CancellationToken cancellationToken)
    {
        var consent = await AuthorizeAsync(cancellationToken, IzinTur.Bakiye);
        var account = await FindAccountAsync(consent, accountRef, cancellationToken);
        await limiter.CountBalanceQueryAsync(consent, accountRef, cancellationToken);
        audit.Add(AuditTypes.BalancesRead, consent, accountRef);
        return ToBalance(account);
    }

    public async Task<IslemBilgileri> ListTransactionsAsync(string accountRef, CancellationToken cancellationToken)
    {
        var filter = new QueryReader(Http.Request.Query).ReadTransactionQuery();
        var consent = await AuthorizeAsync(
            cancellationToken, IzinTur.TemelIslem, IzinTur.AyrintiliIslem);
        var account = await FindAccountAsync(consent, accountRef, cancellationToken);
        filter.EnsureAllowed(consent, ohvps.InitiatedByUser);
        await limiter.CountTransactionQueryAsync(consent, account.Id, filter.Paging, cancellationToken);

        var (from, to) = (filter.From.ToUniversalTime(), filter.To.ToUniversalTime());
        var matches = db.Transactions.AsNoTracking()
            .Where(x => x.AccountId == account.Id && x.OccurredAt >= from && x.OccurredAt <= to)
            .Where(x => filter.MinAmount == null || x.Amount >= filter.MinAmount)
            .Where(x => filter.MaxAmount == null || x.Amount <= filter.MaxAmount)
            .Where(x => filter.Direction == null || x.Direction == filter.Direction);
        await WritePagingHeadersAsync(matches, filter.Paging, "islGrckZaman", cancellationToken);

        // Aynı saniyedeki işlemler sayfalar arasında yer değiştirmesin diye Id ikinci sıralama ölçütü.
        var ordered = filter.Paging.Descending
            ? matches.OrderByDescending(x => x.OccurredAt).ThenByDescending(x => x.Id)
            : matches.OrderBy(x => x.OccurredAt).ThenBy(x => x.Id);
        var rows = await TakePage(ordered, filter.Paging).ToListAsync(cancellationToken);

        audit.Add(AuditTypes.TransactionsRead, consent, accountRef);
        return new IslemBilgileri(
            account.Id.ToString(),
            [.. rows.Select(row => ToTransaction(row, account.Currency, consent.Has(IzinTur.AyrintiliIslem)))]);
    }

    private async Task<Consent> AuthorizeAsync(CancellationToken cancellationToken, params string[] anyOf)
    {
        var now = clock.GetUtcNow();
        var token = await db.FindTokenAsync(ohvps.AccessToken, TokenKind.Access, now, cancellationToken, includeExpired: true)
            ?? throw new OhvpsException(OhvpsError.InvalidToken);
        var consent = await db.ReadConsentAsync(token.ConsentId, now, cancellationToken);

        // Belirteç başka bir YÖS'ün eline geçse bile işe yaramaz.
        if (consent?.TppCode != ohvps.Tpp.Code)
        {
            throw new OhvpsException(OhvpsError.InvalidToken);
        }

        consent.EnsureStatus(RizaDurumu.YetkiKullanildi);
        if (token.ExpiresAt <= now)
        {
            throw new OhvpsException(OhvpsError.InvalidToken);
        }

        return anyOf.Any(consent.Has) ? consent : throw new OhvpsException(OhvpsError.PermissionNotGranted);
    }

    private IQueryable<Account> ConsentedAccounts(Consent consent) =>
        db.Accounts.AsNoTracking().Where(x => consent.AccountIds.Contains(x.Id));

    private async Task<Account> FindAccountAsync(Consent consent, string accountRef, CancellationToken cancellationToken) =>
        Guid.TryParse(accountRef, out var id)
        && await ConsentedAccounts(consent).SingleOrDefaultAsync(x => x.Id == id, cancellationToken) is { } account
            ? account
            : throw new OhvpsException(OhvpsError.NotFound);

    private async Task<List<Account>> ReadPageAsync(IQueryable<Account> accounts, Paging paging, CancellationToken cancellationToken)
    {
        await WritePagingHeadersAsync(accounts, paging, "hspRef", cancellationToken);
        var ordered = paging.Descending ? accounts.OrderByDescending(x => x.Id) : accounts.OrderBy(x => x.Id);
        return await TakePage(ordered, paging).ToListAsync(cancellationToken);
    }

    private static IQueryable<T> TakePage<T>(IQueryable<T> ordered, Paging paging) =>
        ordered.Skip((paging.Page - 1) * paging.Size).Take(paging.Size);

    private async Task WritePagingHeadersAsync<T>(
        IQueryable<T> matches, Paging paging, string sortField, CancellationToken cancellationToken)
    {
        var total = await matches.CountAsync(cancellationToken);
        Http.Response.Headers[OhvpsHeaders.TotalCount] = total.ToString(CultureInfo.InvariantCulture);
        Http.Response.Headers.Link = PageLinks.Create(Http.Request, paging, sortField, total);
    }

    private static HesapBilgileri ToAccount(Account account, Consent consent) => new()
    {
        RizaNo = consent.Id.ToString(),
        HspTml = new HesapTemel
        {
            HspRef = account.Id.ToString(),
            HspNo = account.Iban,
            HspShb = account.HolderName,
            SubeAdi = account.Branch,
            KisaAd = account.Nickname,
            PrBrm = account.Currency,
            HspTur = account.CompanyId is null ? "B" : "T",
            HspTip = account.Type,
            HspUrunAdi = account.ProductName,
            HspDrm = account.Status,
        },
        HspDty = consent.Has(IzinTur.AyrintiliHesap) ? new HesapDetay(account.OpenedAt) : null,
    };

    private BakiyeBilgileri ToBalance(Account account) => new(
        account.Id.ToString(),
        new Bakiye
        {
            BkyTtr = OhvpsFormat.Amount(account.Balance, account.Currency),
            BlkTtr = account.BlockedAmount > 0 ? OhvpsFormat.Amount(account.BlockedAmount, account.Currency) : null,
            PrBrm = account.Currency,
            BkyZmn = clock.GetUtcNow(),
            KrdHsp = account.OverdraftLimit is { } limit
                ? new KrediliHesap(OhvpsFormat.Amount(limit, account.Currency), KrdDhlGstr: "0")
                : null,
        });

    private static Islem ToTransaction(AccountTransaction row, string currency, bool withDetail) => new(
        new IslemTemel
        {
            IslNo = row.TransactionNo,
            RefNo = row.ReferenceNo,
            IslTtr = OhvpsFormat.Amount(row.Amount, currency),
            GnclBky = OhvpsFormat.Amount(row.BalanceAfter, currency),
            PrBrm = currency,
            IslGrckZaman = row.OccurredAt,
            Kanal = row.Channel,
            BrcAlc = row.Direction,
            IslTur = row.Type,
            IslAmc = row.Purpose,
        },
        withDetail
            ? new IslemDetay(
                OhvpsFormat.MaskDescription(row.Description),
                row.CounterpartyName is null && row.CounterpartyIban is null
                    ? null
                    : new KarsiTaraf(
                        row.CounterpartyIban is { } iban ? OhvpsFormat.MaskIban(iban) : null, row.CounterpartyName))
            : null);
}
