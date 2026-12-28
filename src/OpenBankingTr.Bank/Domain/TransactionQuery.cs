using OpenBankingTr.Protocol;

namespace OpenBankingTr.Bank.Domain;

public sealed record Paging(int Page, int Size, bool Descending)
{
    public const int MaxSize = 100;
}

/// <summary>GET /hesaplar/{hspRef}/islemler filtreleri (Tablo 18).</summary>
public sealed record TransactionQuery(
    DateTimeOffset From, DateTimeOffset To, decimal? MinAmount, decimal? MaxAmount, string? Direction, Paging Paging)
{
    /// <summary>
    /// Kullanıcı sorgusu: bireyselde en fazla 1 ay, kurumsalda 1 hafta. Sistem sorgusu: 24 saat.
    /// Aralık ayrıca rızada izin verilen işlem penceresinin içinde kalmalıdır.
    /// </summary>
    public void EnsureAllowed(Consent consent, bool initiatedByUser)
    {
        var from = OhvpsTime.ToTurkey(From);
        var latestEnd = (initiatedByUser, consent.IsCorporate) switch
        {
            (false, _) => from.AddHours(24),
            (true, false) => from.AddMonths(1),
            (true, true) => from.AddDays(7),
        };

        if (To <= From || To > latestEnd || From < consent.TransactionsFrom || To > consent.TransactionsTo)
        {
            throw new OhvpsException(OhvpsError.InvalidStartEndTime);
        }
    }
}
