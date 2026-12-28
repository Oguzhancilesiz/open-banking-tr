using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using OpenBankingTr.Bank.Data;
using OpenBankingTr.Bank.Sca;

namespace OpenBankingTr.Bank.Pages;

[EnableRateLimiting(RateLimits.Credentials)]
public sealed class LoginModel(
    ScaService sca, BankDbContext db, IOptions<BankOptions> options, TimeProvider clock) : PageModel
{
    [BindProperty(SupportsGet = true, Name = "rizaNo")]
    public string? ConsentNo { get; set; }

    [BindProperty]
    public string? CustomerNo { get; set; }

    [BindProperty]
    public string? Password { get; set; }

    public string? TppName { get; private set; }

    public bool IsConsentUnavailable { get; private set; }

    public Task OnGetAsync(CancellationToken cancellationToken) => LoadConsentAsync(cancellationToken);

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        var consentId = await LoadConsentAsync(cancellationToken);
        if (IsConsentUnavailable)
        {
            return Page();
        }

        var sessionId = await sca.StartAsync(CustomerNo?.Trim() ?? "", Password ?? "", consentId, cancellationToken);
        if (sessionId is null)
        {
            ModelState.AddModelError("", "Müşteri numarası veya parola hatalı. Art arda hatalı denemelerde giriş bir süre kapanır.");
            return Page();
        }

        ScaCookie.Write(HttpContext, sessionId);
        return RedirectToPage("/Otp");
    }

    private async Task<Guid?> LoadConsentAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(ConsentNo))
        {
            return null;
        }

        var consent = Guid.TryParse(ConsentNo, out var id)
            ? await db.ReadConsentAsync(id, clock.GetUtcNow(), cancellationToken)
            : null;
        IsConsentUnavailable = consent is null || consent.IsClosed;
        TppName = options.Value.Tpps.FirstOrDefault(x => x.Code == consent?.TppCode)?.Name;
        return consent?.Id;
    }
}
