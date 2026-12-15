using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MyExpenses.Api.Data;
using MyExpenses.Api.Endpoints;
using MyExpenses.Api.Models;
using MyExpenses.Api.Services;
using Xunit;

namespace MyExpenses.Api.Tests.Endpoints;

public sealed class UnpaidPaymentGroupsTests
{
    /// <summary>
    /// 驗證跨月、同卡不同截止日、一次付清、分期、已繳與空截止日混合時，只加總未繳期款並依最早截止日穩定排序，
    /// 未定期限組排最後。
    /// </summary>
    [Fact]
    public async Task GetUnpaidGroups_AggregatesAllUnpaidPaymentsByCardAndDueMonth()
    {
        await using var db = await CreateDbAsync();
        var (cardA, cardB) = await SeedCardsAsync(db);
        // 卡 A：七月一次付清 1,000（7/15）＋分期第 1 期 3,000（7/15）＋已繳 500，另有同月較晚截止 200（7/25）。
        await SeedAsync(db, cardA, new DateOnly(2026, 1, 3), (1000m, "2026-07-15", false));
        await SeedAsync(db, cardA, new DateOnly(2026, 6, 1), (3000m, "2026-07-15", false), (3000m, "2026-08-15", false), (3000m, "2026-09-15", false));
        await SeedAsync(db, cardA, new DateOnly(2026, 6, 2), (500m, "2026-07-15", true));
        await SeedAsync(db, cardA, new DateOnly(2026, 6, 3), (200m, "2026-07-25", false));
        // 卡 B：七月 10 日截止，比卡 A 早；另有未定期限一筆。
        await SeedAsync(db, cardB, new DateOnly(2026, 6, 5), (800m, "2026-07-10", false));
        await SeedAsync(db, cardB, new DateOnly(2026, 6, 6), (450m, null, false));

        var result = await InstallmentEndpoints.GetUnpaidGroupsAsync(null, db, CreateTimeZoneService());

        Assert.Equal(
            new[] { (cardB, "2026-07"), (cardA, "2026-07"), (cardA, "2026-08"), (cardA, "2026-09"), (cardB, (string?)null) },
            result.Items.Select(group => ((int)group.CardId!, group.DueMonth)).ToArray());
        var julyA = result.Items[1];
        Assert.Equal(3, julyA.Count);
        Assert.Equal(4200m, julyA.Amount);
        Assert.Equal(new DateOnly(2026, 7, 15), julyA.EarliestDueDate);
        Assert.Equal("1234", julyA.CardLastFourDigits);
        Assert.Null(result.Items[^1].EarliestDueDate);
        Assert.Equal(5, result.GroupCount);
        Assert.Equal(7, result.PaymentCount);
        Assert.Equal(11450m, result.TotalAmount);
    }

    /// <summary>驗證卡片篩選只回傳該卡群組與合計，未定期限仍獨立成組。</summary>
    [Fact]
    public async Task GetUnpaidGroups_FiltersByCard()
    {
        await using var db = await CreateDbAsync();
        var (cardA, cardB) = await SeedCardsAsync(db);
        await SeedAsync(db, cardA, new DateOnly(2026, 6, 1), (1000m, "2026-07-15", false));
        await SeedAsync(db, cardB, new DateOnly(2026, 6, 1), (800m, "2026-07-10", false), (300m, null, false));

        var result = await InstallmentEndpoints.GetUnpaidGroupsAsync(cardB, db, CreateTimeZoneService());

        Assert.All(result.Items, group => Assert.Equal(cardB, group.CardId));
        Assert.Equal(new string?[] { "2026-07", null }, result.Items.Select(group => group.DueMonth));
        Assert.Equal(1100m, result.TotalAmount);
    }

    /// <summary>
    /// 驗證系統業務日 2026/12/15 時，近期區間截至下月末 2027/01/31：多卡的逾期、本月與下月最後一天全部計入近期，
    /// 再下一月首日與未定期限只計入未繳總額，完整群組順序不變。
    /// </summary>
    [Fact]
    public async Task GetUnpaidGroups_SumsRecentThroughEndOfNextMonth()
    {
        await using var db = await CreateDbAsync();
        var (cardA, cardB) = await SeedCardsAsync(db);
        await SeedAsync(db, cardA, new DateOnly(2026, 10, 1), (100m, "2026-11-20", false));
        await SeedAsync(db, cardA, new DateOnly(2026, 11, 1), (200m, "2026-12-15", false), (300m, "2027-01-31", false), (400m, "2027-02-01", false));
        await SeedAsync(db, cardB, new DateOnly(2026, 11, 1), (50m, "2026-12-10", true), (500m, "2027-01-10", false));
        await SeedAsync(db, cardB, new DateOnly(2026, 11, 2), (600m, null, false));

        var all = await InstallmentEndpoints.GetUnpaidGroupsAsync(null, db, CreateTimeZoneService());
        var single = await InstallmentEndpoints.GetUnpaidGroupsAsync(cardA, db, CreateTimeZoneService());

        Assert.Equal(new DateOnly(2027, 1, 31), all.RecentThrough);
        Assert.Equal(1100m, all.RecentAmount);
        Assert.Equal(2100m, all.TotalAmount);
        Assert.Equal(
            new[] { (cardA, "2026-11"), (cardA, "2026-12"), (cardB, "2027-01"), (cardA, "2027-01"), (cardA, "2027-02"), (cardB, (string?)null) },
            all.Items.Select(group => ((int)group.CardId!, group.DueMonth)).ToArray());
        Assert.Equal(new DateOnly(2027, 1, 31), single.RecentThrough);
        Assert.Equal(600m, single.RecentAmount);
        Assert.Equal(1000m, single.TotalAmount);
    }

    /// <summary>驗證沒有未繳期款時兩項合計皆為零，近期區間仍依系統業務日回傳。</summary>
    [Fact]
    public async Task GetUnpaidGroups_EmptyReturnsZeroTotals()
    {
        await using var db = await CreateDbAsync();
        await SeedCardsAsync(db);

        var result = await InstallmentEndpoints.GetUnpaidGroupsAsync(null, db, CreateTimeZoneService());

        Assert.Empty(result.Items);
        Assert.Equal(0m, result.RecentAmount);
        Assert.Equal(0m, result.TotalAmount);
        Assert.Equal(new DateOnly(2027, 1, 31), result.RecentThrough);
    }

    /// <summary>驗證近期區間依系統時區的業務日決定：UTC 仍是 12/31 但台北已是 1/1 時，下月末為 2/28。</summary>
    [Fact]
    public async Task GetUnpaidGroups_UsesSystemTimeZoneBusinessDate()
    {
        await using var db = await CreateDbAsync();
        await SeedCardsAsync(db);

        var result = await InstallmentEndpoints.GetUnpaidGroupsAsync(
            null,
            db,
            CreateTimeZoneService(new DateTimeOffset(2026, 12, 31, 17, 0, 0, TimeSpan.Zero)));

        Assert.Equal(new DateOnly(2027, 2, 28), result.RecentThrough);
    }

    /// <summary>驗證明細依卡片與截止月份列出全部未繳期款，包含較早購買的分期，不受刷卡日或分頁限制。</summary>
    [Fact]
    public async Task GetUnpaidItems_ReturnsWholeCardMonthRegardlessOfPurchaseDate()
    {
        await using var db = await CreateDbAsync();
        var (cardA, cardB) = await SeedCardsAsync(db);
        await SeedAsync(db, cardA, new DateOnly(2025, 1, 10), (100m, "2026-07-15", false));
        for (var index = 0; index < 30; index++)
            await SeedAsync(db, cardA, new DateOnly(2026, 6, 1).AddDays(index), (10m + index, "2026-07-15", false));
        await SeedAsync(db, cardA, new DateOnly(2026, 6, 1), (999m, "2026-07-15", true));
        await SeedAsync(db, cardA, new DateOnly(2026, 6, 1), (777m, "2026-08-15", false));
        await SeedAsync(db, cardB, new DateOnly(2026, 6, 1), (555m, "2026-07-15", false));

        var result = await InstallmentEndpoints.GetUnpaidItemsAsync(cardA, "2026-07", db);

        Assert.Equal(31, result.Count);
        Assert.Equal(100m + Enumerable.Range(0, 30).Sum(index => 10m + index), result.TotalAmount);
        Assert.Contains(result.Items, item => item.PurchaseDate == new DateOnly(2025, 1, 10));
        Assert.All(result.Items, item => Assert.Equal(cardA, item.CardId));
    }

    /// <summary>驗證省略截止月份時只回傳該卡未定期限期款，月份格式錯誤時拒絕。</summary>
    [Fact]
    public async Task GetUnpaidItems_UndatedGroupAndInvalidMonth()
    {
        await using var db = await CreateDbAsync();
        var (cardA, _) = await SeedCardsAsync(db);
        await SeedAsync(db, cardA, new DateOnly(2026, 6, 1), (300m, null, false), (400m, "2026-07-15", false));

        var undated = await InstallmentEndpoints.GetUnpaidItemsAsync(cardA, null, db);

        Assert.Equal(300m, Assert.Single(undated.Items).Amount);
        var exception = await Assert.ThrowsAsync<FinancialCommandException>(() =>
            InstallmentEndpoints.GetUnpaidItemsAsync(cardA, "2026-7", db));
        Assert.Equal(400, exception.StatusCode);
    }

    /// <summary>建立以 Asia/Taipei 為系統時區、時鐘固定的時區服務，預設業務日為 2026/12/15。</summary>
    private static TimeZoneService CreateTimeZoneService(DateTimeOffset? utcNow = null)
        => new(
            Microsoft.Extensions.Options.Options.Create(new MyExpenses.Api.Options.TimeZoneOptions { Default = "Asia/Taipei" }),
            new FixedTimeProvider(utcNow ?? new DateTimeOffset(2026, 12, 15, 4, 0, 0, TimeSpan.Zero)));

    /// <summary>回傳固定 UTC 時間的時鐘，讓業務日可重現。</summary>
    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        /// <summary>回傳固定的 UTC 時間。</summary>
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    /// <summary>建立隔離的記憶體 SQLite context。</summary>
    private static async Task<AppDbContext> CreateDbAsync()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        return db;
    }

    /// <summary>建立兩張信用卡。</summary>
    private static async Task<(int CardA, int CardB)> SeedCardsAsync(AppDbContext db)
    {
        var cardA = new CreditCard { BankName = "甲銀行", LastFourDigits = "1234", StatementDay = 1, DueDay = 15 };
        var cardB = new CreditCard { BankName = "乙銀行", LastFourDigits = "5678", StatementDay = 25, DueDay = 10 };
        db.AddRange(cardA, cardB);
        await db.SaveChangesAsync();
        return (cardA.Id, cardB.Id);
    }

    /// <summary>建立一筆分期與其期款。</summary>
    private static async Task SeedAsync(
        AppDbContext db,
        int cardId,
        DateOnly purchaseDate,
        params (decimal Amount, string? DueDate, bool Paid)[] payments)
    {
        var installment = new Installment
        {
            CardId = cardId,
            TotalAmount = payments.Sum(item => item.Amount),
            Periods = payments.Length,
            PerPeriod = payments[0].Amount,
            PurchaseDate = purchaseDate,
            Description = "測試",
        };
        for (var index = 0; index < payments.Length; index++)
        {
            installment.Payments.Add(new InstallmentPayment
            {
                Period = index + 1,
                Amount = payments[index].Amount,
                DueDate = payments[index].DueDate is null ? null : DateOnly.Parse(payments[index].DueDate!),
                IsPaid = payments[index].Paid,
                PaidDate = payments[index].Paid ? purchaseDate : null,
            });
        }
        db.Installments.Add(installment);
        await db.SaveChangesAsync();
    }
}
