using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MyExpenses.Api.Data;
using MyExpenses.Api.Endpoints;
using MyExpenses.Api.Models;
using MyExpenses.Api.Options;
using MyExpenses.Api.Services;
using Xunit;

namespace MyExpenses.Api.Tests.Services;

/// <summary>以既有報表邏輯的回傳值作為期望值，鎖定月報與年報內容不與報表頁分歧。</summary>
public sealed class PeriodSummaryContentBuilderTests
{
    [Fact]
    public async Task BuildMonth_IncomeExpense_MatchesTrendAndDashboardWithDifference()
    {
        await using var test = await TestContext.CreateAsync();
        var food = await test.AddCategoryAsync("餐飲");
        var salary = await test.AddCategoryAsync("薪資", CategoryType.Income);
        await test.AddTransactionAsync(TransactionType.Income, 50000m, new DateOnly(2026, 10, 1), salary);
        await test.AddTransactionAsync(TransactionType.Expense, 1000.25m, new DateOnly(2026, 10, 31), food);
        await test.AddTransactionAsync(TransactionType.Income, 52000m, new DateOnly(2026, 11, 1), salary);
        await test.AddTransactionAsync(TransactionType.Expense, 3000.75m, new DateOnly(2026, 11, 30), food);
        await test.AddTransactionAsync(TransactionType.Expense, 999m, new DateOnly(2026, 12, 1), food);

        var content = await test.Builder.BuildMonthAsync(2026, 11, null, null);

        var trend = await test.GetAsync("/api/reports/income-expense-trend?dateStart=2026-11-01&dateEnd=2026-11-30");
        var point = Assert.Single(trend.EnumerateArray());
        Assert.Equal(point.GetProperty("income").GetDecimal(), content.IncomeExpense.Income);
        Assert.Equal(point.GetProperty("expense").GetDecimal(), content.IncomeExpense.Expense);
        var dashboard = await test.GetAsync("/api/reports/dashboard-summary?year=2026&month=11");
        Assert.Equal(dashboard.GetProperty("totalExpenses").GetDecimal(), content.IncomeExpense.Expense);
        Assert.Equal(new PeriodSummaryIncomeExpense(52000m, 3000.75m, 48999.25m), content.IncomeExpense);
        Assert.Equal(new PeriodSummaryIncomeExpense(2000m, 2000.50m, -0.50m), content.DifferenceFromPreviousMonth);
        Assert.Null(content.Annual);
    }

    [Fact]
    public async Task BuildMonth_EmptyPreviousMonth_ComparesAgainstZero()
    {
        await using var test = await TestContext.CreateAsync();
        var food = await test.AddCategoryAsync("餐飲");
        await test.AddTransactionAsync(TransactionType.Expense, 100m, new DateOnly(2026, 11, 5), food);

        var content = await test.Builder.BuildMonthAsync(2026, 11, null, null);

        Assert.Equal(new PeriodSummaryIncomeExpense(0m, 100m, -100m), content.DifferenceFromPreviousMonth);
    }

    [Fact]
    public async Task BuildMonth_TopCategories_MatchDistributionWithPreviousMonthAmounts()
    {
        await using var test = await TestContext.CreateAsync();
        var categories = new List<int>();
        for (var index = 1; index <= 6; index++)
        {
            var id = await test.AddCategoryAsync($"分類{index}");
            categories.Add(id);
            await test.AddTransactionAsync(TransactionType.Expense, index * 100m, new DateOnly(2026, 11, 10), id);
        }
        await test.AddTransactionAsync(TransactionType.Expense, 250m, new DateOnly(2026, 10, 10), categories[5]);

        var content = await test.Builder.BuildMonthAsync(2026, 11, null, null);

        var distribution = await test.GetAsync(
            "/api/reports/category-distribution?dateStart=2026-11-01&dateEnd=2026-11-30");
        var expected = distribution.EnumerateArray().Take(5).Select(item => (
            item.GetProperty("categoryId").GetInt32(),
            item.GetProperty("categoryName").GetString()!,
            item.GetProperty("total").GetDecimal(),
            item.GetProperty("percentage").GetDecimal())).ToList();
        Assert.Equal(
            expected,
            content.TopCategories.Select(item => (item.CategoryId, item.Name, item.Amount, item.Percentage)).ToList());
        Assert.Equal(5, content.TopCategories.Count);
        Assert.Equal(250m, content.TopCategories[0].PreviousMonthAmount);
        Assert.Equal(0m, content.TopCategories[1].PreviousMonthAmount);
    }

    [Fact]
    public async Task BuildMonth_CreditCard_UsesPurchaseDateAndExcludesRepayment()
    {
        await using var test = await TestContext.CreateAsync();
        var living = await test.AddCategoryAsync("生活", systemCode: "living");
        var first = await test.AddCardAsync("甲銀行", "1111");
        var second = await test.AddCardAsync("乙銀行", "2222");
        await test.AddInstallmentAsync(first, 1200m, new DateOnly(2026, 11, 5));
        await test.AddInstallmentAsync(first, 300m, new DateOnly(2026, 11, 30));
        await test.AddInstallmentAsync(second, 5000m, new DateOnly(2026, 11, 20));
        await test.AddInstallmentAsync(second, 777m, new DateOnly(2026, 10, 31));
        await test.AddTransactionAsync(
            TransactionType.Expense, 9000m, new DateOnly(2026, 11, 15), living, "11 月信用卡帳單");

        var content = await test.Builder.BuildMonthAsync(2026, 11, null, null);

        var consumption = await test.GetAsync(
            "/api/consumption?startDate=2026-11-01&endDate=2026-11-30&source=credit_card");
        Assert.Equal(
            consumption.GetProperty("summary").GetProperty("creditCardAmount").GetDecimal(),
            content.CreditCard.Total);
        Assert.Equal(6500m, content.CreditCard.Total);
        Assert.Equal(
            new[]
            {
                new PeriodSummaryCardAmount(second, "乙銀行", "2222", 5000m),
                new PeriodSummaryCardAmount(first, "甲銀行", "1111", 1500m),
            },
            content.CreditCard.Cards);
    }

    [Fact]
    public async Task BuildMonth_Installments_MatchInstallmentPageAndForecast()
    {
        await using var test = await TestContext.CreateAsync(new DateTime(2026, 11, 30, 15, 50, 0, DateTimeKind.Utc));
        var card = await test.AddCardAsync("甲銀行", "1111");
        await test.AddInstallmentAsync(
            card, 600m, new DateOnly(2026, 10, 5),
            (new DateOnly(2026, 11, 15), 100.5m, true),
            (new DateOnly(2026, 11, 30), 200m, false),
            (new DateOnly(2026, 12, 15), 300m, false),
            (new DateOnly(2026, 12, 20), 40m, true),
            (new DateOnly(2027, 1, 15), 50m, false));

        var content = await test.Builder.BuildMonthAsync(2026, 11, null, null);

        var page = await InstallmentEndpoints.ListInstallmentsAsync(
            1, 20, null, null, null, null, test.Db, test.TimeZone);
        var forecast = await test.GetAsync("/api/reports/installment-forecast?months=2");
        Assert.Equal(page.Summary.DueAmount, content.Installments.Unpaid);
        Assert.Equal(
            forecast[1].GetProperty("totalAmount").GetDecimal(),
            content.Installments.NextMonthDue);
        Assert.Equal(new PeriodSummaryInstallments(300.5m, 100.5m, 200m, 300m), content.Installments);
    }

    [Fact]
    public async Task BuildMonth_Investment_SumsOnlyPeriodLedgerResults()
    {
        await using var test = await TestContext.CreateAsync();
        var stock = await test.AddStockAsync(shares: 5m, currentPrice: 130m);
        await test.AddStockTransactionAsync(stock, StockTransactionType.Buy, new DateOnly(2026, 1, 5), 20m, 100m);
        await test.AddStockTransactionAsync(stock, StockTransactionType.Sell, new DateOnly(2026, 10, 5), 5m, 110m);
        await test.AddStockTransactionAsync(stock, StockTransactionType.Sell, new DateOnly(2026, 11, 5), 5m, 120m, fee: 10m);
        await test.AddDividendAsync(stock, new DateOnly(2026, 11, 20), 80m, tax: 5m);
        await test.AddStockTransactionAsync(stock, StockTransactionType.Sell, new DateOnly(2026, 12, 5), 5m, 130m);

        var content = await test.Builder.BuildMonthAsync(2026, 11, null, null);

        var report = await ReportEndpoints.GetStockPerformanceAsync(
            new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30), test.Db, test.TimeZone);
        Assert.Equal(report.MonthlyPoints.Sum(point => point.RealizedGainLoss), content.Investment.RealizedGainLoss);
        Assert.Equal(report.MonthlyPoints.Sum(point => point.DividendIncome), content.Investment.DividendIncome);
        Assert.Equal(new PeriodSummaryInvestment(90m, 75m), content.Investment);
    }

    [Fact]
    public async Task BuildMonth_NetWorth_UsesStoredSnapshotValuesAndLocalDate()
    {
        await using var test = await TestContext.CreateAsync();
        var start = await test.AddSnapshotAsync(new DateTime(2026, 10, 31, 15, 0, 0, DateTimeKind.Utc), 1000m, 700m, 400m);
        var end = await test.AddSnapshotAsync(new DateTime(2026, 11, 27, 18, 0, 0, DateTimeKind.Utc), 1500m, 900m, 800m);
        await test.AddStockAsync(shares: 100m, currentPrice: 999m);

        var content = await test.Builder.BuildMonthAsync(2026, 11, start, end);

        Assert.Equal(
            new PeriodSummarySnapshotValue(
                end.Id, new DateOnly(2026, 11, 28), 1500m, NetWorthBasis.AssetsMinusLiabilities, 900m, 800m),
            content.NetWorth.End.Snapshot);
        Assert.Equal(new DateOnly(2026, 10, 31), content.NetWorth.Start.Snapshot!.SnapshotDate);
        Assert.Equal(new PeriodSummaryNetWorthAmounts(500m, 200m, 400m), content.NetWorth.Difference);
        Assert.Null(content.NetWorth.DifferenceUnavailableReason);
    }

    [Fact]
    public async Task BuildMonth_MissingSnapshots_AreUnavailableInsteadOfZero()
    {
        await using var test = await TestContext.CreateAsync();

        var content = await test.Builder.BuildMonthAsync(2026, 11, null, null);

        Assert.Null(content.NetWorth.Start.Snapshot);
        Assert.Equal(PeriodSummaryUnavailableReason.MissingStartSnapshot, content.NetWorth.Start.UnavailableReason);
        Assert.Null(content.NetWorth.End.Snapshot);
        Assert.Equal(PeriodSummaryUnavailableReason.MissingEndSnapshot, content.NetWorth.End.UnavailableReason);
        Assert.Null(content.NetWorth.Difference);
    }

    [Fact]
    public async Task BuildMonth_DifferentNetWorthBasis_HasNoDifference()
    {
        await using var test = await TestContext.CreateAsync();
        var start = await test.AddSnapshotAsync(
            new DateTime(2026, 10, 30, 4, 0, 0, DateTimeKind.Utc), 1000m, 700m, 300m, NetWorthBasis.AssetsOnly);
        var end = await test.AddSnapshotAsync(new DateTime(2026, 11, 30, 4, 0, 0, DateTimeKind.Utc), 900m, 700m, 300m);

        var content = await test.Builder.BuildMonthAsync(2026, 11, start, end);

        Assert.Null(content.NetWorth.Difference);
        Assert.Equal(
            PeriodSummaryUnavailableReason.IncompatibleNetWorthBasis,
            content.NetWorth.DifferenceUnavailableReason);
        Assert.Equal(NetWorthBasis.AssetsOnly, content.NetWorth.Start.Snapshot!.NetWorthBasis);
    }

    [Fact]
    public async Task FindSnapshots_RespectLocalPeriodBoundaries()
    {
        await using var test = await TestContext.CreateAsync();
        // 台北時間 11/1 00:00 為 UTC 10/31 16:00。
        var october = await test.AddSnapshotAsync(new DateTime(2026, 10, 31, 15, 59, 59, DateTimeKind.Utc), 1m, 1m, 0m);
        var november = await test.AddSnapshotAsync(new DateTime(2026, 10, 31, 16, 0, 0, DateTimeKind.Utc), 2m, 2m, 0m);
        var lateNovember = await test.AddSnapshotAsync(new DateTime(2026, 11, 30, 15, 59, 59, DateTimeKind.Utc), 3m, 3m, 0m);
        await test.AddSnapshotAsync(new DateTime(2026, 11, 30, 16, 0, 0, DateTimeKind.Utc), 4m, 4m, 0m);

        var opening = await test.Builder.FindOpeningSnapshotAsync(new DateOnly(2026, 11, 1));
        var closing = await test.Builder.FindClosingSnapshotAsync(new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30));
        var firstOpening = await test.Builder.FindOpeningSnapshotAsync(new DateOnly(2026, 10, 1));

        Assert.Equal(october.Id, opening!.Id);
        Assert.Equal(lateNovember.Id, closing!.Id);
        Assert.NotEqual(november.Id, closing.Id);
        Assert.Null(firstOpening);
    }

    [Fact]
    public async Task FindClosingSnapshot_DoesNotReachBeforeThePeriod()
    {
        await using var test = await TestContext.CreateAsync();
        await test.AddSnapshotAsync(new DateTime(2026, 10, 20, 4, 0, 0, DateTimeKind.Utc), 1m, 1m, 0m);

        var closing = await test.Builder.FindClosingSnapshotAsync(new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30));

        Assert.Null(closing);
    }

    [Fact]
    public async Task BuildYear_RequeriesFullYearAndMonthsSumToTotals()
    {
        await using var test = await TestContext.CreateAsync(new DateTime(2027, 1, 2, 4, 0, 0, DateTimeKind.Utc));
        var food = await test.AddCategoryAsync("餐飲");
        var salary = await test.AddCategoryAsync("薪資", CategoryType.Income);
        var card = await test.AddCardAsync("甲銀行", "1111");
        await test.AddTransactionAsync(TransactionType.Income, 100m, new DateOnly(2026, 1, 1), salary);
        await test.AddTransactionAsync(TransactionType.Expense, 40m, new DateOnly(2026, 11, 3), food);
        await test.AddTransactionAsync(TransactionType.Expense, 60m, new DateOnly(2026, 12, 31), food);
        await test.AddTransactionAsync(TransactionType.Expense, 5000m, new DateOnly(2025, 12, 31), food);
        await test.AddInstallmentAsync(
            card, 900m, new DateOnly(2026, 3, 1),
            (new DateOnly(2026, 4, 1), 300m, true),
            (new DateOnly(2026, 5, 1), 300m, false),
            (new DateOnly(2027, 1, 1), 300m, false));
        var stock = await test.AddStockAsync(shares: 5m, currentPrice: 130m);
        await test.AddStockTransactionAsync(stock, StockTransactionType.Buy, new DateOnly(2026, 1, 5), 10m, 100m);
        await test.AddStockTransactionAsync(stock, StockTransactionType.Sell, new DateOnly(2026, 6, 5), 5m, 120m);
        await test.AddDividendAsync(stock, new DateOnly(2026, 8, 20), 50m);
        var start = await test.AddSnapshotAsync(new DateTime(2025, 12, 31, 4, 0, 0, DateTimeKind.Utc), 1000m, 600m, 400m);
        var end = await test.AddSnapshotAsync(new DateTime(2026, 12, 31, 4, 0, 0, DateTimeKind.Utc), 1300m, 700m, 600m);
        // 11 月月報已存在後才補登的帳目，年報仍須計入。
        await test.AddMonthlyReportAsync(2026, 11, 0m, 40m);
        await test.AddTransactionAsync(TransactionType.Expense, 7m, new DateOnly(2026, 11, 4), food);

        var content = await test.Builder.BuildYearAsync(2026, start, end);

        var annual = content.Annual!;
        Assert.Equal(Enumerable.Range(1, 12), annual.Months.Select(month => month.Month));
        Assert.Equal(new PeriodSummaryIncomeExpense(100m, 107m, -7m), content.IncomeExpense);
        Assert.Equal(content.IncomeExpense.Income, annual.Months.Sum(month => month.Income));
        Assert.Equal(content.IncomeExpense.Expense, annual.Months.Sum(month => month.Expense));
        Assert.Equal(47m, annual.Months[10].Expense);
        Assert.Null(content.DifferenceFromPreviousMonth);
        var category = Assert.Single(content.TopCategories);
        Assert.Equal(107m, category.Amount);
        Assert.Null(category.PreviousMonthAmount);
        Assert.Equal(900m, content.CreditCard.Total);
        Assert.Equal(new PeriodSummaryInstallments(600m, 300m, 300m, null), content.Installments);
        Assert.Equal(new PeriodSummaryInvestment(100m, 50m), content.Investment);
        var performance = await ReportEndpoints.GetStockPerformanceAsync(
            new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31), test.Db, test.TimeZone);
        Assert.Equal(performance.Twr, annual.Twr);
        Assert.Equal(performance.Xirr, annual.Xirr);
        Assert.NotEqual(StockPerformanceUnavailableReason.None, annual.Twr.UnavailableReason);
        Assert.Equal(new PeriodSummaryNetWorthAmounts(300m, 100m, 200m), content.NetWorth.Difference);
        Assert.Null(annual.MonthlyReportDifference);
    }

    [Theory]
    [InlineData(12, 1200, 1)]
    [InlineData(11, 1200, null)]
    [InlineData(12, 0, null)]
    public async Task BuildYear_MonthlyReportDifference_RequiresAllMonthsAndMismatch(
        int reportCount,
        int gap,
        int? expectsDifference)
    {
        await using var test = await TestContext.CreateAsync(new DateTime(2027, 1, 2, 4, 0, 0, DateTimeKind.Utc));
        var food = await test.AddCategoryAsync("餐飲");
        for (var month = 1; month <= 12; month++)
            await test.AddTransactionAsync(TransactionType.Expense, 100m, new DateOnly(2026, month, 1), food);
        await test.AddTransactionAsync(TransactionType.Expense, gap == 0 ? 0.00m : gap, new DateOnly(2026, 12, 2), food);
        for (var month = 1; month <= reportCount; month++)
            await test.AddMonthlyReportAsync(2026, month, 0m, 100m);

        var content = await test.Builder.BuildYearAsync(2026, null, null);

        Assert.Equal(
            expectsDifference.HasValue ? new PeriodSummaryMonthlyReportDifference(0m, gap) : null,
            content.Annual!.MonthlyReportDifference);
    }

    /// <summary>持有隔離的 SQLite、可控時間與映射既有報表端點的測試 app。</summary>
    private sealed class TestContext : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly WebApplication _app;

        public required AppDbContext Db { get; init; }
        public required TimeZoneService TimeZone { get; init; }
        public required PeriodSummaryContentBuilder Builder { get; init; }

        /// <summary>只供 <see cref="CreateAsync"/> 使用；保留連線與 app 的擁有權以便一併釋放。</summary>
        private TestContext(SqliteConnection connection, WebApplication app)
        {
            _connection = connection;
            _app = app;
        }

        /// <summary>預設時間落在 2026-12-31 台北時間，讓測試期間皆已結束。</summary>
        public static async Task<TestContext> CreateAsync(DateTime? utcNow = null)
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var db = new AppDbContext(
                new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
            await db.Database.EnsureCreatedAsync();
            var timeZone = new TimeZoneService(
                Microsoft.Extensions.Options.Options.Create(new TimeZoneOptions { Default = "Asia/Taipei" }),
                new FixedTimeProvider(utcNow ?? new DateTime(2026, 12, 31, 4, 0, 0, DateTimeKind.Utc)));

            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Services.AddDbContext<AppDbContext>(options => options.UseSqlite(connection));
            builder.Services.AddSingleton(timeZone);
            builder.Services.AddScoped<ConsumptionQueryService>();
            builder.Services.ConfigureHttpJsonOptions(options =>
                options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
            var app = builder.Build();
            app.MapReportEndpoints();
            app.MapConsumptionEndpoints();
            await app.StartAsync();

            return new TestContext(connection, app)
            {
                Db = db,
                TimeZone = timeZone,
                Builder = new PeriodSummaryContentBuilder(db, timeZone, new ConsumptionQueryService(db, timeZone)),
            };
        }

        /// <summary>呼叫既有報表 API 取得期望值。</summary>
        public async Task<JsonElement> GetAsync(string url)
        {
            var response = await _app.GetTestClient().GetAsync(url);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return json.RootElement.Clone();
        }

        /// <summary>建立測試分類。</summary>
        public async Task<int> AddCategoryAsync(
            string name,
            CategoryType type = CategoryType.Expense,
            string? systemCode = null)
        {
            var category = new Category { Name = name, Type = type, SystemCode = systemCode };
            Db.Categories.Add(category);
            await Db.SaveChangesAsync();
            return category.Id;
        }

        /// <summary>建立普通帳目。</summary>
        public async Task AddTransactionAsync(
            TransactionType type,
            decimal amount,
            DateOnly date,
            int categoryId,
            string? description = null)
        {
            Db.Transactions.Add(new Transaction
            {
                Type = type,
                Amount = amount,
                Date = date,
                CategoryId = categoryId,
                Description = description,
            });
            await Db.SaveChangesAsync();
        }

        /// <summary>建立信用卡主檔。</summary>
        public async Task<int> AddCardAsync(string bankName, string lastFourDigits)
        {
            var card = new CreditCard { BankName = bankName, LastFourDigits = lastFourDigits };
            Db.CreditCards.Add(card);
            await Db.SaveChangesAsync();
            return card.Id;
        }

        /// <summary>建立刷卡紀錄與指定的付款時程。</summary>
        public async Task AddInstallmentAsync(
            int cardId,
            decimal total,
            DateOnly purchaseDate,
            params (DateOnly DueDate, decimal Amount, bool IsPaid)[] payments)
        {
            Db.Installments.Add(new Installment
            {
                CardId = cardId,
                TotalAmount = total,
                Periods = payments.Length,
                PurchaseDate = purchaseDate,
                Payments = payments.Select((payment, index) => new InstallmentPayment
                {
                    Period = index + 1,
                    Amount = payment.Amount,
                    DueDate = payment.DueDate,
                    IsPaid = payment.IsPaid,
                }).ToList(),
            });
            await Db.SaveChangesAsync();
        }

        /// <summary>建立持股主檔。</summary>
        public async Task<int> AddStockAsync(decimal shares, decimal currentPrice)
        {
            var stock = new Stock
            {
                Name = "測試標的",
                Symbol = "2330",
                Market = StockMarket.Twse,
                Shares = shares,
                BuyPrice = 100m,
                CurrentPrice = currentPrice,
            };
            Db.Stocks.Add(stock);
            await Db.SaveChangesAsync();
            return stock.Id;
        }

        /// <summary>建立買賣台帳。</summary>
        public async Task AddStockTransactionAsync(
            int stockId,
            StockTransactionType type,
            DateOnly tradeDate,
            decimal shares,
            decimal price,
            decimal fee = 0m)
        {
            Db.StockTransactions.Add(new StockTransaction
            {
                StockId = stockId,
                Type = type,
                TradeDate = tradeDate,
                Sequence = 1,
                Shares = shares,
                Price = price,
                Fee = fee,
            });
            await Db.SaveChangesAsync();
        }

        /// <summary>建立現金股息台帳。</summary>
        public async Task AddDividendAsync(int stockId, DateOnly tradeDate, decimal cash, decimal tax = 0m)
        {
            Db.StockTransactions.Add(new StockTransaction
            {
                StockId = stockId,
                Type = StockTransactionType.Dividend,
                TradeDate = tradeDate,
                Sequence = 1,
                CashAmount = cash,
                Tax = tax,
            });
            await Db.SaveChangesAsync();
        }

        /// <summary>建立保存固定數值的快照。</summary>
        public async Task<SnapshotBatch> AddSnapshotAsync(
            DateTime snapshotUtc,
            decimal netWorth,
            decimal bank,
            decimal stock,
            NetWorthBasis basis = NetWorthBasis.AssetsMinusLiabilities)
        {
            var snapshot = new SnapshotBatch
            {
                Name = "fixture",
                SnapshotDate = snapshotUtc,
                TotalNetWorth = netWorth,
                TotalBankBalance = bank,
                TotalStockValue = stock,
                NetWorthBasis = basis,
            };
            Db.SnapshotBatches.Add(snapshot);
            await Db.SaveChangesAsync();
            return snapshot;
        }

        /// <summary>建立只關心收支總額的已保存月報。</summary>
        public async Task AddMonthlyReportAsync(int year, int month, decimal income, decimal expense)
        {
            var content = new PeriodSummaryContent
            {
                IncomeExpense = new PeriodSummaryIncomeExpense(income, expense, income - expense),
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

        /// <summary>釋放測試 app、DbContext 與記憶體資料庫。</summary>
        public async ValueTask DisposeAsync()
        {
            await _app.DisposeAsync();
            await Db.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }

    /// <summary>提供固定 UTC 時間，讓期間與分期頁判斷不受執行日期影響。</summary>
    private sealed class FixedTimeProvider(DateTime utcNow) : TimeProvider
    {
        /// <summary>回傳測試指定的 UTC instant。</summary>
        public override DateTimeOffset GetUtcNow() => new(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc));
    }
}
