using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using OpenBankingTr.Bank.Data;
using OpenBankingTr.Bank.Domain;
using OpenBankingTr.Bank.Sca;
using OpenBankingTr.Bank.Security;
using OpenBankingTr.Protocol;

namespace OpenBankingTr.Bank.Pages;

public sealed class ConsentsModel(
    ScaService sca, BankDbContext db, AuditLog audit, IOptions<BankOptions> options, TimeProvider clock) : PageModel
{
    public IReadOnlyList<Consent> Items { get; private set; } = [];

    public string TppName(string code) => options.Value.Tpps.FirstOrDefault(x => x.Code == code)?.Name ?? code;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (await FindSessionAsync(cancellationToken) is not { } session)
        {
            return RedirectToPage("/Login");
        }

        var now = clock.GetUtcNow();
        Items = await db.Consents.AsNoTracking()
            .Where(x => x.CustomerId == session.CustomerId && x.Status == RizaDurumu.YetkiKullanildi && x.AccessUntil > now)
            .OrderByDescending(x => x.CreatedAt)
            .ToListAsync(cancellationToken);
        return Page();
    }

    public async Task<IActionResult> OnPostCancelAsync(Guid id, CancellationToken cancellationToken)
    {
        if (await FindSessionAsync(cancellationToken) is not { } session)
        {
            return RedirectToPage("/Login");
        }

        var now = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var consent = await db.LoadConsentForUpdateAsync(id, now, cancellationToken);
        if (consent?.CustomerId != session.CustomerId)
        {
            return NotFound();
        }

        if (!consent.IsClosed)
        {
            consent.Cancel(RizaIptalDetayKodu.KullaniciHhsUzerinden, now);
            audit.Add(AuditTypes.ConsentCancelled, consent, consent.CancelCode);
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostLogoutAsync(CancellationToken cancellationToken)
    {
        await sca.EndAsync(ScaCookie.Read(Request), cancellationToken);
        ScaCookie.Delete(HttpContext);
        return RedirectToPage("/Login");
    }

    private async Task<ScaSession?> FindSessionAsync(CancellationToken cancellationToken)
    {
        // Rıza onayı için açılan oturum yalnız o rızada geçerlidir.
        var session = await sca.FindAsync(ScaCookie.Read(Request), verified: true, cancellationToken);
        return session?.ConsentId is null ? session : null;
    }
}
