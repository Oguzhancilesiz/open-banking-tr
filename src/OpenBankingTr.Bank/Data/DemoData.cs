using System.Globalization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using OpenBankingTr.Bank.Domain;
using OpenBankingTr.Protocol;

namespace OpenBankingTr.Bank.Data;

/// <summary>
/// Tamamen uydurma demo verisi. Banka kodu (09001), IBAN'lar ve kimlik numaraları gerçek kişi veya kurumlara ait değildir;
/// yalnız biçim ve kontrol basamağı kurallarına uyar. Aynı gün için her çalıştırmada aynı veri üretilir.
/// </summary>
public static class DemoData
{
    public const string Password = "Demo1234!";

    private const int Days = 90;

    public static async Task SeedAsync(
        BankDbContext db, IPasswordHasher<Customer> hasher, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.LockAsync("demo-seed", cancellationToken);
        if (await db.Customers.AnyAsync(cancellationToken))
        {
            return;
        }

        var ayse = AddCustomer(1, "10000001", "10000000146", "Ayşe Örnek");
        var mehmet = AddCustomer(2, "10000002", "10000000214", "Mehmet Deneme");
        var can = AddCustomer(3, "10000003", "10000000382", "Can Yetkili");
        var company = new Company { Id = Id(100), CustomerNo = "20000001", TaxNo = "1234567890", Title = "Örnek Yazılım A.Ş." };
        db.Companies.Add(company);
        db.CompanyUsers.AddRange(
            new CompanyUser { CompanyId = company.Id, CustomerId = can.Id, CanShareAccounts = true },
            new CompanyUser { CompanyId = company.Id, CustomerId = ayse.Id, CanShareAccounts = false });

        AddAccount(1, ayse.Id, null, ayse.FullName, "Maaş hesabım", "TRY", "VADESIZ", 48_250.75m, blocked: 1_500m);
        AddAccount(2, ayse.Id, null, ayse.FullName, "Dolar birikimi", "USD", "VADESIZ", 1_840.20m);
        AddAccount(3, ayse.Id, null, ayse.FullName, null, "TRY", "KREDILI_MEVDUAT_HESABI", -2_310.40m, overdraft: 20_000m);
        AddAccount(4, mehmet.Id, null, mehmet.FullName, null, "TRY", "VADESIZ", 0m, status: HesapDurumu.Kapali);
        AddAccount(5, null, company.Id, company.Title, "Ana ticari hesap", "TRY", "VADESIZ", 1_275_900m);
        AddAccount(6, null, company.Id, company.Title, "İhracat hesabı", "EUR", "VADESIZ", 36_420.55m);

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        Customer AddCustomer(int no, string customerNo, string nationalId, string name)
        {
            var customer = new Customer { Id = Id(no), CustomerNo = customerNo, NationalId = nationalId, FullName = name };
            customer.PasswordHash = hasher.HashPassword(customer, Password);
            db.Customers.Add(customer);
            return customer;
        }

        void AddAccount(
            int no, Guid? customerId, Guid? companyId, string holder, string? nickname, string currency, string type,
            decimal balance, decimal blocked = 0, decimal? overdraft = null, string status = HesapDurumu.Aktif)
        {
            var account = new Account
            {
                Id = Id(1000 + no),
                CustomerId = customerId,
                CompanyId = companyId,
                Iban = CreateIban(no),
                HolderName = holder,
                Branch = "Merkez Şubesi",
                Nickname = nickname,
                Currency = currency,
                Type = type,
                ProductName = type == "VADESIZ" ? $"Vadesiz {currency} Hesabı" : "Kredili Mevduat Hesabı",
                Status = status,
                OpenedAt = OhvpsTime.StartOfDay(now).AddYears(-3).AddDays(no),
                Balance = balance,
                BlockedAmount = blocked,
                OverdraftLimit = overdraft,
            };
            db.Accounts.Add(account);
            if (status == HesapDurumu.Aktif)
            {
                db.Transactions.AddRange(CreateTransactions(account, no, now));
            }
        }
    }

    /// <summary>Güncel bakiyeden geriye doğru yürür, böylece her hareketin "sonraki bakiyesi" tutarlıdır.</summary>
    private static List<AccountTransaction> CreateTransactions(Account account, int accountNo, DateTimeOffset now)
    {
        // Güvenlik amaçlı değil: tekrar üretilebilir örnek veri için sabit tohum.
#pragma warning disable CA5394
        var random = new Random(accountNo);
        var transactions = new List<AccountTransaction>();
        var balance = account.Balance;
        var scale = account.CompanyId is null ? 1m : 40m;
        if (account.Currency != "TRY")
        {
            scale /= 40m;
        }

        var today = OhvpsTime.StartOfDay(now);
        for (var day = 1; day <= Days; day++)
        {
            var date = today.AddDays(-day);
            var count = random.Next(0, 3);
            for (var i = 0; i < count; i++)
            {
                Add(Samples[random.Next(Samples.Length)], date.AddHours(20 - (i * 5)).AddMinutes(random.Next(0, 59)));
            }

            if (date.Day == 1 && account.Type == "VADESIZ")
            {
                Add(Salary, date.AddHours(3));
            }
        }

        transactions.Reverse(); // Kimlik sırası zaman sırasıyla aynı olsun.
        return transactions;

        void Add(Sample sample, DateTimeOffset at)
        {
            var amount = Math.Max(1m, Math.Round((sample.Min + ((sample.Max - sample.Min) * (decimal)random.NextDouble())) * scale, 2));
            var number = string.Create(CultureInfo.InvariantCulture, $"{accountNo:D3}{Days * 10 - transactions.Count:D6}");
            transactions.Add(new AccountTransaction
            {
                AccountId = account.Id,
                TransactionNo = $"ISL{number}",
                ReferenceNo = $"REF{number}",
                OccurredAt = at.ToUniversalTime(),
                Amount = amount,
                Direction = sample.Direction,
                BalanceAfter = balance,
                Channel = sample.Channel,
                Type = sample.Type,
                Purpose = sample.Purpose,
                Description = sample.Description,
                CounterpartyName = sample.Counterparty,
                CounterpartyIban = sample.Counterparty is null ? null : CreateIban(900 + Array.IndexOf(Samples, sample) + 1),
            });
            balance += sample.Direction == BrcAlc.Borc ? amount : -amount;
        }
#pragma warning restore CA5394
    }

    private sealed record Sample(
        string Type, string Direction, string Channel, string Purpose, decimal Min, decimal Max, string Description, string? Counterparty);

    private static readonly Sample Salary =
        new("EFT", BrcAlc.Alacak, "D", "05", 38_000, 38_001, "Aylık ödeme", "Hayali İşveren Ltd. Şti.");

    private static readonly Sample[] Samples =
    [
        new("FAST", BrcAlc.Borc, "M", "07", 150, 2_500, "Ortak masraf", "Deniz Hayali"),
        new("FAST", BrcAlc.Alacak, "M", "07", 100, 1_800, "Borç iadesi", "Ege Kurgu"),
        new("HAVALE", BrcAlc.Borc, "I", "01", 900, 2_200, "Aidat ve kira payı", "Örnek Site Yönetimi"),
        new("KURUM_FATURA_ODEMESI", BrcAlc.Borc, "M", "07", 200, 1_400, "Elektrik faturası", null),
        new("PARA_CEKME", BrcAlc.Borc, "A", "07", 200, 1_500, "ATM para çekme", null),
        new("UYE_ISYERI_ISLEMLERI", BrcAlc.Borc, "D", "04", 60, 1_900, "Alışveriş", null),
        new("UCRET_KOMISYON_FAIZ", BrcAlc.Borc, "D", "09", 5, 45, "EFT komisyonu", null),
    ];

    private static Guid Id(int no) => new(no, 0x0900, 0x4001, 0x80, 0, 0, 0, 0, 0, 0, 1);

    /// <summary>TR + 2 kontrol + 5 banka + 1 rezerv + 16 hesap no; ISO 13616 mod 97.</summary>
    private static string CreateIban(int accountNo)
    {
        var bban = string.Create(CultureInfo.InvariantCulture, $"090010{accountNo:D16}");
        var remainder = 0;
        foreach (var digit in bban + "292700") // T = 29, R = 27, kontrol = 00
        {
            remainder = ((remainder * 10) + (digit - '0')) % 97;
        }

        return string.Create(CultureInfo.InvariantCulture, $"TR{98 - remainder:D2}{bban}");
    }
}
