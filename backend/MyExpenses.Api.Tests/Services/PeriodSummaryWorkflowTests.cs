using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using MyExpenses.Api.Data;
using MyExpenses.Api.Models;
using MyExpenses.Api.Options;
using MyExpenses.Api.Services;
using Xunit;

namespace MyExpenses.Api.Tests.Services;

/// <summary>驗證月結快照選擇、月底時間窗判斷與報告的原子保存。</summary>
public sealed class PeriodSummaryWorkflowTests
{
    // 2026-11-30 為週一；台北 23:50 = UTC 15:50。
    private static readonly DateOnly NovemberEnd = new(2026, 11, 30);
    private static readonly DateTime NovemberSlot = Utc(11, 30, 15, 50);

    [Fact]
    public async Task GenerateMonth_SnapshotAfterStockUpdate_IsShared()
    {
        await using var test = await TestContext.CreateAsync(NovemberSlot);
        await test.AddStockUpdateAsync(NovemberEnd, Utc(11, 30, 15, 4));
        var snapshot = await test.AddSnapshotAsync(Utc(11, 30, 15, 30), 500m);

        await test.Workflow.GenerateMonthAsync(2026, 11);

        var report = await test.SingleReportAsync();
        Assert.Equal(snapshot.Id, report.MonthEndSnapshotId);
        Assert.False(report.IsBackfilled);
        Assert.Equal(NovemberSlot, report.GeneratedAtUtc);
        Assert.Equal(PeriodSummaryContent.CurrentSchemaVersion, report.SchemaVersion);
        Assert.Equal(500m, Content(report).NetWorth.End.Snapshot!.NetWorth);
        Assert.Equal(1, await test.Db.SnapshotBatches.CountAsync());
    }

    [Fact]
    public async Task GenerateMonth_SnapshotBeforeStockUpdate_CreatesNewOne()
    {
        await using var test = await TestContext.CreateAsync(NovemberSlot);
        await test.AddStockUpdateAsync(
            NovemberEnd, Utc(11, 30, 15, 4), ScheduledJobExecutionStatus.PartiallySucceeded);
        var early = await test.AddSnapshotAsync(Utc(11, 30, 15, 0), 500m);

        await test.Workflow.GenerateMonthAsync(2026, 11);

        await test.AssertCreatedMonthEndSnapshotAsync(early.Id, "月結快照 2026-11-30 23:50");
    }

    [Fact]
    public async Task GenerateMonth_NoSnapshot_CreatesAndReferencesIt()
    {
        await using var test = await TestContext.CreateAsync(NovemberSlot);
        await test.AddStockUpdateAsync(NovemberEnd, Utc(11, 30, 15, 4));
        test.Db.BankAccounts.Add(new BankAccount
        {
            BankName = "銀行",
            AccountNumber = "1",
            AccountType = "活期",
            Balance = 1234m,
        });
        await test.Db.SaveChangesAsync();

        await test.Workflow.GenerateMonthAsync(2026, 11);

        var snapshot = await test.Db.SnapshotBatches.AsNoTracking().SingleAsync();
        var report = await test.SingleReportAsync();
        Assert.Equal("月結快照 2026-11-30 23:50", snapshot.Name);
        Assert.Equal(snapshot.Id, report.MonthEndSnapshotId);
        var end = Content(report).NetWorth.End.Snapshot!;
        Assert.Equal(snapshot.Id, end.SnapshotId);
        Assert.Equal(1234m, end.NetWorth);
        Assert.Equal(NovemberEnd, end.SnapshotDate);
    }

    [Fact]
    public async Task GenerateMonth_Weekend_SharesLatestSnapshotOfTheDay()
    {
        // 2026-10-31 為週六，沒有股價更新時槽。
        await using var test = await TestContext.CreateAsync(Utc(10, 31, 15, 50));
        await test.AddSnapshotAsync(Utc(10, 30, 16, 30), 100m);
        var latest = await test.AddSnapshotAsync(Utc(10, 31, 1, 0), 200m);

        await test.Workflow.GenerateMonthAsync(2026, 10);

        Assert.Equal(latest.Id, (await test.SingleReportAsync()).MonthEndSnapshotId);
        Assert.Equal(2, await test.Db.SnapshotBatches.CountAsync());
    }

    [Theory]
    [InlineData(ScheduledJobExecutionStatus.Failed)]
    [InlineData(ScheduledJobExecutionStatus.Running)]
    [InlineData(ScheduledJobExecutionStatus.Interrupted)]
    [InlineData(null)]
    public async Task GenerateMonth_WeekdayWithoutSuccessfulStockUpdate_CreatesNewOne(
        ScheduledJobExecutionStatus? status)
    {
        await using var test = await TestContext.CreateAsync(NovemberSlot);
        if (status is not null)
            await test.AddStockUpdateAsync(NovemberEnd, Utc(11, 30, 15, 4), status.Value);
        var existing = await test.AddSnapshotAsync(Utc(11, 30, 15, 30), 500m);

        await test.Workflow.GenerateMonthAsync(2026, 11);

        await test.AssertCreatedMonthEndSnapshotAsync(existing.Id, "月結快照 2026-11-30 23:50");
    }

    [Fact]
    public async Task GenerateMonth_SnapshotFromInterruptedRun_IsSharedOnRerun()
    {
        await using var test = await TestContext.CreateAsync(Utc(11, 30, 15, 54));
        await test.AddStockUpdateAsync(NovemberEnd, Utc(11, 30, 15, 4));
        var earlier = await test.AddSnapshotAsync(Utc(11, 30, 15, 51), 500m);

        await test.Workflow.GenerateMonthAsync(2026, 11);

        Assert.Equal(earlier.Id, (await test.SingleReportAsync()).MonthEndSnapshotId);
        Assert.Equal(1, await test.Db.SnapshotBatches.CountAsync());
    }

    [Fact]
    public async Task GenerateMonth_AfterMonthEnd_UsesClosingSnapshotAndMarksBackfilled()
    {
        await using var test = await TestContext.CreateAsync(Utc(12, 2, 0, 10));
        var closing = await test.AddSnapshotAsync(Utc(11, 28, 4, 0), 500m);
        await test.AddSnapshotAsync(Utc(12, 1, 4, 0), 900m);

        await test.Workflow.GenerateMonthAsync(2026, 11);

        var report = await test.SingleReportAsync();
        Assert.True(report.IsBackfilled);
        Assert.Null(report.MonthEndSnapshotId);
        Assert.Equal(closing.Id, Content(report).NetWorth.End.Snapshot!.SnapshotId);
        Assert.Equal(2, await test.Db.SnapshotBatches.CountAsync());
    }

    [Fact]
    public async Task GenerateMonth_AfterMonthEndWithoutSnapshot_LeavesNetWorthUnavailable()
    {
        await using var test = await TestContext.CreateAsync(Utc(12, 2, 0, 10));

        await test.Workflow.GenerateMonthAsync(2026, 11);

        var report = await test.SingleReportAsync();
        Assert.Equal(
            PeriodSummaryUnavailableReason.MissingEndSnapshot,
            Content(report).NetWorth.End.UnavailableReason);
        Assert.Equal(0, await test.Db.SnapshotBatches.CountAsync());
    }

    [Theory]
    [InlineData("Asia/Taipei", true)]
    [InlineData("UTC", false)]
    public async Task GenerateMonth_MonthEndFollowsSystemTimeZone(string timeZoneId, bool isBackfilled)
    {
        await using var test = await TestContext.CreateAsync(Utc(11, 30, 17, 0), timeZoneId);

        await test.Workflow.GenerateMonthAsync(2026, 11);

        Assert.Equal(isBackfilled, (await test.SingleReportAsync()).IsBackfilled);
        Assert.Equal(isBackfilled ? 0 : 1, await test.Db.SnapshotBatches.CountAsync());
    }

    [Fact]
    public async Task GenerateMonth_ExistingReport_DoesNothing()
    {
        await using var test = await TestContext.CreateAsync(NovemberSlot);
        Assert.NotNull(await test.Workflow.GenerateMonthAsync(2026, 11));

        Assert.Null(await test.Workflow.GenerateMonthAsync(2026, 11));

        Assert.Equal(1, await test.Db.PeriodSummaryReports.CountAsync());
        Assert.Equal(1, await test.Db.SnapshotBatches.CountAsync());
    }

    [Fact]
    public async Task Generate_PeriodNotYetAtLastDay_Throws()
    {
        await using var test = await TestContext.CreateAsync(Utc(11, 29, 15, 50));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => test.Workflow.GenerateMonthAsync(2026, 11));
        await Assert.ThrowsAsync<InvalidOperationException>(() => test.Workflow.GenerateYearAsync(2026));

        Assert.Equal(0, await test.Db.PeriodSummaryReports.CountAsync());
        Assert.Equal(0, await test.Db.SnapshotBatches.CountAsync());
    }

    [Fact]
    public async Task RunPeriods_SingleMonth_OnlyGeneratesMonthlyReport()
    {
        await using var test = await TestContext.CreateAsync(NovemberSlot);

        var result = await test.Workflow.RunPeriodsAsync([new(2026, 11)], new());

        Assert.Equal(ScheduledJobWorkflowOutcome.Succeeded, result.Outcome);
        Assert.Equal(["month-2026-11"], result.TargetKeys);
        Assert.Equal(PeriodSummaryPeriodType.Month, (await test.SingleReportAsync()).PeriodType);
    }

    [Fact]
    public async Task RunPeriods_December_GeneratesYearAfterMonthSharingOneSnapshot()
    {
        await using var test = await TestContext.CreateAsync(Utc(12, 31, 15, 50));
        for (var month = 1; month <= 11; month++)
            await test.AddMonthlyReportAsync(2026, month, 100m);

        var result = await test.Workflow.RunPeriodsAsync([new(2026, 12), new(2026, null)], new());

        Assert.Equal(ScheduledJobWorkflowOutcome.Succeeded, result.Outcome);
        Assert.Equal(["month-2026-12", "year-2026"], result.SucceededTargetKeys);
        var snapshot = await test.Db.SnapshotBatches.AsNoTracking().SingleAsync();
        var december = await test.Db.PeriodSummaryReports.AsNoTracking().SingleAsync(item => item.Month == 12);
        var year = await test.Db.PeriodSummaryReports.AsNoTracking()
            .SingleAsync(item => item.PeriodType == PeriodSummaryPeriodType.Year);
        Assert.Equal(snapshot.Id, december.MonthEndSnapshotId);
        Assert.Equal(snapshot.Id, year.MonthEndSnapshotId);
        Assert.Null(year.Month);
        // 只有 12 月月報已保存、月報湊滿 12 份時才會出現差額。
        Assert.Equal(-1100m, Content(year).Annual!.MonthlyReportDifference!.Income);
    }

    [Fact]
    public async Task RunPeriods_DecemberMonthFailsFirst_YearStillRunsAndRetrySharesItsSnapshot()
    {
        await using var test = await TestContext.CreateAsync(Utc(12, 31, 15, 50));
        await test.AddForeignAccountAsync();
        test.Rates.Failures = 1;

        var execution = await test.RunWithRunnerAsync(new DateOnly(2026, 12, 31), new(2026, 12), new(2026, null));

        Assert.Equal(ScheduledJobExecutionStatus.Succeeded, execution.Status);
        Assert.Equal(2, execution.AttemptCount);
        Assert.Equal(2, await test.Db.PeriodSummaryReports.CountAsync());
        var snapshot = await test.Db.SnapshotBatches.AsNoTracking().SingleAsync();
        Assert.All(
            await test.Db.PeriodSummaryReports.AsNoTracking().ToListAsync(),
            report => Assert.Equal(snapshot.Id, report.MonthEndSnapshotId));
    }

    [Fact]
    public async Task GenerateYear_AfterDecemberEnd_UsesDecemberMonthEndSnapshot()
    {
        await using var test = await TestContext.CreateAsync(Utc(12, 31, 15, 50));
        await test.Workflow.GenerateMonthAsync(2026, 12);
        var monthEndId = (await test.SingleReportAsync()).MonthEndSnapshotId;
        test.Clock.UtcNow = new DateTime(2027, 1, 5, 0, 0, 0, DateTimeKind.Utc);
        await test.AddSnapshotAsync(Utc(12, 31, 15, 58), 999m);

        var year = await test.Workflow.GenerateYearAsync(2026);

        Assert.True(year!.IsBackfilled);
        Assert.Equal(monthEndId, year.MonthEndSnapshotId);
        Assert.Equal(monthEndId, Content(year).NetWorth.End.Snapshot!.SnapshotId);
    }

    [Fact]
    public async Task RunPeriods_RetryCrossingMidnight_DoesNotCreateSnapshot()
    {
        await using var test = await TestContext.CreateAsync(NovemberSlot);
        var closing = await test.AddSnapshotAsync(Utc(11, 28, 4, 0), 500m);
        await test.AddForeignAccountAsync();
        test.Rates.Failures = int.MaxValue;
        test.Rates.AdvancePerFailure = TimeSpan.FromMinutes(5);

        var execution = await test.RunWithRunnerAsync(NovemberEnd, new PeriodSummaryPeriod(2026, 11));

        Assert.Equal(ScheduledJobExecutionStatus.Succeeded, execution.Status);
        Assert.Equal(3, execution.AttemptCount);
        var report = await test.SingleReportAsync();
        Assert.True(report.IsBackfilled);
        Assert.Null(report.MonthEndSnapshotId);
        Assert.Equal(closing.Id, Content(report).NetWorth.End.Snapshot!.SnapshotId);
        Assert.Equal(1, await test.Db.SnapshotBatches.CountAsync());
    }

    [Theory]
    [InlineData(true, ScheduledJobRetryClassification.Retryable)]
    [InlineData(false, ScheduledJobRetryClassification.Permanent)]
    public async Task RunPeriods_ExchangeRateUnavailable_ReportsClassificationAndSavesNothing(
        bool isRetryable,
        ScheduledJobRetryClassification expected)
    {
        await using var test = await TestContext.CreateAsync(NovemberSlot);
        await test.AddForeignAccountAsync();
        test.Rates.Failures = int.MaxValue;
        test.Rates.IsRetryable = isRetryable;

        var result = await test.Workflow.RunPeriodsAsync([new(2026, 11)], new());

        Assert.Equal(ScheduledJobWorkflowOutcome.Failed, result.Outcome);
        Assert.Equal(expected, result.Retryability);
        Assert.Equal("ExchangeRateUnavailable", result.ResultCode);
        Assert.Equal("ExchangeRateUnavailable", result.FailedTargetCodes["month-2026-11"]);
        Assert.Equal(0, await test.Db.PeriodSummaryReports.CountAsync());
        Assert.Equal(0, await test.Db.SnapshotBatches.CountAsync());
    }

    [Fact]
    public async Task GenerateMonth_ReportSaveFails_RollsBackNewSnapshot()
    {
        await using var test = await TestContext.CreateAsync(NovemberSlot);
        await test.Db.Database.ExecuteSqlRawAsync(
            "CREATE TRIGGER FailReport BEFORE INSERT ON PeriodSummaryReports BEGIN SELECT RAISE(ABORT, 'x'); END");

        await Assert.ThrowsAsync<DbUpdateException>(() => test.Workflow.GenerateMonthAsync(2026, 11));

        Assert.Equal(0, await test.Db.SnapshotBatches.CountAsync());
    }

    /// <summary>建立 2026 年指定時間的 UTC instant。</summary>
    private static DateTime Utc(int month, int day, int hour, int minute)
        => new(2026, month, day, hour, minute, 0, DateTimeKind.Utc);

    /// <summary>讀回保存的報告內容。</summary>
    private static PeriodSummaryContent Content(PeriodSummaryReport report)
        => JsonSerializer.Deserialize<PeriodSummaryContent>(report.ContentJson, PeriodSummaryContent.JsonOptions)!;

    private sealed class TestContext : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;

        public required AppDbContext Db { get; init; }
        public required MutableTimeProvider Clock { get; init; }
        public required FlakyExchangeRateService Rates { get; init; }
        public required PeriodSummaryWorkflow Workflow { get; init; }

        /// <summary>持有記憶體資料庫連線直到測試結束。</summary>
        private TestContext(SqliteConnection connection) => _connection = connection;

        /// <summary>以指定時間與系統時區建立隔離的測試環境。</summary>
        public static async Task<TestContext> CreateAsync(DateTime utcNow, string timeZoneId = "Asia/Taipei")
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var db = new AppDbContext(
                new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
            await db.Database.EnsureCreatedAsync();
            var clock = new MutableTimeProvider { UtcNow = utcNow };
            var timeZone = new TimeZoneService(
                Microsoft.Extensions.Options.Options.Create(new TimeZoneOptions()), clock);
            Assert.True(await timeZone.UpdateAsync(db, timeZoneId));
            var rates = new FlakyExchangeRateService(clock);
            var builder = new PeriodSummaryContentBuilder(db, timeZone, new ConsumptionQueryService(db, timeZone));
            return new TestContext(connection)
            {
                Db = db,
                Clock = clock,
                Rates = rates,
                Workflow = new PeriodSummaryWorkflow(db, builder, timeZone, clock, rates),
            };
        }

        /// <summary>建立當天的股價更新 execution。</summary>
        public async Task AddStockUpdateAsync(
            DateOnly localDate,
            DateTime completedAtUtc,
            ScheduledJobExecutionStatus status = ScheduledJobExecutionStatus.Succeeded)
        {
            Db.ScheduledJobExecutions.Add(new ScheduledJobExecution
            {
                JobKey = ScheduledJobKey.StockPriceUpdate,
                ScheduledForUtc = localDate.ToDateTime(new TimeOnly(15, 0), DateTimeKind.Utc),
                ScheduleTimeZoneId = "Asia/Taipei",
                ScheduledLocalDate = localDate,
                Status = status,
                StartedAtUtc = completedAtUtc,
                CompletedAtUtc = status == ScheduledJobExecutionStatus.Running ? null : completedAtUtc,
            });
            await Db.SaveChangesAsync();
        }

        /// <summary>建立既有快照。</summary>
        public async Task<SnapshotBatch> AddSnapshotAsync(DateTime snapshotUtc, decimal netWorth)
        {
            var snapshot = new SnapshotBatch
            {
                Name = "fixture",
                SnapshotDate = snapshotUtc,
                TotalNetWorth = netWorth,
            };
            Db.SnapshotBatches.Add(snapshot);
            await Db.SaveChangesAsync();
            return snapshot;
        }

        /// <summary>建立外幣帳戶，使快照建立必須取得匯率。</summary>
        public async Task AddForeignAccountAsync()
        {
            Db.BankAccounts.Add(new BankAccount
            {
                BankName = "銀行",
                AccountNumber = "1",
                AccountType = "活期",
                Balance = 31m,
                CurrencyCode = "USD",
            });
            await Db.SaveChangesAsync();
        }

        /// <summary>建立只關心收入總額的已保存月報。</summary>
        public async Task AddMonthlyReportAsync(int year, int month, decimal income)
        {
            var content = new PeriodSummaryContent
            {
                IncomeExpense = new PeriodSummaryIncomeExpense(income, 0m, income),
                TopCategories = [],
                CreditCard = new PeriodSummaryCreditCard(0m, []),
                Installments = new PeriodSummaryInstallments(0m, 0m, 0m, 0m),
                NetWorth = new PeriodSummaryNetWorth(new(null), new(null), null),
                Investment = new PeriodSummaryInvestment(0m, 0m),
            };
            Db.PeriodSummaryReports.Add(new PeriodSummaryReport
            {
                PeriodType = PeriodSummaryPeriodType.Month,
                Year = year,
                Month = month,
                ContentJson = JsonSerializer.Serialize(content, PeriodSummaryContent.JsonOptions),
            });
            await Db.SaveChangesAsync();
        }

        /// <summary>透過共用 runner 執行指定期間，不等待重試間隔。</summary>
        public Task<ScheduledJobExecution> RunWithRunnerAsync(
            DateOnly localDate,
            params PeriodSummaryPeriod[] periods)
        {
            var pending = periods.ToList();
            var attempts = new Dictionary<PeriodSummaryPeriod, PeriodSummaryGenerationAttempt>();
            return new ScheduledJobRunner(
                    new ScheduledJobExecutionRepository(Db),
                    NullLogger<ScheduledJobRunner>.Instance,
                    TimeProvider.System,
                    new ScheduledJobRunnerOptions { RetryDelay = TimeSpan.Zero })
                .RunAsync(
                    ScheduledJobKey.PeriodSummary,
                    Clock.UtcNow,
                    "Asia/Taipei",
                    localDate,
                    (_, token) => Workflow.RunPeriodsAsync(pending, attempts, token));
        }

        /// <summary>讀取唯一一份報告。</summary>
        public Task<PeriodSummaryReport> SingleReportAsync()
            => Db.PeriodSummaryReports.AsNoTracking().SingleAsync();

        /// <summary>確認沒有沿用既有快照，而是建立並引用新的月結快照。</summary>
        public async Task AssertCreatedMonthEndSnapshotAsync(int existingId, string expectedName)
        {
            var created = await Db.SnapshotBatches.AsNoTracking().SingleAsync(item => item.Id != existingId);
            Assert.Equal(expectedName, created.Name);
            Assert.Equal(created.Id, (await SingleReportAsync()).MonthEndSnapshotId);
        }

        /// <summary>釋放 DbContext 與記憶體資料庫。</summary>
        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }

    /// <summary>可由測試推進的時鐘。</summary>
    private sealed class MutableTimeProvider : TimeProvider
    {
        public DateTime UtcNow { get; set; }

        /// <summary>回傳目前設定的 UTC instant。</summary>
        public override DateTimeOffset GetUtcNow() => new(UtcNow);
    }

    /// <summary>可指定失敗次數，並在失敗時推進時鐘以模擬重試經過的時間。</summary>
    private sealed class FlakyExchangeRateService(MutableTimeProvider clock) : IExchangeRateService
    {
        public int Failures { get; set; }
        public bool IsRetryable { get; set; } = true;
        public TimeSpan AdvancePerFailure { get; set; }

        /// <summary>在剩餘失敗次數內拋出匯率不可用，之後回傳固定匯率。</summary>
        public Task<ExchangeRateSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
        {
            if (Failures > 0)
            {
                Failures--;
                clock.UtcNow += AdvancePerFailure;
                throw new ExchangeRateUnavailableException(isRetryable: IsRetryable);
            }

            return Task.FromResult(new ExchangeRateSnapshot(
                "TWD",
                new Dictionary<string, decimal> { ["TWD"] = 1m, ["USD"] = 0.031m },
                clock.UtcNow,
                false));
        }

        /// <summary>快照建立直接使用匯率表，不經由此方法。</summary>
        public decimal? ConvertToBase(decimal amount, string currencyCode, ExchangeRateSnapshot snapshot)
            => throw new NotSupportedException();

        /// <summary>快照建立直接使用匯率表，不經由此方法。</summary>
        public bool TryConvertToBase(
            decimal amount,
            string currencyCode,
            ExchangeRateSnapshot snapshot,
            out decimal convertedAmount)
            => throw new NotSupportedException();
    }
}
