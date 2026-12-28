using System.Globalization;
using Microsoft.AspNetCore.WebUtilities;
using OpenBankingTr.Bank.Domain;

namespace OpenBankingTr.Bank.Api;

/// <summary>Link başlığı (Tablo 3): ilk sayfada prev, son sayfada next bulunmaz.</summary>
public static class PageLinks
{
    public static string Create(HttpRequest request, Paging paging, string sortField, int total)
    {
        var last = Math.Max(1, (int)Math.Ceiling(total / (double)paging.Size));
        var links = new List<string>(4);
        if (paging.Page < last)
        {
            links.Add(To(paging.Page + 1, "next"));
        }

        if (paging.Page > 1)
        {
            links.Add(To(Math.Min(paging.Page - 1, last), "prev"));
        }

        links.Add(To(last, "last"));
        links.Add(To(1, "first"));
        return string.Join(", ", links);

        string To(int page, string relation)
        {
            var query = request.Query.ToDictionary(x => x.Key, x => (string?)x.Value.ToString());
            query["srlmKrtr"] = sortField;
            query["srlmYon"] = paging.Descending ? "A" : "Y";
            query["syfNo"] = page.ToString(CultureInfo.InvariantCulture);
            query["syfKytSayi"] = paging.Size.ToString(CultureInfo.InvariantCulture);
            return $"<{QueryHelpers.AddQueryString(request.Path.ToUriComponent(), query)}>; rel=\"{relation}\"";
        }
    }
}
