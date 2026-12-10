using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MyExpenses.Api.Data;
using MyExpenses.Api.Models;
using MyExpenses.Api.Options;
using MyExpenses.Api.Services;
using Xunit;

namespace MyExpenses.Api.Tests.Services;

/// <summary>驗證月結背景服務的起點、補產生、時槽選擇、期間重試間隔與嘗試紀錄清理。</summary>
public sealed class PeriodSummaryBackgroundServiceTests
{
    // 2026-11-30 台北 23:50 = UTC 15:50。
    private static readonly DateTime NovemberSlot = Utc(2026, 11, 30, 15, 50);

    [Fact]
    public async Task FirstCheck_SavesStartMonthAndNeverGeneratesEarlierPeriods()
    {
        // UTC 11/30 17:00 在台北已是 12/1，起點須依系統時區。
        await using var test = await TestContext.CreateAsync(Utc(2026, 11, 30, 17, 0));

        await test.CheckAsync();

        var settings = await test.Db.PeriodSummarySettings.AsNoTracking().SingleAsync();
        Assert.Equal((2026, 12), (settings.StartYear, settings.StartMonth));
        Assert.Empty(await test.ReportKeysAsync());
        Assert.Empty(await test.ExecutionsAsync());

        test.Clock.UtcNow = Utc(2027, 1, 2, 0, 0);
        await test.CheckAsync();

        Assert.Equal(["month-2026-12", "year-2026"], await test.ReportKeysAsync());
        Assert.Equal(12, (await test.Db.PeriodSummarySettings.AsNoTracking().SingleAsync()).StartMonth);
    }

    [Fact]
    public async Task Check_BeforeSlot_DoesNothing()
    {
        await using var test = await TestContext.CreateAsync(NovemberSlot.AddMinutes(-1), 2026, 11);

        await test.CheckAsync();

        Assert.Empty(await test.ReportKeysAsync());
        Assert.Empty(await test.ExecutionsAsync());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    public async Task Check_WithinMonthEndWindow_UsesMonthSlotAndIsNotBackfilled(int minutesAfterSlot)
    {
        await using var test = await TestContext.CreateAsync(
            NovemberSlot.AddMinutes(minutesAfterSlot).AddSeconds(20), 2026, 11);

        await test.CheckAsync();

        var execution = Assert.Single(await test.ExecutionsAsync());
        Assert.Equal(ScheduledJobKey.PeriodSummary, execution.JobKey);
        Assert.Equal(NovemberSlot, execution.ScheduledForUtc);
        Assert.Equal(new DateOnly(2026, 11, 30), execution.ScheduledLocalDate);
        Assert.Equal(ScheduledJobExecutionStatus.Succeeded, execution.Status);
        Assert.False((await test.Db.PeriodSummaryReports.AsNoTracking().SingleAsync()).IsBackfilled);
    }

    [Fact]
    public async Task Check_AfterDowntimeAcrossMonths_BackfillsInOrderWithYearReport()
    {
        await using var test = await TestContext.CreateAsync(Utc(2027, 2, 2, 0, 10), 2026, 11);

        await test.CheckAsync();

        Assert.Equal(["month-2026-11", "month-2026-12", "year-2026", "month-2027-01"], await test.ReportKeysAsync());
        Assert.All(await test.Db.PeriodSummaryReports.AsNoTracking().ToListAsync(), item => Assert.True(item.IsBackfilled));
        var execution = Assert.Single(await test.ExecutionsAsync());
        Assert.Equal(4, execution.TargetCount);
        Assert.Equal(ScheduledJobExecutionStatus.Succeeded, execution.Status);
        Assert.Equal(0, await test.Db.SnapshotBatches.CountAsync());
    }

    [Fact]
    public async Task Check_ExistingReports_DoesNotCreateAnotherExecution()
    {
        await using var test = await TestContext.CreateAsync(NovemberSlot, 2026, 11);
        await test.CheckAsync();

        test.Clock.UtcNow = NovemberSlot.AddMinutes(1);
        await test.CheckAsync();
        test.Restart();
        await test.CheckAsync();

        Assert.Single(await test.ReportKeysAsync());
        Assert.Single(await test.ExecutionsAsync());
    }

    [Theory]
    [InlineData(ScheduledJobExecutionStatus.Interrupted)]
    [InlineData(ScheduledJobExecutionStatus.Failed)]
    public async Task Check_OriginalSlotTerminal_RerunsWithDetectionMinute(ScheduledJobExecutionStatus status)
    {
        await using var test = await TestContext.CreateAsync(Utc(2026, 11, 30, 15, 54).AddSeconds(31), 2026, 11);
        await test.AddExecutionAsync(NovemberSlot, status);

        await test.CheckAsync();

        var executions = await test.ExecutionsAsync();
        Assert.Equal(2, executions.Count);
        Assert.Equal(Utc(2026, 11, 30, 15, 54), executions[1].ScheduledForUtc);
        Assert.Equal(ScheduledJobExecutionStatus.Succeeded, executions[1].Status);
        Assert.Single(await test.ReportKeysAsync());
    }

    [Fact]
    public async Task Check_RestartWithinOccupiedMinute_KeepsImmediateRetryForNextCheck()
    {
        await using var test = await TestContext.CreateAsync(NovemberSlot.AddSeconds(30), 2026, 11);
        await test.AddExecutionAsync(NovemberSlot, ScheduledJobExecutionStatus.Interrupted);
        await test.AddAttemptsAsync(11, NovemberSlot, "PeriodSummaryFailure");

        await test.CheckAsync();
        Assert.Empty(await test.ReportKeysAsync());
        test.Clock.UtcNow = NovemberSlot.AddSeconds(90);
        await test.CheckAsync();

        Assert.Single(await test.ReportKeysAsync());
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 4)]
    [InlineData(4, 8)]
    [InlineData(5, 16)]
    [InlineData(6, 24)]
    [InlineData(12, 24)]
    public async Task Check_ConsecutiveFailures_WaitsBeforeRetrying(int failures, int hours)
    {
        var lastFailure = Utc(2026, 11, 30, 17, 0);
        await using var test = await TestContext.CreateAsync(NovemberSlot.AddMinutes(-1), 2026, 11);
        await test.CheckAsync();
        await test.AddAttemptsAsync(
            11, lastFailure, Enumerable.Repeat("PeriodSummaryFailure", failures).ToArray());

        test.Clock.UtcNow = lastFailure.AddHours(hours).AddSeconds(-1);
        await test.CheckAsync();
        Assert.Empty(await test.ReportKeysAsync());
        Assert.Empty(await test.ExecutionsAsync());

        test.Clock.UtcNow = lastFailure.AddHours(hours);
        await test.CheckAsync();
        Assert.Single(await test.ReportKeysAsync());
    }

    [Fact]
    public async Task Check_FailuresBeforeLastSuccess_AreNotCounted()
    {
        var lastFailure = Utc(2026, 11, 30, 17, 0);
        await using var test = await TestContext.CreateAsync(NovemberSlot.AddMinutes(-1), 2026, 11);
        await test.CheckAsync();
        await test.AddAttemptsAsync(
            11, lastFailure, "PeriodSummaryFailure", "PeriodSummaryFailure", "Completed", "PeriodSummaryFailure");

        test.Clock.UtcNow = lastFailure.AddHours(1);
        await test.CheckAsync();

        Assert.Single(await test.ReportKeysAsync());
    }

    [Fact]
    public async Task Check_AfterRestart_RetriesImmediatelyAndKeepsFailureCount()
    {
        var firstCheck = Utc(2026, 12, 1, 1, 0);
        await using var test = await TestContext.CreateAsync(firstCheck, 2026, 11);
        await test.AddAttemptsAsync(11, firstCheck.AddMinutes(-1), "PeriodSummaryFailure", "PeriodSummaryFailure");
        await test.FailMonthAsync(11);

        await test.CheckAsync();

        Assert.Equal(3, await test.Db.PeriodSummaryGenerationAttempts.CountAsync());
        test.Clock.UtcNow = firstCheck.AddHours(4).AddMinutes(-1);
        await test.CheckAsync();
        Assert.Equal(3, await test.Db.PeriodSummaryGenerationAttempts.CountAsync());
        test.Clock.UtcNow = firstCheck.AddHours(4);
        await test.CheckAsync();
        Assert.Equal(4, await test.Db.PeriodSummaryGenerationAttempts.CountAsync());
        Assert.All(await test.ExecutionsAsync(), item => Assert.Equal(ScheduledJobExecutionStatus.Failed, item.Status));
    }

    [Theory]
    [InlineData(11, new[] { "month-2026-12", "year-2026", "month-2027-01" })]
    [InlineData(12, new[] { "month-2026-11", "year-2026", "month-2027-01" })]
    public async Task Check_SingleMonthFails_OtherPeriodsStillGenerate(int failingMonth, string[] expected)
    {
        await using var test = await TestContext.CreateAsync(Utc(2027, 2, 2, 0, 10), 2026, 11);
        await test.FailMonthAsync(failingMonth);

        await test.CheckAsync();

        Assert.Equal(expected, await test.ReportKeysAsync());
        var execution = Assert.Single(await test.ExecutionsAsync());
        Assert.Equal(ScheduledJobExecutionStatus.PartiallySucceeded, execution.Status);
        Assert.Equal(1, execution.AttemptCount);
        var attempts = await test.Db.PeriodSummaryGenerationAttempts.AsNoTracking().ToListAsync();
        Assert.Equal(4, attempts.Count);
        var failure = Assert.Single(attempts, item => item.ResultCode != "Completed");
        Assert.Equal((PeriodSummaryPeriodType.Month, failingMonth), (failure.PeriodType, failure.Month));
        Assert.Equal("PeriodSummaryFailure", failure.ResultCode);
        Assert.Equal(test.Clock.UtcNow, failure.AttemptedAtUtc);
    }

    [Fact]
    public async Task Check_RunnerRetry_KeepsOneAttemptRowPerPeriod()
    {
        // 12/31 時窗內：11 月永久失敗、12 月第一次匯率暫時失敗、年報成功。
        await using var test = await TestContext.CreateAsync(Utc(2026, 12, 31, 15, 50), 2026, 11);
        await test.FailMonthAsync(11);
        await test.AddForeignAccountAsync();
        test.Rates.Failures = 1;

        await test.CheckAsync();

        var execution = Assert.Single(await test.ExecutionsAsync());
        Assert.Equal(2, execution.AttemptCount);
        Assert.Equal(ScheduledJobExecutionStatus.PartiallySucceeded, execution.Status);
        Assert.Equal((3, 2, 1), (execution.TargetCount, execution.SucceededCount, execution.FailedCount));
        var attempts = await test.Db.PeriodSummaryGenerationAttempts.AsNoTracking()
            .OrderBy(item => item.Id)
            .Select(item => $"{item.Month ?? 0}:{item.ResultCode}")
            .ToListAsync();
        // 12 月重試沿用原列，只更新結果。
        Assert.Equal(["11:PeriodSummaryFailure", "12:Completed", "0:Completed"], attempts);
    }

    [Fact]
    public async Task Check_TransientFailureThroughAllRunnerAttempts_CountsAsOneFailure()
    {
        await using var test = await TestContext.CreateAsync(NovemberSlot, 2026, 11);
        await test.AddForeignAccountAsync();
        test.Rates.Failures = int.MaxValue;

        await test.CheckAsync();

        Assert.Equal(3, Assert.Single(await test.ExecutionsAsync()).AttemptCount);
        var attempt = await test.Db.PeriodSummaryGenerationAttempts.AsNoTracking().SingleAsync();
        Assert.Equal("ExchangeRateUnavailable", attempt.ResultCode);

        test.Clock.UtcNow = NovemberSlot.AddHours(1).AddSeconds(-1);
        await test.CheckAsync();
        Assert.Empty(await test.ReportKeysAsync());
        // 跨過午夜後補產生不建立快照，因此不再需要匯率。
        test.Clock.UtcNow = NovemberSlot.AddHours(1);
        await test.CheckAsync();
        Assert.Single(await test.ReportKeysAsync());
    }

    [Fact]
    public async Task Check_RemovesAttemptsOlderThanNinetyDays()
    {
        var now = Utc(2026, 12, 10, 0, 0);
        await using var test = await TestContext.CreateAsync(now);
        await test.AddAttemptsAsync(11, now.AddDays(-90).AddSeconds(-1), "PeriodSummaryFailure");
        await test.AddAttemptsAsync(10, now.AddDays(-90), "PeriodSummaryFailure");

        await test.CheckAsync();

        Assert.Equal(10, (await test.Db.PeriodSummaryGenerationAttempts.AsNoTracking().SingleAsync()).Month);
    }

    /// <summary>建立指定時間的 UTC instant。</summary>
    private static DateTime Utc(int year, int month, int day, int hour, int minute)
        => new(year, month, day, hour, minute, 0, DateTimeKind.Utc);

    private sealed class TestContext : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly ServiceProvider _services;
        private readonly TimeZoneService _timeZone;
        private PeriodSummaryBackgroundService _service;

        public AppDbContext Db { get; }
        public MutableTimeProvider Clock { get; }
        public FlakyExchangeRateService Rates { get; }

        /// <summary>組裝與正式註冊相同生命週期的服務，runner 重試不等待。</summary>
        private TestContext(SqliteConnection connection, DateTime utcNow)
        {
            _connection = connection;
            Clock = new MutableTimeProvider { UtcNow = utcNow };
            Rates = new FlakyExchangeRateService(Clock);
            _timeZone = new TimeZoneService(
                Microsoft.Extensions.Options.Options.Create(new TimeZoneOptions { Default = "Asia/Taipei" }), Clock);
            var services = new ServiceCollection();
            services.AddDbContext<AppDbContext>(options => options.UseSqlite(connection));
            services.AddSingleton(_timeZone);
            services.AddSingleton<TimeProvider>(Clock);
            services.AddSingleton<IExchangeRateService>(Rates);
            services.AddScoped<ConsumptionQueryService>();
            services.AddScoped<PeriodSummaryContentBuilder>();
            services.AddScoped<PeriodSummaryWorkflow>();
            services.AddScoped<ScheduledJobExecutionRepository>();
            services.AddScoped(provider => new ScheduledJobRunner(
                provider.GetRequiredService<ScheduledJobExecutionRepository>(),
                NullLogger<ScheduledJobRunner>.Instance,
                TimeProvider.System,
                new ScheduledJobRunnerOptions { RetryDelay = TimeSpan.Zero }));
            _services = services.BuildServiceProvider();
            Db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
            _service = CreateService();
        }

        /// <summary>建立隔離資料庫；指定起點時視為功能已在該月啟用。</summary>
        public static async Task<TestContext> CreateAsync(DateTime utcNow, int? startYear = null, int startMonth = 1)
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var test = new TestContext(connection, utcNow);
            await test.Db.Database.EnsureCreatedAsync();
            if (startYear is not null)
            {
                test.Db.PeriodSummarySettings.Add(new PeriodSummarySettings
                {
                    StartYear = startYear.Value,
                    StartMonth = startMonth,
                });
                await test.Db.SaveChangesAsync();
            }

            return test;
        }

        /// <summary>執行一次例行檢查。</summary>
        public Task CheckAsync() => _service.RunOnceAsync();

        /// <summary>以新的服務實例模擬程序重啟。</summary>
        public void Restart() => _service = CreateService();

        /// <summary>依建立順序列出報告期間。</summary>
        public async Task<List<string>> ReportKeysAsync()
            => (await Db.PeriodSummaryReports.AsNoTracking().OrderBy(item => item.Id).ToListAsync())
                .Select(item => item.Month is null ? $"year-{item.Year}" : $"month-{item.Year}-{item.Month:D2}")
                .ToList();

        /// <summary>依建立順序列出 execution。</summary>
        public Task<List<ScheduledJobExecution>> ExecutionsAsync()
            => Db.ScheduledJobExecutions.AsNoTracking().OrderBy(item => item.Id).ToListAsync();

        /// <summary>建立既有的月結報告 execution。</summary>
        public async Task AddExecutionAsync(DateTime scheduledForUtc, ScheduledJobExecutionStatus status)
        {
            Db.ScheduledJobExecutions.Add(new ScheduledJobExecution
            {
                JobKey = ScheduledJobKey.PeriodSummary,
                ScheduledForUtc = scheduledForUtc,
                ScheduleTimeZoneId = "Asia/Taipei",
                ScheduledLocalDate = new DateOnly(2026, 11, 30),
                Status = status,
                StartedAtUtc = scheduledForUtc,
                CompletedAtUtc = scheduledForUtc,
            });
            await Db.SaveChangesAsync();
        }

        /// <summary>寫入 2026 年指定月份的嘗試紀錄，最後一筆落在指定時間。</summary>
        public async Task AddAttemptsAsync(int month, DateTime lastAttemptedAtUtc, params string[] resultCodes)
        {
            for (var index = 0; index < resultCodes.Length; index++)
            {
                Db.PeriodSummaryGenerationAttempts.Add(new PeriodSummaryGenerationAttempt
                {
                    PeriodType = PeriodSummaryPeriodType.Month,
                    Year = 2026,
                    Month = month,
                    AttemptedAtUtc = lastAttemptedAtUtc.AddMinutes(index - resultCodes.Length + 1),
                    ResultCode = resultCodes[index],
                });
            }

            await Db.SaveChangesAsync();
        }

        /// <summary>讓指定月份的月報保存永久失敗。</summary>
        public Task FailMonthAsync(int month)
        {
            // SQLite 的 trigger 定義不接受參數，只能組出字面值；month 為 int，沒有注入風險。
            var sql = $"CREATE TRIGGER FailMonth BEFORE INSERT ON PeriodSummaryReports WHEN NEW.Month = {month:D} "
                + "BEGIN SELECT RAISE(ABORT, 'x'); END";
            return Db.Database.ExecuteSqlRawAsync(sql);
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

        /// <summary>釋放服務、DbContext 與記憶體資料庫。</summary>
        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            await _services.DisposeAsync();
            await _connection.DisposeAsync();
        }

        /// <summary>建立背景服務實例。</summary>
        private PeriodSummaryBackgroundService CreateService()
            => new(
                _services.GetRequiredService<IServiceScopeFactory>(),
                NullLogger<PeriodSummaryBackgroundService>.Instance,
                _timeZone,
                Clock);
    }

    /// <summary>可由測試推進的時鐘。</summary>
    private sealed class MutableTimeProvider : TimeProvider
    {
        public DateTime UtcNow { get; set; }

        /// <summary>回傳目前設定的 UTC instant。</summary>
        public override DateTimeOffset GetUtcNow() => new(UtcNow);
    }

    /// <summary>在指定次數內回報匯率暫時不可用。</summary>
    private sealed class FlakyExchangeRateService(MutableTimeProvider clock) : IExchangeRateService
    {
        public int Failures { get; set; }

        /// <summary>剩餘失敗次數用完後回傳固定匯率。</summary>
        public Task<ExchangeRateSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
        {
            if (Failures > 0)
            {
                Failures--;
                throw new ExchangeRateUnavailableException(isRetryable: true);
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
