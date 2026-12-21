using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MyExpenses.Api.Data;
using MyExpenses.Api.Models;
using MyExpenses.Api.Models.Requests;
using MyExpenses.Api.Models.Responses;
using MyExpenses.Api.Options;
using MyExpenses.Api.Services;
using Xunit;

namespace MyExpenses.Api.Tests.Services;

/// <summary>確認命令的原子性與雙連線競爭；使用隔離的 SQLite 檔案讓兩條連線真正並行。</summary>
public sealed class RecurringOccurrenceAtomicityTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Noon = new(2026, 3, 10, 4, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Due = new(2026, 3, 10);
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"recurring-{Guid.NewGuid():N}.db");
    private int _expenseRuleId;
    private int _cardRuleId;

    /// <summary>建立含參照資料與兩條規則（一般支出、刷卡）的隔離資料庫。</summary>
    public async Task InitializeAsync()
    {
        await using var db = new AppDbContext(Options());
        await db.Database.MigrateAsync();
        db.Categories.Add(new Category { Name = "娛樂", Type = CategoryType.Expense });
        db.PaymentMethods.Add(new PaymentMethod { Name = "現金", SystemCode = "cash" });
        db.CreditCards.Add(new CreditCard { BankName = "甲銀行", LastFourDigits = "1234", StatementDay = 15, DueDay = 3 });
        await db.SaveChangesAsync();
        RecurringRule Rule(RecurringRuleKind kind, int? paymentMethodId, int? cardId) => new()
        {
            Kind = kind, CategoryId = 1, PaymentMethodId = paymentMethodId, CardId = cardId, StartDate = Due,
            IntervalUnit = RecurringIntervalUnit.Month, IntervalCount = 1,
            Versions = [new RecurringRuleVersion { EffectiveFrom = Due, Amount = 100m, Description = "訂閱" }],
        };
        var expense = Rule(RecurringRuleKind.Expense, 1, null);
        var card = Rule(RecurringRuleKind.CreditCard, null, 1);
        db.RecurringRules.AddRange(expense, card);
        await db.SaveChangesAsync();
        (_expenseRuleId, _cardRuleId) = (expense.Id, card.Id);
    }

    /// <summary>刪除隔離資料庫檔案。</summary>
    public Task DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { _path, _path + "-wal", _path + "-shm" })
            File.Delete(file);
        return Task.CompletedTask;
    }

    /// <summary>一般確認在交易或「收據＋期別」寫入後失敗都整筆回復，之後以同鍵同內容重試成功。</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Confirm_Ordinary_RollsBackAtEveryWriteBoundaryAndRetries(int failAfterSave)
        => await AssertRollbackAndRetryAsync(_expenseRuleId, OrdinaryDraft(), failAfterSave);

    /// <summary>刷卡確認在分期、期款或「收據＋期別」寫入後失敗都整筆回復，不留下部分期款。</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Confirm_Card_RollsBackAtEveryWriteBoundaryAndRetries(int failAfterSave)
        => await AssertRollbackAndRetryAsync(_cardRuleId, CardDraft(), failAfterSave);

    /// <summary>兩條連線以同鍵同內容同時確認：只建立一筆交易，兩邊都取得同一結果。</summary>
    [Fact]
    public async Task TwoConnections_SameKey_CreateOneTransaction()
    {
        var key = Guid.NewGuid().ToString();

        var results = await RaceAsync(
            service => service.ConfirmAsync(_expenseRuleId, Due, OrdinaryDraft(), key),
            service => service.ConfirmAsync(_expenseRuleId, Due, OrdinaryDraft(), key));

        Assert.All(results, result => Assert.Null(result.Error));
        Assert.Single(results.Select(result => result.Value!.TransactionId).Distinct());
        await AssertCountsAsync(transactions: 1, installments: 0, receipts: 1, occurrences: 1);
    }

    /// <summary>兩條連線以不同鍵同時確認同一期：一筆成功，另一筆回 409，只有一筆交易。</summary>
    [Fact]
    public async Task TwoConnections_DifferentKeys_OnlyOneWins()
    {
        var results = await RaceAsync(
            service => service.ConfirmAsync(_expenseRuleId, Due, OrdinaryDraft(), Guid.NewGuid().ToString()),
            service => service.ConfirmAsync(_expenseRuleId, Due, OrdinaryDraft(), Guid.NewGuid().ToString()));

        Assert.Single(results, result => result.Error is null);
        Assert.Equal(409, Assert.Single(results, result => result.Error is not null).Error!.StatusCode);
        await AssertCountsAsync(transactions: 1, installments: 0, receipts: 1, occurrences: 1);
    }

    /// <summary>確認與略過同時進行：只留下一個終態；確認勝出才有交易與收據，略過勝出則完全沒有財務資料。</summary>
    [Fact]
    public async Task TwoConnections_ConfirmAndSkip_LeaveOneTerminalState()
    {
        var results = await RaceAsync(
            service => service.ConfirmAsync(_cardRuleId, Due, CardDraft(), Guid.NewGuid().ToString()),
            service => service.SkipAsync(_cardRuleId, Due));

        var winner = Assert.Single(results, result => result.Error is null).Value!;
        Assert.Equal(409, Assert.Single(results, result => result.Error is not null).Error!.StatusCode);
        var confirmed = winner.Status == RecurringOccurrenceStatus.Confirmed;
        await AssertCountsAsync(transactions: 0, installments: confirmed ? 1 : 0, receipts: confirmed ? 1 : 0, occurrences: 1);
        await using var db = new AppDbContext(Options());
        Assert.Equal(confirmed ? 1 : 0, await db.InstallmentPayments.CountAsync());
    }

    /// <summary>注入失敗後確認沒有任何部分寫入，清除狀態後同鍵重試只產生一組結果。</summary>
    private async Task AssertRollbackAndRetryAsync(int ruleId, RecurringConfirmRequest draft, int failAfterSave)
    {
        await using var db = new FailingDbContext(Options());
        var service = CreateService(db);
        var key = Guid.NewGuid().ToString();
        db.FailAfterSave = failAfterSave;

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ConfirmAsync(ruleId, Due, draft, key));
        await AssertCountsAsync(transactions: 0, installments: 0, receipts: 0, occurrences: 0);
        await using (var check = new AppDbContext(Options()))
            Assert.Equal(0, await check.InstallmentPayments.CountAsync());

        db.FailAfterSave = null;
        db.ChangeTracker.Clear();
        var retried = await service.ConfirmAsync(ruleId, Due, draft, key);
        var replayed = await service.ConfirmAsync(ruleId, Due, draft, key);
        Assert.False(retried.Replayed);
        Assert.True(replayed.Replayed);
        var isCard = ruleId == _cardRuleId;
        await AssertCountsAsync(transactions: isCard ? 0 : 1, installments: isCard ? 1 : 0, receipts: 1, occurrences: 1);
    }

    /// <summary>兩個服務各用獨立連線同時執行，收集各自的結果或命令錯誤。</summary>
    private async Task<List<(RecurringOccurrenceResult? Value, FinancialCommandException? Error)>> RaceAsync(
        params Func<RecurringOccurrenceService, Task<RecurringOccurrenceResult>>[] actions)
    {
        var contexts = actions.Select(_ => new AppDbContext(Options())).ToList();
        using var start = new Barrier(actions.Length);
        try
        {
            var tasks = actions.Select((action, index) => Task.Run(async () =>
            {
                var service = CreateService(contexts[index]);
                start.SignalAndWait();
                try
                {
                    return ((RecurringOccurrenceResult?)await action(service), (FinancialCommandException?)null);
                }
                catch (FinancialCommandException exception)
                {
                    return (null, exception);
                }
            }));
            return (await Task.WhenAll(tasks)).ToList();
        }
        finally
        {
            foreach (var context in contexts)
                await context.DisposeAsync();
        }
    }

    /// <summary>核對財務資料、收據與期別筆數。</summary>
    private async Task AssertCountsAsync(int transactions, int installments, int receipts, int occurrences)
    {
        await using var db = new AppDbContext(Options());
        Assert.Equal(
            (transactions, installments, receipts, occurrences),
            (await db.Transactions.IgnoreQueryFilters().CountAsync(), await db.Installments.CountAsync(),
                await db.IdempotencyRecords.CountAsync(), await db.RecurringOccurrences.CountAsync()));
    }

    /// <summary>以固定時鐘組出確認服務與它共用的命令服務。</summary>
    private static RecurringOccurrenceService CreateService(AppDbContext db)
    {
        var clock = new FixedClock(Noon);
        var timeZone = new TimeZoneService(Microsoft.Extensions.Options.Options.Create(new TimeZoneOptions { Default = "Asia/Taipei" }), clock);
        return new RecurringOccurrenceService(db, new TransactionCommandService(db, timeZone), new InstallmentCommandService(db, timeZone), timeZone, clock);
    }

    private static RecurringConfirmRequest OrdinaryDraft() => new(100m, Due, "訂閱", 1, 1, null, null);

    private static RecurringConfirmRequest CardDraft() => new(100m, Due, "訂閱", 1, null, 1, null);

    private DbContextOptions<AppDbContext> Options()
        => new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={_path};Foreign Keys=True;Pooling=False").Options;

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        /// <summary>回傳固定時間。</summary>
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FailingDbContext(DbContextOptions<AppDbContext> options) : AppDbContext(options)
    {
        private int _saves;

        /// <summary>第幾次保存成功送出後丟出例外；null 代表不注入。設定時重設計數。</summary>
        public int? FailAfterSave
        {
            get;
            set { field = value; _saves = 0; }
        }

        /// <summary>在指定的保存送達資料庫後注入失敗，模擬交易中途中斷。</summary>
        public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
        {
            var result = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
            if (++_saves == FailAfterSave)
                throw new InvalidOperationException("Injected post-save failure");
            return result;
        }
    }
}
