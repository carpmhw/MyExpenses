using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MyExpenses.Api.Data;
using MyExpenses.Api.Endpoints;
using MyExpenses.Api.Models;
using MyExpenses.Api.Options;
using MyExpenses.Api.Services;
using Xunit;

namespace MyExpenses.Api.Tests.Endpoints;

public sealed class DashboardSummaryApiContractTests
{
    /// <summary>驗證 Dashboard 缺少必要外幣匯率時回傳 HTTP 503 Problem Details。</summary>
    [Fact]
    public async Task GetDashboardSummary_MissingForeignRateReturnsServiceUnavailable()
    {
        await using var app = await CreateAppAsync();
        using (var scope = app.App.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var account = new BankAccount
            {
                BankName = "美元銀行",
                AccountNumber = "USD01",
                AccountType = "活期",
                CurrencyCode = "USD",
            };
            db.BankAccounts.Add(account);
            await db.SaveChangesAsync();
            db.Withdrawals.Add(new Withdrawal
            {
                BankAccountId = account.Id,
                Amount = 310m,
                Date = new DateOnly(2026, 6, 5),
            });
            await db.SaveChangesAsync();
        }

        var response = await app.App.GetTestClient()
            .GetAsync("/api/reports/dashboard-summary?year=2026&month=6");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Contains("缺少 USD 匯率", body.RootElement.GetProperty("detail").GetString());
    }

    /// <summary>
    /// 驗證 ATM 10,000、網路匯款 15,000、一般支出 6,000 時可支配餘額為 4,000；前期比較與最新五筆近期提款
    /// 同樣只計 ATM（含未同步歷史），匯款與差額不增加消費。
    /// </summary>
    [Fact]
    public async Task GetDashboardSummary_CountsOnlyAtmWithdrawals()
    {
        await using var app = await CreateAppAsync();
        using (var scope = app.App.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var account = new BankAccount { BankName = "銀行", AccountNumber = "12345", AccountType = "活期" };
            var card = new CreditCard { BankName = "卡", LastFourDigits = "1234", StatementDay = 1, DueDay = 15 };
            var category = new Category { Name = "餐飲", Type = CategoryType.Expense };
            db.AddRange(account, card, category);
            await db.SaveChangesAsync();
            for (var day = 1; day <= 5; day++)
            {
                db.Withdrawals.Add(new Withdrawal
                {
                    BankAccountId = account.Id,
                    Amount = 2000m,
                    Date = new DateOnly(2026, 6, day),
                    BalanceApplied = day > 2,
                    AppliedCurrencyCode = day > 2 ? "TWD" : null,
                });
            }
            db.Withdrawals.AddRange(
                Transfer(account.Id, card.Id, 15000m, new DateOnly(2026, 6, 20), -90m),
                new Withdrawal { BankAccountId = account.Id, Amount = 1000m, Date = new DateOnly(2026, 5, 3) },
                Transfer(account.Id, card.Id, 9000m, new DateOnly(2026, 5, 20), 15m));
            db.Transactions.AddRange(
                new Transaction { Type = TransactionType.Expense, Amount = 6000m, Date = new DateOnly(2026, 6, 8), CategoryId = category.Id },
                new Transaction { Type = TransactionType.Expense, Amount = 400m, Date = new DateOnly(2026, 5, 8), CategoryId = category.Id });
            await db.SaveChangesAsync();
        }
        var client = app.App.GetTestClient();

        using var summary = JsonDocument.Parse(await (await client
            .GetAsync("/api/reports/dashboard-summary?year=2026&month=6")).Content.ReadAsStringAsync());
        using var recent = JsonDocument.Parse(await (await client
            .GetAsync("/api/withdrawals?startDate=2026-06-01&endDate=2026-06-30&kind=Atm&page=1&pageSize=5")).Content.ReadAsStringAsync());

        Assert.Equal(10000m, summary.RootElement.GetProperty("totalWithdrawals").GetDecimal());
        Assert.Equal(5, summary.RootElement.GetProperty("withdrawalCount").GetInt32());
        Assert.Equal(4000m, summary.RootElement.GetProperty("disposableBalance").GetDecimal());
        Assert.Equal(600m, summary.RootElement.GetProperty("previousDisposableBalance").GetDecimal());
        var items = recent.RootElement.GetProperty("items");
        Assert.Equal(5, items.GetArrayLength());
        Assert.All(items.EnumerateArray(), item => Assert.Equal("Atm", item.GetProperty("kind").GetString()));
        Assert.Equal(10000m, recent.RootElement.GetProperty("summary").GetProperty("totalAmount").GetDecimal());
    }

    /// <summary>建立已結清的網路匯款測試資料。</summary>
    private static Withdrawal Transfer(int accountId, int cardId, decimal amount, DateOnly date, decimal difference)
        => new()
        {
            BankAccountId = accountId,
            Amount = amount,
            Date = date,
            Kind = WithdrawalKind.CardTransfer,
            BalanceApplied = true,
            AppliedCurrencyCode = "TWD",
            CardId = cardId,
            DueMonth = date.ToString("yyyy-MM"),
            SelectedTotal = amount - difference,
            Difference = difference,
        };

    /// <summary>建立 SQLite、固定缺率服務與 Dashboard endpoint 的最小測試 host。</summary>
    private static async Task<TestApp> CreateAppAsync()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Development,
        });
        builder.WebHost.UseTestServer();
        builder.Services.AddDbContext<AppDbContext>(options => options.UseSqlite(connection));
        builder.Services.AddSingleton(new TimeZoneService(Microsoft.Extensions.Options.Options.Create(new TimeZoneOptions
        {
            Default = "Asia/Taipei",
        })));
        builder.Services.AddSingleton<IExchangeRateService>(new MissingUsdExchangeRateService());
        builder.Services.AddScoped<WithdrawalCommandService>();
        builder.Services.ConfigureHttpJsonOptions(options =>
            options.SerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));
        var app = builder.Build();
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Database.EnsureCreatedAsync();
        }
        app.MapReportEndpoints();
        app.MapWithdrawalEndpoints();
        await app.StartAsync();
        return new TestApp(app, connection);
    }

    /// <summary>封裝測試 host 與 SQLite 連線的非同步釋放。</summary>
    private sealed record TestApp(WebApplication App, SqliteConnection Connection) : IAsyncDisposable
    {
        /// <summary>釋放測試 host 與 SQLite 連線。</summary>
        public async ValueTask DisposeAsync()
        {
            await App.DisposeAsync();
            await Connection.DisposeAsync();
        }
    }

    /// <summary>回傳只有 TWD identity 的固定匯率服務。</summary>
    private sealed class MissingUsdExchangeRateService : IExchangeRateService
    {
        /// <summary>回傳不含 USD 的固定匯率 snapshot。</summary>
        public Task<ExchangeRateSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new ExchangeRateSnapshot(
                CurrencyPolicy.BaseCurrencyCode,
                new Dictionary<string, decimal>
                {
                    [CurrencyPolicy.BaseCurrencyCode] = 1m,
                },
                new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc),
                false));

        /// <summary>缺少 USD 匯率時只允許 TWD identity 換算。</summary>
        public decimal? ConvertToBase(decimal amount, string currencyCode, ExchangeRateSnapshot snapshot)
            => currencyCode == CurrencyPolicy.BaseCurrencyCode ? amount : null;

        /// <summary>回傳固定匯率服務是否能完成 TWD identity 換算。</summary>
        public bool TryConvertToBase(
            decimal amount,
            string currencyCode,
            ExchangeRateSnapshot snapshot,
            out decimal convertedAmount)
        {
            var converted = ConvertToBase(amount, currencyCode, snapshot);
            convertedAmount = converted.GetValueOrDefault();
            return converted.HasValue;
        }
    }
}
