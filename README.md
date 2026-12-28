# Açık Bankacılık Demo: Hesap Bilgisi Hizmeti (.NET 10)

[![CI](https://github.com/Oguzhancilesiz/open-banking-tr/actions/workflows/ci.yml/badge.svg)](https://github.com/Oguzhancilesiz/open-banking-tr/actions/workflows/ci.yml)
[English](README.en.md)

Türkiye'nin açık bankacılık standardına (**ÖHVPS API İlke ve Kuralları 2.0.1**, BKM/TCMB) göre yazılmış, uçtan uca çalışan bir **hesap bilgisi** akışı:

- **Örnek Bank** (HHS): rıza, güçlü kimlik doğrulama, erişim belirteci, hesap, bakiye ve işlem API'leri olan sahte banka.
- **Hesap Cüzdanı** (YÖS): bankaya bağlanan ve müşterinin izin verdiği hesapları gösteren örnek uygulama.

> Bu bir portfolyo ve öğrenme projesidir. BKM, TCMB veya herhangi bir bankayla bağlantısı yoktur, sertifikalı değildir. Bütün müşteri, hesap ve hareketler uydurmadır.

![Akış: bağlan, bankada giriş, şifre, onay, hesaplar, hareketler](docs/akis.png)

## Çalıştır

Docker yeterli:

```bash
docker compose up --build
```

1. <http://localhost:5002> adresini aç, T.C. kimlik no olarak `10000000146` yaz.
2. Banka ekranında müşteri no `10000001`, parola `Demo1234!` ile giriş yap. Tek kullanımlık şifre demo olduğu için ekranda görünür.
3. Paylaşacağın hesapları seç ve onayla.

| Adres | Ne var? |
| --- | --- |
| <http://localhost:5002> | Hesap Cüzdanı |
| <http://localhost:5001/gkd/giris> | Bankanın "Rızalarım" ekranı: verilen izinleri gör, iptal et |
| <http://localhost:5001/scalar> | API dokümanı (OpenAPI) |

<details>
<summary>Diğer demo kullanıcıları (parola hepsinde <code>Demo1234!</code>)</summary>

| Müşteri no | T.C. kimlik no | Senaryo |
| --- | --- | --- |
| 10000001 | 10000000146 | TRY, USD ve kredili hesap. Şirket (VKN `1234567890`) için yetkisi yok: iptal kodu 11 |
| 10000002 | 10000000214 | Yalnız kapalı hesabı var: iptal kodu 09 |
| 10000003 | 10000000382 | Şirketin yetkilisi: kurumsal akış, VKN `1234567890` |

</details>

## Akış

```mermaid
sequenceDiagram
    actor M as Müşteri
    participant Y as Hesap Cüzdanı (YÖS)
    participant B as Örnek Bank (HHS)
    Y->>B: client_credentials (GEÇİT belirteci)
    M->>Y: Bankamı bağla
    Y->>B: POST /hesap-bilgisi-rizasi (imzalı)
    B-->>Y: 201, rıza B, hhsYonAdr
    Y-->>M: Bankaya yönlendir
    M->>B: Parola + tek kullanımlık şifre, hesap seçimi
    B-->>M: YÖS'e yönlendir (drmKod, yetKod), rıza Y
    M->>Y: Dönüş, drmKod kontrolü
    Y->>B: POST /erisim-belirteci (yetKod)
    B-->>Y: Erişim ve yenileme belirteci, rıza K
    Y->>B: GET /hesaplar, /bakiye, /islemler
```

Rıza durumları: `B` yetki bekleniyor → `Y` yetkilendirildi → `K` yetki kullanıldı → `S` sonlandı. Her aşamadan detay koduyla `I` (iptal) durumuna geçilebilir.

## Öne çıkan kararlar

**Doğruluk ve eş zamanlılık**
- Yetkilendirme kodu paralel isteklerde bile bir kez harcanır; müşteri başına tek aktif rıza kuralını hem PostgreSQL danışma kilidi hem kısmi tekil indeks korur.
- Aynı `X-Request-ID` ve gövde 5 dakika içinde tekrar gelirse ilk yanıt döner, işlem yeniden çalışmaz.
- İş değişikliği, denetim kaydı ve sorgu sayacı aynı veritabanı işleminde yazılır. Hatalı sorgu müşterinin günlük hakkından düşmez.
- Süre aşımları okuma anında hesaplanır, arka plan işi gecikse de eski durum görünmez.

**Güvenlik**
- İstek ve yanıtlar RS256 ile imzalanır (`X-JWS-Signature`); imza gelen byte'lar üzerinden doğrulanır, `none` ve HS256 reddedilir.
- Yetki kodu, erişim ve yenileme belirteçleri veritabanında yalnız SHA-256 özeti olarak durur. Belirteç başka bir YÖS'ün elinde işe yaramaz.
- Müşteri girişi iki adımlıdır; hesap kilidi, IP başına deneme sınırı ve oturum anahtarı yenileme vardır.
- `drmKod` (OAuth2 `state`) tarayıcı oturumuna bağlıdır, dönüş adresi kayıtlı adresle birebir karşılaştırılır.
- Denetim izi veritabanı tetikleyicisiyle değiştirilemez. Günlüklere kişisel veri yazılmaz.
- Repoda anahtar yoktur: `scripts/init-secrets.sh` ilk açılışta üretir ve her tarafa yalnız kendi özel anahtarını verir.

## Yapı

```
src/OpenBankingTr.Protocol   Standardın ortak dili: sözleşmeler, kodlar, imza, hata nesnesi
src/OpenBankingTr.Bank       Domain (rıza kuralları), Api, Gateway, Sca (giriş ve onay), Data
src/OpenBankingTr.Tpp        Örnek YÖS uygulaması
tests/                       Birim testleri ve gerçek PostgreSQL ile entegrasyon testleri
```

## Geliştirme ve test

.NET 10 SDK ve Docker gerekir.

```bash
dotnet test                       # PostgreSQL'i Docker'da kendisi açar
```

Hazır bir sunucu kullanmak için: `OHVPS_TEST_PG="Host=localhost;Username=postgres;Password=..."`

Uygulamaları Docker dışında çalıştırmak için:

```bash
docker compose up -d db && scripts/init-secrets.sh
dotnet run --project src/OpenBankingTr.Bank   # http://localhost:5001
dotnet run --project src/OpenBankingTr.Tpp    # http://localhost:5002
```

Testler, iki uygulamayı birlikte çalıştıran uçtan uca senaryoları, paralel istekleri, süre aşımlarını, imza ve yönlendirme saldırılarını kapsar.

## Kapsam ve sınırlar

- **Yok:** ödeme başlatma, kart bilgileri (07-09), ayrık (decoupled) doğrulama, olay bildirimi (ve ona bağlı izin 06), mTLS.
- BKM GEÇİT ve katılımcı kaydı (YÖS API) banka içinde taklit edilir. SMS yerine şifre ekranda gösterilir.
- Standardın HTTP durum kodunu açıkça vermediği hatalarda en yakın kod seçildi; seçimler [`OhvpsErrors.cs`](src/OpenBankingTr.Protocol/OhvpsErrors.cs) içinde tek yerdedir.
- Örnek uygulama belirteçleri bellekte tutar; yeniden başlarsa eski izni bankanın "Rızalarım" ekranından iptal edip yeniden bağlamak gerekir.
- Gerçek kullanım için ayrıca HTTPS, donanımsal anahtar saklama (HSM), gerçek SMS ve sertifikasyon gerekir.

Kaynak: [ÖHVPS API İlke ve Kuralları](https://ohvps.github.io/). Lisans: [MIT](LICENSE).
