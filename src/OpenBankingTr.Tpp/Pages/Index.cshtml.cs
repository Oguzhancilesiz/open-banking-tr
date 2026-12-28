using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using OpenBankingTr.Protocol;

namespace OpenBankingTr.Tpp.Pages;

public sealed class IndexModel(
    BankConnection connection, BankClient bank, BankLinkStore store, IOptions<TppOptions> options) : PageModel
{
    [BindProperty]
    public string CustomerType { get; set; } = OhkTur.Bireysel;

    [BindProperty]
    public string? NationalId { get; set; }

    [BindProperty]
    public string? TaxNo { get; set; }

    [BindProperty]
    public int Months { get; set; } = 3;

    [TempData]
    public string? Message { get; set; }

    public string BankName => options.Value.AspspName;

    public BankLink? Link { get; private set; }

    public IReadOnlyList<(HesapBilgileri Account, Bakiye? Balance)> Accounts { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        Link = store.Current;
        if (Link is not { IsConnected: true })
        {
            return;
        }

        try
        {
            var token = await connection.GetAccessTokenAsync(Link, cancellationToken);
            var accounts = await bank.GetAccountsAsync(token, cancellationToken);
            var balances = (await bank.GetBalancesAsync(token, cancellationToken)).ToDictionary(x => x.HspRef, x => x.Bky);
            Accounts = [.. accounts.Select(x => (x, balances.GetValueOrDefault(x.HspTml.HspRef)))];
        }
        catch (BankException e)
        {
            Message = e.Message;
            if (e.Code == OhvpsError.ConsentRevoked.Code)
            {
                store.Remove();
                Link = null;
                Message = "Paylaşım izni bankandan iptal edilmiş ya da süresi dolmuş. İstersen yeniden bağlayabilirsin.";
            }
        }
    }

    public async Task<IActionResult> OnPostConnectAsync(CancellationToken cancellationToken)
    {
        var corporate = CustomerType == OhkTur.Kurumsal;
        var identity = new Kimlik
        {
            KmlkTur = KimlikTur.Tckn,
            KmlkVrs = NationalId?.Trim(),
            KrmKmlkTur = corporate ? KurumKimlikTur.Vkn : null,
            KrmKmlkVrs = corporate ? TaxNo?.Trim() : null,
            OhkTur = corporate ? OhkTur.Kurumsal : OhkTur.Bireysel,
        };

        try
        {
            return Redirect(await connection.StartAsync(identity, Math.Clamp(Months, 1, 6), cancellationToken));
        }
        catch (BankException e)
        {
            var message = e.Code == OhvpsError.ConsentAlreadyExists.Code
                ? $"{BankName} ile süren bir paylaşımın var. Yeniden bağlamak için önce bankanın \"Rızalarım\" ekranından iptal et."
                : e.Message;
            ModelState.AddModelError("", message);
            return Page();
        }
    }

    public async Task<IActionResult> OnPostDisconnectAsync(CancellationToken cancellationToken)
    {
        try
        {
            await connection.DisconnectAsync(cancellationToken);
        }
        catch (BankException e)
        {
            Message = $"Bağlantı kaldırılamadı: {e.Message}";
        }

        return RedirectToPage();
    }
}
