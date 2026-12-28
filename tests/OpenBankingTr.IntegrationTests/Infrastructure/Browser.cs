using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.WebUtilities;
using OpenBankingTr.Bank.Data;
using OpenBankingTr.Protocol;

namespace OpenBankingTr.IntegrationTests.Infrastructure;

/// <summary>Müşterinin tarayıcısı: çerez tutar, sayfadaki gerçek formları doldurup gönderir.</summary>
public sealed class Browser(HttpClient http) : IDisposable
{
    public IHtmlDocument Page { get; private set; } = null!;

    public string Text => Page.Body!.TextContent;

    /// <summary>Banka dışına (YÖS'e) giden son yönlendirme.</summary>
    public Uri? ExternalRedirect { get; private set; }

    public HttpResponseMessage LastResponse { get; private set; } = null!;

    public async Task GoAsync(string address) =>
        await FollowAsync(await http.GetAsync(address, TestContext.Current.CancellationToken));

    public async Task SubmitAsync(string button, params (string Name, string Value)[] values)
    {
        var submitter = Page.QuerySelectorAll<IHtmlButtonElement>("button").Single(x => x.TextContent.Trim() == button);
        var form = submitter.Form!;
        var fields = form.QuerySelectorAll<IHtmlInputElement>("input")
            .Where(x => x.Name is not null && x.Type is not ("checkbox" or "radio") && values.All(v => v.Name != x.Name))
            .Select(x => KeyValuePair.Create(x.Name!, x.Value))
            .Concat(values.Select(x => KeyValuePair.Create(x.Name, x.Value)));
        var action = submitter.GetAttribute("formaction") ?? form.GetAttribute("action") ?? "";
        var address = action.Length == 0 ? Address : new Uri(Address, action);
        using var content = new FormUrlEncodedContent(fields);
        await FollowAsync(await http.PostAsync(address, content, TestContext.Current.CancellationToken));
    }

    public async Task LoginAsync(string customerNo, string password = DemoData.Password)
    {
        await SubmitAsync("Devam et", ("CustomerNo", customerNo), ("Password", password));
        if (Page.QuerySelector("#demo-otp") is { } otp)
        {
            await SubmitAsync("Doğrula", ("Otp", otp.TextContent));
        }
    }

    public async Task<Dictionary<string, string?>> ApproveAsync(HesapBilgisiRizasi consent, string customerNo)
    {
        await GoAsync(consent.Gkd.HhsYonAdr!);
        await LoginAsync(customerNo);
        await SubmitAsync("Onayla ve paylaş", AccountCheckboxes());
        return RedirectQuery();
    }

    public (string Name, string Value)[] AccountCheckboxes() =>
        [.. Page.QuerySelectorAll<IHtmlInputElement>("input[type=checkbox]").Select(x => (x.Name!, x.Value))];

    public Dictionary<string, string?> RedirectQuery()
    {
        Assert.NotNull(ExternalRedirect);
        return QueryHelpers.ParseQuery(ExternalRedirect.Query).ToDictionary(x => x.Key, x => (string?)x.Value.ToString());
    }

    public void Dispose() => http.Dispose();

    private async Task FollowAsync(HttpResponseMessage response)
    {
        ExternalRedirect = null;
        while (response.Headers.Location is { } location)
        {
            var target = new Uri(response.RequestMessage!.RequestUri!, location);
            if (target.Authority != http.BaseAddress!.Authority)
            {
                ExternalRedirect = target;
                LastResponse = response;
                return;
            }

            response = await http.GetAsync(target, TestContext.Current.CancellationToken);
        }

        LastResponse = response;
        var html = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Page = await new HtmlParser(new HtmlParserOptions(), AngleSharp.BrowsingContext.New())
            .ParseDocumentAsync(html, TestContext.Current.CancellationToken);
        Address = response.RequestMessage!.RequestUri!;
    }

    public Uri Address { get; private set; } = null!;
}
