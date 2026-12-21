using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MyExpenses.Api.Data;
using MyExpenses.Api.Models;

namespace MyExpenses.Api.Benchmarks;

/// <summary>
/// 以固定種子產生消費查詢量測資料：五年分布、普通與刷卡約 7:3，混入收入、卡費、軟刪除、跨期與多重關聯、
/// 同日同 ID、中文及大小寫混合描述，約六成刷卡帶支出類別。所有時間欄位皆固定，相同種子與筆數必定產生逐欄相同的資料庫內容。
/// </summary>
public static class ConsumptionDataSeeder
{
    /// <summary>資料分布的第一天；量測的全期場景以此為起點。</summary>
    public static readonly DateOnly FirstDate = new(2022, 1, 1);

    /// <summary>資料分布的最後一天，與 <see cref="FirstDate"/> 合計五年。</summary>
    public static readonly DateOnly LastDate = new(2026, 12, 31);

    private static readonly DateTime FixedCreatedAt = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly string[] Descriptions =
    [
        "午餐便當", "Morning Coffee", "COFFEE 拿鐵", "coffee豆", "超市 Costco", "costco 量販", "捷運加值",
        "Netflix 訂閱", "NETFLIX", "電費帳單", "水費", "加油", "早餐店", "晚餐聚餐", "書店 Books", "藥局",
        "Uber 車資", "uber eats", "手機分期", "家電 Dyson", "咖啡廳", "停車費", "健身房 Gym", "gym 月費",
    ];

    private static readonly string?[] Notes = [null, null, null, null, "備註 Coffee", "同事 AA", "出差 TRIP", "trip 報帳"];

    /// <summary>
    /// 在指定路徑建立新資料庫並寫入 <paramref name="totalRecords"/> 筆來源資料（普通交易加信用卡分期）。
    /// 既有檔案會先刪除，避免殘留資料影響可重現性；呼叫端負責只指向量測用的隔離路徑。
    /// </summary>
    public static async Task CreateAsync(string databasePath, int totalRecords, int seed)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(databasePath))!);
        foreach (var path in new[] { databasePath, databasePath + "-wal", databasePath + "-shm", databasePath + "-journal" })
            File.Delete(path);

        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={databasePath}").Options;
        await using var db = new AppDbContext(options);
        await db.Database.MigrateAsync();
        db.ChangeTracker.AutoDetectChangesEnabled = false;

        var random = new Random(seed);
        var categories = new[] { "飲食", "交通", "娛樂", "居家", "醫療", "購物", "教育", "旅遊", "其他" }
            .Select((name, index) => new Category { Name = name, Type = CategoryType.Expense, SortOrder = index, SystemCode = $"bench-{index}" })
            .ToList();
        var living = new Category { Name = "生活", Type = CategoryType.Expense, SortOrder = 20, SystemCode = "living" };
        var income = new Category { Name = "薪資", Type = CategoryType.Income, SortOrder = 30, SystemCode = "bench-income" };
        var paymentMethods = new[] { "現金", "悠遊卡", "轉帳" }
            .Select((name, index) => new PaymentMethod { Name = name, SortOrder = index, SystemCode = $"bench-pay-{index}" })
            .ToList();
        var cards = new[] { ("台灣銀行", "1111"), ("Bench Bank", "2222"), ("測試銀行", "3333") }
            .Select(card => new CreditCard
            {
                BankName = card.Item1,
                LastFourDigits = card.Item2,
                StatementDay = 15,
                DueDay = 3,
                CreatedAt = FixedCreatedAt,
                UpdatedAt = FixedCreatedAt,
            })
            .ToList();
        db.AddRange(categories);
        db.AddRange(living, income);
        db.AddRange(paymentMethods);
        db.AddRange(cards);
        await db.SaveChangesAsync();

        var dayCount = LastDate.DayNumber - FirstDate.DayNumber + 1;
        var creditCount = (int)Math.Round(totalRecords * 0.3m);
        var transactionCount = totalRecords - creditCount;
        var transactions = new List<Transaction>(transactionCount);
        for (var index = 0; index < transactionCount; index++)
        {
            var roll = random.Next(100);
            var date = FirstDate.AddDays(random.Next(dayCount));
            var transaction = new Transaction
            {
                Type = roll < 5 ? TransactionType.Income : TransactionType.Expense,
                Amount = random.Next(1, 2_000_000) / 100m,
                Date = date,
                Description = Descriptions[random.Next(Descriptions.Length)],
                Notes = Notes[random.Next(Notes.Length)],
                CategoryId = roll < 5 ? income.Id : categories[random.Next(categories.Count)].Id,
                PaymentMethodId = random.Next(10) == 0 ? null : paymentMethods[random.Next(paymentMethods.Count)].Id,
                CreatedAt = FixedCreatedAt,
            };
            if (roll is >= 5 and < 8)
            {
                transaction.CategoryId = living.Id;
                transaction.Description = random.Next(2) == 0 ? $"信用卡帳單 {date.Month} 月" : "生活雜支";
            }
            if (random.Next(50) == 0)
                transaction.DeletedAt = FixedCreatedAt;
            transactions.Add(transaction);
        }
        foreach (var batch in transactions.Chunk(5000))
        {
            db.Transactions.AddRange(batch);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
        }

        var expenses = transactions.Where(item => item.Type == TransactionType.Expense).ToList();
        // 刷卡分類使用獨立亂數序列：其餘欄位與加入分類前的資料逐欄相同，約六成刷卡有類別、其餘未分類。
        var categoryRandom = new Random(seed + 1);
        var linkedIds = new List<int>();
        var installments = new List<Installment>(creditCount);
        for (var index = 0; index < creditCount; index++)
        {
            var roll = random.Next(1000);
            var periods = random.Next(10) == 0 ? random.Next(2, 25) : 1;
            var total = random.Next(100, 5_000_000) / 100m;
            var installment = new Installment
            {
                CardId = random.Next(20) == 0 ? null : cards[random.Next(cards.Count)].Id,
                TotalAmount = total,
                Periods = periods,
                PerPeriod = Math.Round(total / periods, 2),
                PurchaseDate = FirstDate.AddDays(random.Next(dayCount)),
                Description = Descriptions[random.Next(Descriptions.Length)],
                CategoryId = categoryRandom.Next(10) < 6 ? categories[categoryRandom.Next(categories.Count)].Id : null,
                CreatedAt = FixedCreatedAt,
            };
            if (roll < 30)
            {
                var linked = expenses[random.Next(expenses.Count)];
                installment.TransactionId = linked.Id;
                // 跨期關聯：購買日與普通端相差最多 40 天，但限制在五年分布內，全期場景才涵蓋完整資料。
                var shifted = linked.Date.AddDays(random.Next(-40, 41));
                installment.PurchaseDate = shifted < FirstDate ? FirstDate : shifted > LastDate ? LastDate : shifted;
                linkedIds.Add(linked.Id);
            }
            else if (roll < 33 && linkedIds.Count > 0)
            {
                installment.TransactionId = linkedIds[random.Next(linkedIds.Count)];
            }
            installments.Add(installment);
        }
        foreach (var batch in installments.Chunk(5000))
        {
            db.Installments.AddRange(batch);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
        }
    }

    /// <summary>
    /// 依表與主鍵順序讀出量測相關的全部欄位並計算 SHA-256，用來確認相同種子重建的內容逐欄一致。
    /// 直接讀 SQLite 原始值，避開 EF 全域篩選與型別轉換對比對結果的影響。
    /// </summary>
    public static string ComputeContentHash(string databasePath)
    {
        using var connection = new SqliteConnection($"Data Source={databasePath};Mode=ReadOnly;Pooling=False");
        connection.Open();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var table in new[] { "Categories", "PaymentMethods", "CreditCards", "Transactions", "Installments" })
        {
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT * FROM \"{table}\" ORDER BY \"Id\"";
            using var reader = command.ExecuteReader();
            hash.AppendData(Encoding.UTF8.GetBytes($"#{table}\n"));
            while (reader.Read())
            {
                for (var column = 0; column < reader.FieldCount; column++)
                    hash.AppendData(Encoding.UTF8.GetBytes((reader.IsDBNull(column) ? "\u0000" : Convert.ToString(reader.GetValue(column), System.Globalization.CultureInfo.InvariantCulture)) + "\u001f"));
                hash.AppendData("\n"u8);
            }
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
