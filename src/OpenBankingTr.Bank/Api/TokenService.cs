using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using OpenBankingTr.Bank.Data;
using OpenBankingTr.Bank.Domain;
using OpenBankingTr.Bank.Security;
using OpenBankingTr.Protocol;

namespace OpenBankingTr.Bank.Api;

/// <summary>POST /erisim-belirteci: yetkilendirme kodunu veya yenileme belirtecini erişim belirtecine çevirir.</summary>
public sealed class TokenService(
    BankDbContext db, OhvpsContext ohvps, IOptions<BankOptions> options, AuditLog audit, TimeProvider clock)
{
    public async Task<ErisimBelirteci> ExchangeAsync(ErisimBelirteciIstegi request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(request.RizaNo))
        {
            throw new OhvpsException(OhvpsError.InvalidFormat, [FieldError.Missing("rizaNo")]);
        }

        if (request.RizaTip != RizaTip.HesapBilgisi)
        {
            throw OhvpsException.InvalidField("rizaTip", "H olmalı", "must be H");
        }

        return request.YetTip switch
        {
            YetTip.YetkiKodu when !string.IsNullOrEmpty(request.YetKod) =>
                await RedeemCodeAsync(request.RizaNo, request.YetKod, cancellationToken),
            YetTip.YetkiKodu => throw new OhvpsException(OhvpsError.InvalidFormat, [FieldError.Missing("yetKod")]),
            YetTip.YenilemeBelirteci when !string.IsNullOrEmpty(request.YenilemeBelirteci) =>
                await RefreshAsync(request.RizaNo, request.YenilemeBelirteci, cancellationToken),
            YetTip.YenilemeBelirteci => throw new OhvpsException(OhvpsError.InvalidFormat, [FieldError.Missing("yenilemeBelirteci")]),
            _ => throw OhvpsException.InvalidField("yetTip", "yet_kod veya yenileme_belirteci olmalı", "must be yet_kod or yenileme_belirteci"),
        };
    }

    private async Task<ErisimBelirteci> RedeemCodeAsync(string consentNo, string code, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var consent = await LoadOwnConsentAsync(consentNo, now, cancellationToken);

        // Güncelleme akışı: yeni rıza devreye girerken eskisi aynı veritabanı işleminde I/15 olur.
        // "Tek aktif rıza" indeksi yüzünden önce eskisi yazılır; kod geçersizse ikisi de geri alınır.
        if (consent.PreviousConsentId is { } previousId)
        {
            var previous = await db.Consents.SingleAsync(x => x.Id == previousId, cancellationToken);
            previous.ApplyTimeouts(now);
            if (!previous.IsClosed)
            {
                previous.Cancel(RizaIptalDetayKodu.RizaGuncelleme, now);
                audit.Add(AuditTypes.ConsentCancelled, previous, previous.CancelCode);
                await db.SaveChangesAsync(cancellationToken);
            }
        }

        consent.RedeemAuthorizationCode(code, now);

        var refreshToken = OpaqueToken.Create();
        AddToken(refreshToken, TokenKind.Refresh, consent, now, consent.AccessUntil);
        audit.Add(AuditTypes.ConsentUsed, consent);
        return IssueAccessToken(consent, refreshToken, now);
    }

    private async Task<ErisimBelirteci> RefreshAsync(string consentNo, string refreshToken, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var token = await db.FindTokenAsync(refreshToken, TokenKind.Refresh, now, cancellationToken, includeExpired: true)
            ?? throw new OhvpsException(OhvpsError.InvalidToken);
        var consent = await LoadOwnConsentAsync(consentNo, now, cancellationToken);
        if (token.ConsentId != consent.Id)
        {
            throw new OhvpsException(OhvpsError.InvalidToken);
        }

        consent.EnsureStatus(RizaDurumu.YetkiKullanildi);
        audit.Add(AuditTypes.TokenRefreshed, consent);
        return IssueAccessToken(consent, refreshToken, now);
    }

    private async Task<Consent> LoadOwnConsentAsync(string consentNo, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var consent = Guid.TryParse(consentNo, out var id)
            ? await db.LoadConsentForUpdateAsync(id, now, cancellationToken)
            : null;
        return consent?.TppCode == ohvps.Tpp.Code ? consent : throw new OhvpsException(OhvpsError.NotFound);
    }

    private ErisimBelirteci IssueAccessToken(Consent consent, string refreshToken, DateTimeOffset now)
    {
        var expiresAt = now.AddDays(options.Value.AccessTokenDays);
        if (expiresAt > consent.AccessUntil)
        {
            expiresAt = consent.AccessUntil;
        }

        var accessToken = OpaqueToken.Create();
        AddToken(accessToken, TokenKind.Access, consent, now, expiresAt);
        return new ErisimBelirteci
        {
            Belirtec = accessToken,
            GecerlilikSuresi = (long)(expiresAt - now).TotalSeconds,
            YenilemeBelirteci = refreshToken,
            YenilemeBelirteciGecerlilikSuresi = (long)(consent.AccessUntil - now).TotalSeconds,
        };
    }

    private void AddToken(string token, TokenKind kind, Consent consent, DateTimeOffset now, DateTimeOffset expiresAt) =>
        db.Tokens.Add(new IssuedToken
        {
            Hash = OpaqueToken.Hash(token),
            Kind = kind,
            ConsentId = consent.Id,
            IssuedAt = now,
            ExpiresAt = expiresAt,
        });
}
