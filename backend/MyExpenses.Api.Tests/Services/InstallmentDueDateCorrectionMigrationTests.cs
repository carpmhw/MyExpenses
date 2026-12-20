using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MyExpenses.Api.Data;
using MyExpenses.Api.Endpoints;
using MyExpenses.Api.Models;
using MyExpenses.Api.Models.Requests;
using MyExpenses.Api.Services;
using Xunit;

namespace MyExpenses.Api.Tests.Services;

public sealed class InstallmentDueDateCorrectionMigrationTests
{
    private const string BeforeCorrection = "20261214154808_RetireCreditCardBills";
    private const string Correction = "20261215140827_CorrectCrossMonthInstallmentDueDates";
    private static readonly string[] PreservedTables =
    [
        "Installments", "Withdrawals", "WithdrawalPayments", "SnapshotBatches", "PeriodSummaryReports", "CreditCards",
    ];

    /// <summary>
    /// 驗證升級只把符合舊算法的跨月卡未繳期款順延一月：部分已繳、匯款關聯、未定日期、未綁卡、
    /// 舊值不符、已正確日期與同月卡都保留，ID、金額、付款狀態、關聯與定格資料逐項不變。
    /// </summary>
    [Fact]
    public async Task Upgrade_CorrectsOnlyLegacyCrossMonthUnpaidDueDates()
    {
        await using var fixture = await Fixture.CreateAsync();
        var db = fixture.Db;
        var seed = await SeedAsync(db);

        // 舊版資料重現誤判：12/08 刷卡在系統業務日 12/15 前即被視為 12/09 逾期。
        Assert.Equal("2026-12-09", await ReadDueDateAsync(db, seed.Overdue));
        var paymentsBefore = await DumpPaymentsAsync(db);
        var preservedBefore = await DumpTablesAsync(db);
        var unpaidTotalBefore = await SumUnpaidAsync(db);

        // 只套用到校正本身，逐欄比對才不會混入後續 migration 新增的欄位。
        await db.Database.MigrateAsync(Correction);

        var expected = paymentsBefore.ToDictionary(row => row.Id);
        void Shift(int id, string dueDate) => expected[id] = expected[id] with { DueDate = dueDate };
        Shift(seed.Overdue, "2027-01-09");
        Shift(seed.Partial[2], "2027-03-09");
        Shift(seed.Partial[3], "2027-04-09");
        Shift(seed.Partial[4], "2027-05-09");
        Shift(seed.Partial[5], "2027-06-09");
        Shift(seed.AfterStatement, "2027-02-09");
        Shift(seed.MonthEnd[0], "2027-02-28");
        Shift(seed.MonthEnd[1], "2027-03-30");
        Assert.Equal(expected.Values.OrderBy(row => row.Id), await DumpPaymentsAsync(db));
        Assert.Equal(preservedBefore, await DumpTablesAsync(db));
        Assert.Equal(unpaidTotalBefore, await SumUnpaidAsync(db));
    }

    /// <summary>
    /// 以升級後樣本驗證：跨月卡不再有 12 月逾期群組；新月份明細查得到校正後的期款，
    /// 標記已繳與撤銷都同步更新近期應繳、未繳總額與分組。
    /// </summary>
    [Fact]
    public async Task UpgradedSample_NewMonthIsPayableAndUndoableWithoutFalseOverdue()
    {
        await using var fixture = await Fixture.CreateAsync();
        var db = fixture.Db;
        var seed = await SeedAsync(db);
        await db.Database.MigrateAsync();
        db.ChangeTracker.Clear();
        var timeZoneService = new TimeZoneService(
            Microsoft.Extensions.Options.Options.Create(new MyExpenses.Api.Options.TimeZoneOptions { Default = "Asia/Taipei" }),
            new FixedTimeProvider(new DateTimeOffset(2026, 12, 15, 4, 0, 0, TimeSpan.Zero)));
        var cardId = (await db.CreditCards.SingleAsync(card => card.LastFourDigits == "2309")).Id;
        var installmentId = (await db.InstallmentPayments.SingleAsync(payment => payment.Id == seed.Overdue)).InstallmentId;
        var service = new InstallmentCommandService(db, timeZoneService);

        var before = await InstallmentEndpoints.GetUnpaidGroupsAsync(cardId, db, timeZoneService);
        var december = await InstallmentEndpoints.GetUnpaidItemsAsync(cardId, "2026-12", db);
        var january = await InstallmentEndpoints.GetUnpaidItemsAsync(cardId, "2027-01", db);

        // 12 月只剩刻意保留的舊值不符（12/15）與匯款關聯期款，校正過的 12/08 刷卡不再顯示為 12/09 逾期。
        Assert.Equal(
            new[] { new DateOnly(2026, 12, 9), new DateOnly(2026, 12, 15) },
            december.Items.Select(item => item.DueDate!.Value).Order());
        Assert.DoesNotContain(december.Items, item => item.PaymentId == seed.Overdue);
        Assert.Contains(january.Items, item => item.PaymentId == seed.Overdue && item.DueDate == new DateOnly(2027, 1, 9));

        await service.SetInstallmentPaymentStateAsync(installmentId, seed.Overdue, new SetInstallmentPaymentStateRequest
        {
            IsPaid = true,
            PaidDate = new DateOnly(2026, 12, 15),
        });
        var paid = await InstallmentEndpoints.GetUnpaidGroupsAsync(cardId, db, timeZoneService);
        Assert.Equal(before.RecentAmount - 7601m, paid.RecentAmount);
        Assert.Equal(before.TotalAmount - 7601m, paid.TotalAmount);
        Assert.DoesNotContain(
            (await InstallmentEndpoints.GetUnpaidItemsAsync(cardId, "2027-01", db)).Items,
            item => item.PaymentId == seed.Overdue);

        await service.SetInstallmentPaymentStateAsync(installmentId, seed.Overdue, new SetInstallmentPaymentStateRequest { IsPaid = false });
        var undone = await InstallmentEndpoints.GetUnpaidGroupsAsync(cardId, db, timeZoneService);
        Assert.Equal(before.RecentAmount, undone.RecentAmount);
        Assert.Equal(before.TotalAmount, undone.TotalAmount);
        Assert.Equal(
            before.Items.Select(group => (group.DueMonth, group.Count, group.Amount)),
            undone.Items.Select(group => (group.DueMonth, group.Count, group.Amount)));
    }

    /// <summary>驗證已套用校正後再次啟動不會重複順延任何期款。</summary>
    [Fact]
    public async Task Restart_AfterCorrection_DoesNotShiftAgain()
    {
        await using var fixture = await Fixture.CreateAsync();
        var db = fixture.Db;
        await SeedAsync(db);
        await db.Database.MigrateAsync();
        var afterFirst = await DumpPaymentsAsync(db);

        await db.Database.MigrateAsync();

        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.Equal(afterFirst, await DumpPaymentsAsync(db));
    }

    /// <summary>驗證校正途中失敗時整個 migration 回滾，所有期款維持升級前內容且 migration 未記錄為已套用。</summary>
    [Fact]
    public async Task FailedCorrection_RollsBackEveryPayment()
    {
        await using var fixture = await Fixture.CreateAsync();
        var db = fixture.Db;
        var seed = await SeedAsync(db);
        var paymentsBefore = await DumpPaymentsAsync(db);
        await db.Database.ExecuteSqlRawAsync($"""
            CREATE TRIGGER FailDueDateCorrection BEFORE UPDATE OF DueDate ON InstallmentPayments
            WHEN NEW.Id = {seed.AfterStatement}
            BEGIN SELECT RAISE(ABORT, 'simulated correction failure'); END;
            """);

        await Assert.ThrowsAnyAsync<Exception>(() => db.Database.MigrateAsync());

        db.ChangeTracker.Clear();
        Assert.Equal(paymentsBefore, await DumpPaymentsAsync(db));
        Assert.Equal(BeforeCorrection, (await db.Database.GetAppliedMigrationsAsync()).Last());
    }

    /// <summary>寫入涵蓋各種校正與保留情境的舊版資料，回傳需要比對的期款識別碼。</summary>
    private static async Task<SeedIds> SeedAsync(AppDbContext db)
    {
        var crossMonth = new CreditCard { BankName = "跨月卡", LastFourDigits = "2309", StatementDay = 23, DueDay = 9 };
        var sameMonth = new CreditCard { BankName = "同月卡", LastFourDigits = "0723", StatementDay = 7, DueDay = 23 };
        var monthEnd = new CreditCard { BankName = "月底卡", LastFourDigits = "3130", StatementDay = 31, DueDay = 30 };
        var account = new BankAccount { BankName = "銀行", AccountNumber = "12345", AccountType = "活期", Balance = 10000m };
        db.AddRange(crossMonth, sameMonth, monthEnd, account);
        await db.SaveChangesAsync();

        // 部分已繳六期：前兩期已繳（第一期由匯款結清），後四期未繳且日期符合舊算法。
        var partial = await AddInstallmentAsync(db, crossMonth.Id, "2026-12-08", 37579m,
            ("2026-12-09", true), ("2027-01-09", true), ("2027-02-09", false),
            ("2027-03-09", false), ("2027-04-09", false), ("2027-05-09", false));
        var overdue = await AddInstallmentAsync(db, crossMonth.Id, "2026-12-08", 7601m, ("2026-12-09", false));
        var afterStatement = await AddInstallmentAsync(db, crossMonth.Id, "2026-12-24", 500m, ("2027-01-09", false));
        await AddInstallmentAsync(db, crossMonth.Id, "2026-12-08", 300m, (null, false));
        await AddInstallmentAsync(db, null, "2026-12-08", 200m, ("2026-12-09", false));
        await AddInstallmentAsync(db, crossMonth.Id, "2026-12-08", 100m, ("2026-12-15", false));
        await AddInstallmentAsync(db, crossMonth.Id, "2026-12-08", 150m, ("2027-01-09", false));
        await AddInstallmentAsync(db, sameMonth.Id, "2026-12-08", 250m, ("2027-01-23", false));
        var linkedUnpaid = await AddInstallmentAsync(db, crossMonth.Id, "2026-12-08", 400m, ("2026-12-09", false));
        var monthEndCard = await AddInstallmentAsync(db, monthEnd.Id, "2027-01-05", 600m,
            ("2027-01-30", false), ("2027-02-28", false));

        var withdrawal = new Withdrawal
        {
            Amount = 6663m,
            Date = new DateOnly(2026, 12, 9),
            BankAccountId = account.Id,
            Kind = WithdrawalKind.CardTransfer,
            CardId = crossMonth.Id,
            DueMonth = "2026-12",
            SelectedTotal = 6663m,
            Difference = 0m,
        };
        db.Withdrawals.Add(withdrawal);
        await db.SaveChangesAsync();
        db.WithdrawalPayments.AddRange(
            new WithdrawalPayment { WithdrawalId = withdrawal.Id, InstallmentPaymentId = partial[0], Amount = 6263m },
            new WithdrawalPayment { WithdrawalId = withdrawal.Id, InstallmentPaymentId = linkedUnpaid[0], Amount = 400m });

        var snapshot = new SnapshotBatch
        {
            Name = "十一月月結",
            SnapshotDate = new DateTime(2026, 11, 30, 15, 0, 0, DateTimeKind.Utc),
            TotalAssets = 10000m,
            TotalNetWorth = 10000m,
            IsMonthEnd = true,
            BankDetails = [new BankDetail { BankName = "銀行", AccountNumber = "12345", Balance = 10000m, CurrencyCode = "TWD", BaseCurrencyCode = "TWD" }],
        };
        db.SnapshotBatches.Add(snapshot);
        await db.SaveChangesAsync();
        db.PeriodSummaryReports.Add(new PeriodSummaryReport
        {
            PeriodType = PeriodSummaryPeriodType.Month,
            Year = 2026,
            Month = 11,
            GeneratedAtUtc = new DateTime(2026, 11, 30, 16, 0, 0, DateTimeKind.Utc),
            MonthEndSnapshotId = snapshot.Id,
            ContentJson = "{\"frozen\":true,\"installmentDue\":7601}",
        });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        return new SeedIds(partial, overdue[0], afterStatement[0], monthEndCard);
    }

    /// <summary>以指定截止日與付款狀態寫入舊版付款時程，金額依共用拆分規則保留尾差。</summary>
    private static async Task<int[]> AddInstallmentAsync(
        AppDbContext db,
        int? cardId,
        string purchaseDate,
        decimal total,
        params (string? DueDate, bool IsPaid)[] payments)
    {
        // 分期本體以舊版欄位直接寫入：目前的 EF 模型已含之後 migration 新增的欄位，無法寫入升級前的資料表。
        var amounts = InstallmentScheduleCalculator.CalculateAmounts(total, payments.Length);
        var installmentId = (await db.Database.SqlQuery<int>($"""
            INSERT INTO Installments (CardId, TotalAmount, Periods, PerPeriod, PurchaseDate, Description, CreatedAt)
            VALUES ({cardId}, {total.ToString(CultureInfo.InvariantCulture)}, {payments.Length},
                {amounts[0].ToString(CultureInfo.InvariantCulture)}, {purchaseDate}, '舊版期款', '2026-12-08 00:00:00')
            RETURNING Id
            """).ToListAsync()).Single();
        var created = payments.Select((payment, index) => new InstallmentPayment
        {
            InstallmentId = installmentId,
            Period = index + 1,
            Amount = amounts[index],
            IsPaid = payment.IsPaid,
            PaidDate = payment.IsPaid ? new DateOnly(2026, 12, 9) : null,
            DueDate = payment.DueDate is null ? null : DateOnly.Parse(payment.DueDate, CultureInfo.InvariantCulture),
        }).ToList();
        db.InstallmentPayments.AddRange(created);
        await db.SaveChangesAsync();
        return created.Select(payment => payment.Id).ToArray();
    }

    /// <summary>以 decimal 加總全部未繳期款，確認校正前後未繳總額相等。</summary>
    private static async Task<decimal> SumUnpaidAsync(AppDbContext db)
        => (await db.InstallmentPayments.Where(item => !item.IsPaid).Select(item => item.Amount).ToListAsync()).Sum();

    /// <summary>以原始儲存值讀取指定期款的截止日。</summary>
    private static async Task<string?> ReadDueDateAsync(AppDbContext db, int paymentId)
        => (await DumpPaymentsAsync(db)).Single(row => row.Id == paymentId).DueDate;

    /// <summary>以原始儲存值讀取全部期款欄位，逐項比對 ID、金額、付款狀態與截止日。</summary>
    private static async Task<List<PaymentRow>> DumpPaymentsAsync(AppDbContext db)
    {
        await db.Database.OpenConnectionAsync();
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = "SELECT Id, InstallmentId, Period, Amount, IsPaid, PaidDate, DueDate FROM InstallmentPayments ORDER BY Id";
        var rows = new List<PaymentRow>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(new PaymentRow(
                reader.GetInt32(0),
                reader.GetInt32(1),
                reader.GetInt32(2),
                Convert.ToString(reader.GetValue(3), CultureInfo.InvariantCulture)!,
                reader.GetBoolean(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetString(6)));
        }
        return rows;
    }

    /// <summary>以原始儲存值逐列序列化不應被校正影響的資料表。</summary>
    private static async Task<List<string>> DumpTablesAsync(AppDbContext db)
    {
        await db.Database.OpenConnectionAsync();
        var rows = new List<string>();
        foreach (var table in PreservedTables)
        {
            await using var command = db.Database.GetDbConnection().CreateCommand();
            command.CommandText = $"SELECT * FROM {table} ORDER BY Id";
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                rows.Add(table + ":" + string.Join("|", Enumerable.Range(0, reader.FieldCount)
                    .Select(index => $"{reader.GetName(index)}={(reader.IsDBNull(index) ? "<null>" : Convert.ToString(reader.GetValue(index), CultureInfo.InvariantCulture))}")));
            }
        }
        return rows;
    }

    /// <summary>回傳固定 UTC 時間的時鐘，讓系統業務日可重現。</summary>
    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        /// <summary>回傳固定的 UTC 時間。</summary>
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    /// <summary>單筆期款的原始儲存值。</summary>
    private sealed record PaymentRow(int Id, int InstallmentId, int Period, string Amount, bool IsPaid, string? PaidDate, string? DueDate);

    /// <summary>需要在升級後比對的期款識別碼。</summary>
    private sealed record SeedIds(int[] Partial, int Overdue, int AfterStatement, int[] MonthEnd);

    /// <summary>提供停在校正前 migration 的隔離 in-memory SQLite 資料庫。</summary>
    private sealed class Fixture(SqliteConnection connection, AppDbContext db) : IAsyncDisposable
    {
        public AppDbContext Db { get; } = db;

        /// <summary>建立隔離資料庫並套用至校正前的 migration。</summary>
        public static async Task<Fixture> CreateAsync()
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
            await db.Database.MigrateAsync(BeforeCorrection);
            return new Fixture(connection, db);
        }

        /// <summary>釋放資料庫內容與連線。</summary>
        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            await connection.DisposeAsync();
        }
    }
}
