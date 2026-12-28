using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace OpenBankingTr.Tpp.Pages;

/// <summary>Bankadan dönüş. Kodu harcar ve hemen temiz bir adrese yönlendirir; kod tarayıcı geçmişinde işe yaramaz.</summary>
public sealed class CallbackModel(BankConnection connection) : PageModel
{
    [TempData]
    public string? Message { get; set; }

    public async Task<IActionResult> OnGetAsync(
        string? drmKod, string? rizaNo, string? rizaDrm, string? yetKod, string? rizaIptDtyKod, CancellationToken cancellationToken)
    {
        try
        {
            Message = await connection.CompleteAsync(
                new BankCallback(drmKod, rizaNo, rizaDrm, yetKod, rizaIptDtyKod), cancellationToken);
        }
        catch (BankException e)
        {
            Message = $"Bağlantı tamamlanamadı: {e.Message}";
        }

        return RedirectToPage("/Index");
    }
}
