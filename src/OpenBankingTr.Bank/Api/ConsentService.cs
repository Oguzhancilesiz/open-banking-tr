using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using OpenBankingTr.Bank.Data;
using OpenBankingTr.Bank.Domain;
using OpenBankingTr.Bank.Security;
using OpenBankingTr.Protocol;

namespace OpenBankingTr.Bank.Api;

/// <summary>Rızanın YÖS tarafındaki yaşam döngüsü (bölüm 9.1 - 9.3).</summary>
public sealed class ConsentService(
    BankDbContext db, OhvpsContext ohvps, IOptions<BankOptions> options, AuditLog audit, TimeProvider clock)
{
    /// <summary>Süresinde bitmiş rıza, sona erdikten sonra 30 gün boyunca güncellenebilir.</summary>
    private static readonly TimeSpan UpdateWindowAfterExpiry = TimeSpan.FromDays(30);

    public async Task<HesapBilgisiRizasi> CreateAsync(HesapBilgisiRizasiIstegi body, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var request = ConsentRequestValidator.Validate(body, options.Value.AspspCode, ohvps.Tpp.Code, now);
        if (!ohvps.Tpp.IsRegisteredRedirect(request.RedirectUri))
        {
            throw new OhvpsException(OhvpsError.RedirectMismatch);
        }

        var owner = await FindOwnerAsync(request, cancellationToken);
        var ownerKey = Consent.BuildOwnerKey(request.TppCode, owner.CustomerId, owner.CompanyId);
        await db.LockAsync(ownerKey, cancellationToken);

        var open = await db.Consents
            .Where(x => x.OwnerKey == ownerKey
                && (x.Status == RizaDurumu.YetkiBekleniyor
                    || x.Status == RizaDurumu.Yetkilendirildi
                    || x.Status == RizaDurumu.YetkiKullanildi))
            .ToListAsync(cancellationToken);
        foreach (var consent in open.Where(x => x.ApplyTimeouts(now)))
        {
            audit.Add(AuditTypes.ConsentExpired, consent, consent.CancelCode);
        }

        await EnsurePreviousCanBeUpdatedAsync(request, ownerKey, now, cancellationToken);
        if (open.Any(x => x.Status == RizaDurumu.Yetkilendirildi
            || (x.Status == RizaDurumu.YetkiKullanildi && x.Id != request.PreviousConsentId)))
        {
            throw new OhvpsException(OhvpsError.ConsentAlreadyExists);
        }

        foreach (var pending in open.Where(x => x.Status == RizaDurumu.YetkiBekleniyor))
        {
            pending.Cancel(RizaIptalDetayKodu.YeniRizaTalebi, now);
            audit.Add(AuditTypes.ConsentCancelled, pending, pending.CancelCode);
        }

        // Tekil indeksler satır sırasına duyarlı: önce eski rıza kapanır, sonra yenisi eklenir.
        await db.SaveChangesAsync(cancellationToken);

        var created = Consent.Create(request, owner, now);
        db.Consents.Add(created);
        audit.Add(AuditTypes.ConsentCreated, created, string.Join(',', created.Permissions));
        return ToResponse(created);
    }

    public async Task<HesapBilgisiRizasi> GetAsync(string consentNo, CancellationToken cancellationToken)
    {
        var consent = await db.ReadConsentAsync(ParseId(consentNo), clock.GetUtcNow(), cancellationToken);
        return consent?.TppCode == ohvps.Tpp.Code
            ? ToResponse(consent)
            : throw new OhvpsException(OhvpsError.NotFound);
    }

    public async Task CancelAsync(string consentNo, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var consent = await db.LoadConsentForUpdateAsync(ParseId(consentNo), now, cancellationToken);
        if (consent?.TppCode != ohvps.Tpp.Code)
        {
            throw new OhvpsException(OhvpsError.NotFound);
        }

        if (consent.IsClosed)
        {
            throw new OhvpsException(OhvpsError.ConsentRevoked);
        }

        // Yetki kullanıldıysa iptal için o rızaya ait geçerli bir erişim belirteci gerekir.
        if (consent.Status == RizaDurumu.YetkiKullanildi)
        {
            var token = await db.FindTokenAsync(ohvps.AccessToken, TokenKind.Access, now, cancellationToken)
                ?? throw new OhvpsException(OhvpsError.InvalidToken);
            if (token.ConsentId != consent.Id)
            {
                throw new OhvpsException(OhvpsError.NotFound);
            }
        }

        consent.Cancel(RizaIptalDetayKodu.KullaniciYosUzerinden, now);
        audit.Add(AuditTypes.ConsentCancelled, consent, consent.CancelCode);
    }

    private static Guid ParseId(string consentNo) =>
        Guid.TryParse(consentNo, out var id) ? id : throw new OhvpsException(OhvpsError.NotFound);

    private async Task EnsurePreviousCanBeUpdatedAsync(
        ConsentRequest request, string ownerKey, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (request.PreviousConsentId is not { } previousId)
        {
            return;
        }

        var previous = await db.Consents.SingleOrDefaultAsync(x => x.Id == previousId, cancellationToken);
        if (previous?.TppCode != request.TppCode)
        {
            throw new OhvpsException(OhvpsError.NotFound);
        }

        if (previous.OwnerKey != ownerKey)
        {
            throw new OhvpsException(OhvpsError.CustomerNotFound);
        }

        var updatable = previous.Status == RizaDurumu.YetkiKullanildi
            || (previous.Status == RizaDurumu.YetkiSonlandirildi && now - previous.UpdatedAt <= UpdateWindowAfterExpiry);
        if (!updatable)
        {
            throw new OhvpsException(OhvpsError.ConsentStatusNotForUpdate);
        }
    }

    private async Task<ConsentOwner> FindOwnerAsync(ConsentRequest request, CancellationToken cancellationToken)
    {
        var customerId = await FindCustomerIdAsync(request.IdentityType, request.IdentityValue, cancellationToken)
            ?? throw new OhvpsException(OhvpsError.CustomerNotFound);
        if (request.CompanyIdentityType is not { } type)
        {
            return new ConsentOwner(customerId, null);
        }

        var value = request.CompanyIdentityValue;
        var companyId = type switch
        {
            KurumKimlikTur.Vkn => await db.Companies.Where(x => x.TaxNo == value).Select(x => (Guid?)x.Id).SingleOrDefaultAsync(cancellationToken),
            KurumKimlikTur.MusteriNo => await db.Companies.Where(x => x.CustomerNo == value).Select(x => (Guid?)x.Id).SingleOrDefaultAsync(cancellationToken),
            _ => null,
        };
        if (companyId is not null)
        {
            return new ConsentOwner(customerId, companyId);
        }

        var belongsToIndividual = await FindCustomerIdAsync(type, value!, cancellationToken) is not null;
        throw new OhvpsException(belongsToIndividual ? OhvpsError.BusinessCustomerMismatch : OhvpsError.CustomerNotFound);
    }

    private Task<Guid?> FindCustomerIdAsync(string type, string value, CancellationToken cancellationToken) => type switch
    {
        KimlikTur.Tckn => db.Customers.Where(x => x.NationalId == value).Select(x => (Guid?)x.Id).SingleOrDefaultAsync(cancellationToken),
        KimlikTur.MusteriNo => db.Customers.Where(x => x.CustomerNo == value).Select(x => (Guid?)x.Id).SingleOrDefaultAsync(cancellationToken),
        _ => Task.FromResult<Guid?>(null), // Demo bankada pasaport veya YKN ile kayıtlı müşteri yok.
    };

    private HesapBilgisiRizasi ToResponse(Consent consent) => new()
    {
        OncekiRizaNo = consent.PreviousConsentId?.ToString(),
        RzBlg = new RizaBilgileri
        {
            RizaNo = consent.Id.ToString(),
            OlusZmn = consent.CreatedAt,
            GnclZmn = consent.UpdatedAt,
            RizaDrm = consent.Status,
            RizaIptDtyKod = consent.CancelCode,
        },
        Kmlk = new Kimlik
        {
            KmlkTur = consent.IdentityType,
            KmlkVrs = consent.IdentityValue,
            KrmKmlkTur = consent.CompanyIdentityType,
            KrmKmlkVrs = consent.CompanyIdentityValue,
            OhkTur = consent.IsCorporate ? OhkTur.Kurumsal : OhkTur.Bireysel,
        },
        KatilimciBlg = new KatilimciBilgisi(options.Value.AspspCode, consent.TppCode),
        Gkd = new Gkd
        {
            YetYntm = GkdTur.Yonlendirmeli,
            YonAdr = consent.RedirectUri,
            HhsYonAdr = $"{options.Value.PublicBaseUrl.TrimEnd('/')}/gkd/giris?rizaNo={consent.Id}",
            YetTmmZmn = consent.AuthorizeBy,
        },
        HspBlg = new HesapBilgisi(new IzinBilgisi
        {
            IznTur = consent.Permissions,
            ErisimIzniSonTrh = consent.AccessUntil,
            HesapIslemBslZmn = consent.TransactionsFrom,
            HesapIslemBtsZmn = consent.TransactionsTo,
        }),
    };
}
