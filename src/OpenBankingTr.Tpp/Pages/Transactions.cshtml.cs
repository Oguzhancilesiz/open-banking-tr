using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OpenBankingTr.Protocol;

namespace OpenBankingTr.Tpp.Pages;

public sealed class TransactionsModel(
    BankConnection connection, BankClient bank, BankLinkStore store, TimeProvider clock) : PageModel
{
    private const int PageSize = 15;

    [BindProperty(SupportsGet = true, Name = "syfNo")]
    public int PageNo { get; set; } = 1;

    public int Days { get; private set; }

    public IReadOnlyList<Islem> Items { get; private set; } = [];

    public bool HasNext { get; private set; }

    public string? Message { get; private set; }

    public async Task<IActionResult> OnGetAsync(string hspRef, CancellationToken cancellationToken)
    {
        if (store.Current is not { IsConnected: true } link)
        {
            return RedirectToPage("/Index");
        }

        // Standart, müşteri ekrandayken bireyselde 1 ay, kurumsalda 1 haftalık sorguya izin verir.
        Days = link.IsCorporate ? 7 : 28;
        PageNo = Math.Clamp(PageNo, 1, 10_000);
        var end = OhvpsTime.StartOfDay(clock.GetUtcNow()).AddDays(1);
        try
        {
            var token = await connection.GetAccessTokenAsync(link, cancellationToken);
            var (transactions, total) = await bank.GetTransactionsAsync(
                hspRef, end.AddDays(-Days), end, PageNo, PageSize, token, cancellationToken);
            Items = transactions.Isller;
            HasNext = PageNo * PageSize < total;
        }
        catch (BankException e)
        {
            Message = e.Message;
        }

        return Page();
    }
}
