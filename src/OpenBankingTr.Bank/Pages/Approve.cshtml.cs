using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using OpenBankingTr.Bank.Data;
using OpenBankingTr.Bank.Domain;
using OpenBankingTr.Bank.Sca;

namespace OpenBankingTr.Bank.Pages;

public sealed class ApproveModel(
    ScaService sca, ConsentApproval approval, BankDbContext db, IOptions<BankOptions> options, TimeProvider clock) : PageModel
{
    [BindProperty]
    public Guid[] AccountIds { get; set; } = [];

    public Consent? Consent { get; private set; }

    public string? TppName { get; private set; }

    public IReadOnlyList<Account> Accounts { get; private set; } = [];

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) =>
        RunAsync(session => approval.CheckAsync(session, cancellationToken), cancellationToken);

    public Task<IActionResult> OnPostApproveAsync(CancellationToken cancellationToken)
    {
        if (AccountIds.Length == 0)
        {
            ModelState.AddModelError("", "En az bir hesap seçmelisin.");
        }

        return RunAsync(session => approval.ApproveAsync(session, AccountIds, cancellationToken), cancellationToken);
    }

    public Task<IActionResult> OnPostRejectAsync(CancellationToken cancellationToken) =>
        RunAsync(session => approval.RejectAsync(session, cancellationToken), cancellationToken);

    private async Task<IActionResult> RunAsync(Func<ScaSession, Task<ApprovalStep>> decide, CancellationToken cancellationToken)
    {
        var sessionId = ScaCookie.Read(Request);
        var session = await sca.FindAsync(sessionId, verified: true, cancellationToken);
        if (session?.ConsentId is not { } consentId)
        {
            return RedirectToPage("/Login");
        }

        var step = await decide(session);
        if (step.RedirectTo is not null || step.IsUnavailable)
        {
            // Karar verildi: banka oturumu aynı anda kapanır, geri tuşuyla yeniden kullanılamaz.
            await sca.EndAsync(sessionId, cancellationToken);
            ScaCookie.Delete(HttpContext);
        }

        if (step.RedirectTo is not null)
        {
            return Redirect(step.RedirectTo);
        }

        if (!step.IsUnavailable)
        {
            Consent = await db.ReadConsentAsync(consentId, clock.GetUtcNow(), cancellationToken);
            TppName = options.Value.Tpps.FirstOrDefault(x => x.Code == Consent?.TppCode)?.Name;
            Accounts = step.Accounts;
        }

        return Page();
    }
}
