using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using OpenBankingTr.Bank.Sca;

namespace OpenBankingTr.Bank.Pages;

[EnableRateLimiting(RateLimits.Credentials)]
public sealed class OtpModel(ScaService sca, DemoOtpInbox inbox) : PageModel
{
    [BindProperty]
    public string? Otp { get; set; }

    public string? DemoOtp { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        var sessionId = ScaCookie.Read(Request);
        if (await sca.FindAsync(sessionId, verified: false, cancellationToken) is null)
        {
            return RedirectToPage("/Login");
        }

        DemoOtp = inbox.Read(sessionId!);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        var sessionId = ScaCookie.Read(Request) ?? "";
        var pending = await sca.FindAsync(sessionId, verified: false, cancellationToken);
        var result = await sca.VerifyOtpAsync(sessionId, Otp?.Trim() ?? "", cancellationToken);
        if (result.SessionId is { } verifiedId)
        {
            ScaCookie.Write(HttpContext, verifiedId);
            return RedirectToPage(pending?.ConsentId is null ? "/Consents" : "/Approve");
        }

        if (result.IsEnded)
        {
            ScaCookie.Delete(HttpContext);
            return RedirectToPage("/Login", new { rizaNo = pending?.ConsentId });
        }

        DemoOtp = inbox.Read(sessionId);
        ModelState.AddModelError("", "Şifre hatalı. Yeniden dene.");
        return Page();
    }
}
