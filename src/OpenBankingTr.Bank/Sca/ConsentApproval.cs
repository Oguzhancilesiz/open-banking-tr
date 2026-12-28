using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using OpenBankingTr.Bank.Data;
using OpenBankingTr.Bank.Domain;
using OpenBankingTr.Bank.Security;
using OpenBankingTr.Protocol;

namespace OpenBankingTr.Bank.Sca;

/// <summary>Kimliği doğrulanan müşterinin rıza kararı ve YÖS'e dönüş adresi (bölüm 5.3 ve 5.4).</summary>
public sealed class ConsentApproval(BankDbContext db, AuditLog audit, TimeProvider clock)
{
    /// <summary>
    /// Doğrulama sonrası zorunlu kontroller. Karar ekranı gösterilebiliyorsa <see cref="ApprovalStep.Accounts"/>,
    /// rıza verilemiyorsa iptal kodunu taşıyan <see cref="ApprovalStep.RedirectTo"/> dolu döner.
    /// İkisi de boşsa rıza artık yoktur; YÖS'e bilgi verilmez, müşteriye açıklama gösterilir.
    /// </summary>
    public Task<ApprovalStep> CheckAsync(ScaSession session, CancellationToken cancellationToken) =>
        DecideAsync(session, (_, _, accounts) => new ApprovalStep(accounts, null), cancellationToken);

    public Task<ApprovalStep> ApproveAsync(
        ScaSession session, IReadOnlyCollection<Guid> selected, CancellationToken cancellationToken) =>
        DecideAsync(session, (consent, now, accounts) =>
        {
            // Formdan gelen kimliklere güvenilmez; yalnız müşteriye gösterilen hesaplar seçilebilir.
            var allowed = accounts.Select(x => x.Id).Intersect(selected).ToArray();
            if (allowed.Length == 0)
            {
                return new ApprovalStep(accounts, null);
            }

            var code = consent.Authorize(allowed, now);
            audit.Add(AuditTypes.ConsentAuthorized, consent, $"accounts={allowed.Length}");
            return ApprovalStep.Redirect(QueryHelpers.AddQueryString(consent.RedirectUri, new Dictionary<string, string?>
            {
                ["rizaDrm"] = consent.Status,
                ["yetKod"] = code,
                ["rizaNo"] = consent.Id.ToString(),
                ["rizaTip"] = RizaTip.HesapBilgisi,
            }));
        }, cancellationToken);

    public Task<ApprovalStep> RejectAsync(ScaSession session, CancellationToken cancellationToken) =>
        DecideAsync(
            session, (consent, now, _) => Cancel(consent, RizaIptalDetayKodu.KullaniciVazgecti, now), cancellationToken);

    private async Task<ApprovalStep> DecideAsync(
        ScaSession session, Func<Consent, DateTimeOffset, IReadOnlyList<Account>, ApprovalStep> decide, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var consent = session.ConsentId is { } id
            ? await db.LoadConsentForUpdateAsync(id, now, cancellationToken)
            : null;
        var step = consent is null || consent.IsClosed
            ? ApprovalStep.Unavailable
            : await CheckRulesAsync(consent, session.CustomerId, now, decide, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return step;
    }

    private async Task<ApprovalStep> CheckRulesAsync(
        Consent consent,
        Guid customerId,
        DateTimeOffset now,
        Func<Consent, DateTimeOffset, IReadOnlyList<Account>, ApprovalStep> decide,
        CancellationToken cancellationToken)
    {
        if (consent.Status != RizaDurumu.YetkiBekleniyor)
        {
            // Çalışan bir rızayı yalnız sahibi mükerrer kullanımla düşürebilir; bağlantıyı ele geçiren başkası düşüremez.
            return consent.CustomerId == customerId
                ? Cancel(consent, RizaIptalDetayKodu.MukerrerRizaNo, now)
                : ApprovalStep.Unavailable;
        }

        if (consent.CustomerId != customerId)
        {
            return Cancel(consent, RizaIptalDetayKodu.KimlikUyusmazligi, now);
        }

        if (consent.CompanyId is { } companyId
            && !await db.CompanyUsers.AnyAsync(
                x => x.CompanyId == companyId && x.CustomerId == customerId && x.CanShareAccounts, cancellationToken))
        {
            return Cancel(consent, RizaIptalDetayKodu.HesapYetkiSorunu, now);
        }

        var accounts = await db.Accounts.AsNoTracking()
            .Where(x => consent.CompanyId != null ? x.CompanyId == consent.CompanyId : x.CustomerId == customerId)
            .Where(x => x.Status == HesapDurumu.Aktif)
            .OrderBy(x => x.Id)
            .ToListAsync(cancellationToken);
        return accounts.Count == 0
            ? Cancel(consent, RizaIptalDetayKodu.UygunUrunYok, now)
            : decide(consent, now, accounts);
    }

    private ApprovalStep Cancel(Consent consent, string cancelCode, DateTimeOffset now)
    {
        consent.Cancel(cancelCode, now);
        audit.Add(AuditTypes.ConsentCancelled, consent, cancelCode);
        return ApprovalStep.Redirect(QueryHelpers.AddQueryString(consent.RedirectUri, new Dictionary<string, string?>
        {
            ["rizaDrm"] = consent.Status,
            ["rizaIptDtyKod"] = cancelCode,
            ["rizaNo"] = consent.Id.ToString(),
            ["rizaTip"] = RizaTip.HesapBilgisi,
        }));
    }
}

public sealed record ApprovalStep(IReadOnlyList<Account> Accounts, string? RedirectTo)
{
    public static readonly ApprovalStep Unavailable = new([], null);

    public bool IsUnavailable => RedirectTo is null && Accounts.Count == 0;

    public static ApprovalStep Redirect(string address) => new([], address);
}
