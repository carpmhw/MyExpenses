using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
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

/// <summary>刷卡分類的寫入、讀取、冪等與專用維護路由契約。</summary>
public class InstallmentCategoryContractTests
{
    /// <summary>驗證省略分類（或明確 null）的刷卡維持未分類，冪等摘要沿用加入分類前的格式。</summary>
    [Fact]
    public async Task PostInstallment_OmittedCategoryStaysUncategorizedAndKeepsLegacyHash()
    {
        await using var app = await CreateAppAsync();
        var key = Guid.NewGuid().ToString();
        var request = new { cardId = app.CardId, totalAmount = 300m, periods = 1, purchaseDate = "2026-09-05", description = "未分類" };

        var response = await app.PostInstallmentAsync(key, request);
        var replay = await app.PostInstallmentAsync(key, new { cardId = app.CardId, totalAmount = 300m, periods = 1, purchaseDate = "2026-09-05", description = "未分類", categoryId = (int?)null });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(JsonValueKind.Null, body.RootElement.GetProperty("categoryId").ValueKind);
        Assert.Equal(JsonValueKind.Null, body.RootElement.GetProperty("categoryName").ValueKind);
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.Equal("true", replay.Headers.GetValues("X-Idempotent-Replay").Single());
        var legacyHash = IdempotencyRequestHasher.Compute(new
        {
            transactionId = (int?)null,
            cardId = (int?)app.CardId,
            totalAmount = 300m,
            periods = 1,
            purchaseDate = "2026-09-05",
            description = "未分類",
        });
        Assert.Equal(legacyHash, await app.ReadReceiptHashAsync(key));
        Assert.Null((await app.ReadInstallmentAsync()).CategoryId);
    }

    /// <summary>驗證加入分類前建立的收據，以原封包重試仍可回放原結果，不另建刷卡。</summary>
    [Fact]
    public async Task PostInstallment_LegacyReceiptWithoutCategoryStillReplays()
    {
        await using var app = await CreateAppAsync();
        var key = Guid.NewGuid().ToString();
        var installmentId = await app.SeedLegacyReceiptAsync(key);

        var replay = await app.PostInstallmentAsync(key, new { cardId = app.CardId, totalAmount = 450m, periods = 3, purchaseDate = "2026-08-01", description = "舊收據" });

        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.Equal("true", replay.Headers.GetValues("X-Idempotent-Replay").Single());
        using var body = JsonDocument.Parse(await replay.Content.ReadAsStringAsync());
        Assert.Equal(installmentId, body.RootElement.GetProperty("id").GetInt32());
        Assert.Equal(1, await app.CountAsync<Installment>());
    }

    /// <summary>驗證指定支出類別會保存並在建立、明細與列表回傳；同鍵改類別回衝突，同鍵同類別回放。</summary>
    [Fact]
    public async Task PostInstallment_StoresExpenseCategoryAndRejectsChangedCategoryForSameKey()
    {
        await using var app = await CreateAppAsync();
        var key = Guid.NewGuid().ToString();
        var request = new { cardId = app.CardId, totalAmount = 500m, periods = 2, purchaseDate = "2026-09-05", description = "晚餐", categoryId = app.MealId };

        var created = await app.PostInstallmentAsync(key, request);
        var replay = await app.PostInstallmentAsync(key, request);
        var changed = await app.PostInstallmentAsync(key, request with { categoryId = app.OtherExpenseId });

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var body = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        Assert.Equal(app.MealId, body.RootElement.GetProperty("categoryId").GetInt32());
        Assert.Equal("飲食", body.RootElement.GetProperty("categoryName").GetString());
        Assert.Equal("true", replay.Headers.GetValues("X-Idempotent-Replay").Single());
        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
        Assert.Equal(1, await app.CountAsync<Installment>());

        var id = body.RootElement.GetProperty("id").GetInt32();
        using var detail = JsonDocument.Parse(await app.Client.GetStringAsync($"/api/installments/{id}"));
        Assert.Equal(app.MealId, detail.RootElement.GetProperty("categoryId").GetInt32());
        Assert.Equal("飲食", detail.RootElement.GetProperty("category").GetProperty("name").GetString());
        Assert.Equal("飲食", detail.RootElement.GetProperty("categoryName").GetString());
        using var list = JsonDocument.Parse(await app.Client.GetStringAsync("/api/installments"));
        Assert.Equal(app.MealId, list.RootElement.GetProperty("items")[0].GetProperty("categoryId").GetInt32());
        Assert.Equal("飲食", list.RootElement.GetProperty("items")[0].GetProperty("categoryName").GetString());
    }

    /// <summary>驗證收入或不存在的類別回 400，且不建立刷卡、期款或收據。</summary>
    [Theory]
    [InlineData("income")]
    [InlineData("missing")]
    public async Task PostInstallment_RejectsInvalidCategoryWithoutWriting(string kind)
    {
        await using var app = await CreateAppAsync();
        var categoryId = kind == "income" ? app.IncomeId : 9999;

        var response = await app.PostInstallmentAsync(Guid.NewGuid().ToString(), new { cardId = app.CardId, totalAmount = 500m, periods = 1, purchaseDate = "2026-09-05", description = "非法分類", categoryId });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, await app.CountAsync<Installment>());
        Assert.Equal(0, await app.CountAsync<InstallmentPayment>());
        Assert.Equal(0, await app.CountAsync<IdempotencyRecord>());
    }

    /// <summary>驗證一般更新省略分類保留原值、指定合法類別才變更，非法類別回 400 且不改動時程。</summary>
    [Fact]
    public async Task PutInstallment_KeepsCategoryWhenOmittedAndValidatesExplicitCategory()
    {
        await using var app = await CreateAppAsync();
        var created = await app.PostInstallmentAsync(Guid.NewGuid().ToString(), new { cardId = app.CardId, totalAmount = 500m, periods = 2, purchaseDate = "2026-09-05", description = "原始", categoryId = app.MealId });
        using var body = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var id = body.RootElement.GetProperty("id").GetInt32();

        var omitted = await app.Client.PutAsJsonAsync($"/api/installments/{id}", new { cardId = app.CardId, totalAmount = 600m, periods = 2, purchaseDate = "2026-09-05", description = "更新描述" });
        Assert.Equal(HttpStatusCode.OK, omitted.StatusCode);
        Assert.Equal(app.MealId, (await app.ReadInstallmentAsync()).CategoryId);

        var invalid = await app.Client.PutAsJsonAsync($"/api/installments/{id}", new { cardId = app.CardId, totalAmount = 700m, periods = 3, purchaseDate = "2026-09-05", description = "不應保存", categoryId = app.IncomeId });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var unchanged = await app.ReadInstallmentAsync();
        Assert.Equal((600m, 2, "更新描述", (int?)app.MealId), (unchanged.TotalAmount, unchanged.Periods, unchanged.Description, unchanged.CategoryId));

        var changed = await app.Client.PutAsJsonAsync($"/api/installments/{id}", new { cardId = app.CardId, totalAmount = 600m, periods = 2, purchaseDate = "2026-09-05", description = "更新描述", categoryId = app.OtherExpenseId });
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.Equal(app.OtherExpenseId, (await app.ReadInstallmentAsync()).CategoryId);
    }

    /// <summary>
    /// 驗證瀏覽器 owner 可補填與清除已繳、匯款關聯、超限歷史且有舊普通交易的刷卡分類；
    /// 只改分類，金額、全部期款、匯款關聯與舊交易逐欄不變。
    /// </summary>
    [Fact]
    public async Task PutCategory_OwnerSetsAndClearsOnlyCategoryOnProtectedHistory()
    {
        await using var app = await CreateAppAsync();
        var seeded = await app.SeedProtectedHistoryAsync();
        var before = await app.ReadProtectedStateAsync(seeded.InstallmentId, seeded.TransactionId);

        var set = await app.Client.PutAsJsonAsync($"/api/installments/{seeded.InstallmentId}/category", new { categoryId = app.MealId });
        Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        using (var body = JsonDocument.Parse(await set.Content.ReadAsStringAsync()))
        {
            Assert.Equal(app.MealId, body.RootElement.GetProperty("categoryId").GetInt32());
            Assert.Equal("飲食", body.RootElement.GetProperty("categoryName").GetString());
            Assert.Equal(72, body.RootElement.GetProperty("payments").GetArrayLength());
        }
        Assert.Equal(before, await app.ReadProtectedStateAsync(seeded.InstallmentId, seeded.TransactionId));
        Assert.Equal(app.MealId, (await app.ReadInstallmentAsync()).CategoryId);
        using var categorized = JsonDocument.Parse(await app.Client.GetStringAsync("/api/installments"));
        Assert.Equal("飲食", categorized.RootElement.GetProperty("items")[0].GetProperty("categoryName").GetString());

        var clear = await app.Client.PutAsJsonAsync($"/api/installments/{seeded.InstallmentId}/category", new { categoryId = (int?)null });
        Assert.Equal(HttpStatusCode.OK, clear.StatusCode);
        Assert.Null((await app.ReadInstallmentAsync()).CategoryId);
        using var cleared = JsonDocument.Parse(await app.Client.GetStringAsync("/api/installments"));
        Assert.Equal(JsonValueKind.Null, cleared.RootElement.GetProperty("items")[0].GetProperty("categoryName").ValueKind);
        Assert.Equal(before, await app.ReadProtectedStateAsync(seeded.InstallmentId, seeded.TransactionId));
    }

    /// <summary>驗證 API token 即使具備全部交易權限也不能使用分類專用路由，資料不變。</summary>
    [Fact]
    public async Task PutCategory_RejectsApiTokenEvenWithAllTransactionScopes()
    {
        await using var app = await CreateAppAsync(ApiTokenScopes.TransactionsRead, ApiTokenScopes.TransactionsWrite, ApiTokenScopes.TransactionsDelete);
        var created = await app.PostInstallmentAsync(Guid.NewGuid().ToString(), new { cardId = app.CardId, totalAmount = 100m, periods = 1, purchaseDate = "2026-09-05", description = "token" });
        using var body = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var id = body.RootElement.GetProperty("id").GetInt32();

        var response = await app.CreateTokenClient().PutAsJsonAsync($"/api/installments/{id}/category", new { categoryId = app.MealId });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Null((await app.ReadInstallmentAsync()).CategoryId);
    }

    /// <summary>驗證分類欄位必須出現且為整數或 null；非法類別回 400、不存在的刷卡回 404，皆不改動分類。</summary>
    [Theory]
    [InlineData("{}", HttpStatusCode.BadRequest)]
    [InlineData("""{"categoryId":"1"}""", HttpStatusCode.BadRequest)]
    [InlineData("""{"categoryId":1.5}""", HttpStatusCode.BadRequest)]
    [InlineData("""{"categoryId":9999}""", HttpStatusCode.BadRequest)]
    [InlineData("income", HttpStatusCode.BadRequest)]
    [InlineData("missing-installment", HttpStatusCode.NotFound)]
    public async Task PutCategory_RejectsMissingFieldInvalidCategoryAndUnknownInstallment(string payload, HttpStatusCode expected)
    {
        await using var app = await CreateAppAsync();
        var created = await app.PostInstallmentAsync(Guid.NewGuid().ToString(), new { cardId = app.CardId, totalAmount = 100m, periods = 1, purchaseDate = "2026-09-05", description = "驗證", categoryId = app.MealId });
        using var body = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var id = payload == "missing-installment" ? 9999 : body.RootElement.GetProperty("id").GetInt32();
        var json = payload switch
        {
            "income" => $$"""{"categoryId":{{app.IncomeId}}}""",
            "missing-installment" => $$"""{"categoryId":{{app.OtherExpenseId}}}""",
            _ => payload,
        };

        var response = await app.Client.PutAsync($"/api/installments/{id}/category", new StringContent(json, System.Text.Encoding.UTF8, "application/json"));

        Assert.Equal(expected, response.StatusCode);
        Assert.Equal(app.MealId, (await app.ReadInstallmentAsync()).CategoryId);
    }

    /// <summary>建立含 API token 驗證、刷卡路由與支出／收入類別的隔離測試 host。</summary>
    private static async Task<TestApp> CreateAppAsync(params string[] tokenScopes)
    {
        var connectionString = $"Data Source=installment-category-{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Development });
        builder.WebHost.UseTestServer();
        builder.Services.AddDbContext<AppDbContext>(options => options.UseSqlite(connectionString));
        builder.Services.Configure<TimeZoneOptions>(options => options.Default = "Asia/Taipei");
        builder.Services.AddSingleton<TimeZoneService>();
        builder.Services.AddScoped<InstallmentCommandService>();
        builder.Services.AddScoped<WithdrawalCommandService>();
        builder.Services.ConfigureHttpJsonOptions(options =>
        {
            options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
            options.SerializerOptions.ReferenceHandler = ReferenceHandler.IgnoreCycles;
        });
        var app = builder.Build();
        app.UseMiddleware<ApiTokenAuthMiddleware>();
        app.UseMiddleware<ApiTokenScopeMiddleware>();
        app.MapInstallmentEndpoints();
        app.MapWithdrawalEndpoints();

        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Database.EnsureCreatedAsync();
            var meal = new Category { Name = "飲食", Type = CategoryType.Expense, SystemCode = "meal" };
            var other = new Category { Name = "其他", Type = CategoryType.Expense, SystemCode = "other-expense" };
            var income = new Category { Name = "薪資", Type = CategoryType.Income, SystemCode = "salary" };
            var card = new CreditCard { BankName = "測試銀行", LastFourDigits = "1234", StatementDay = 15, DueDay = 23 };
            var account = new BankAccount { BankName = "銀行", AccountNumber = "12345", AccountType = "活期", Balance = 100000m };
            var user = new User { Email = "owner@example.com", DisplayName = "Owner", PasswordHash = "not-used" };
            db.AddRange(meal, other, income, card, account, user);
            await db.SaveChangesAsync();
            var tokenValue = "oc_" + Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
            db.ApiTokens.Add(new ApiToken
            {
                UserId = user.Id,
                Name = "category test",
                TokenHash = BCrypt.Net.BCrypt.HashPassword(tokenValue),
                Prefix = tokenValue[..12],
                Scopes = JsonSerializer.Serialize(tokenScopes),
                CreatedAt = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
            await app.StartAsync();
            return new TestApp(app, connection, tokenValue, meal.Id, other.Id, income.Id, card.Id, account.Id);
        }
    }

    /// <summary>保存測試 host 與參考資料識別碼；無 Authorization 標頭的請求代表瀏覽器 owner。</summary>
    private sealed record TestApp(
        WebApplication App,
        SqliteConnection Connection,
        string TokenValue,
        int MealId,
        int OtherExpenseId,
        int IncomeId,
        int CardId,
        int BankAccountId) : IAsyncDisposable
    {
        /// <summary>瀏覽器 owner 使用的 HTTP client。</summary>
        public HttpClient Client { get; } = App.GetTestClient();

        /// <summary>建立帶 API token 的 HTTP client。</summary>
        public HttpClient CreateTokenClient()
        {
            var client = App.GetTestClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TokenValue);
            return client;
        }

        /// <summary>以指定冪等鍵送出刷卡建立請求。</summary>
        public async Task<HttpResponseMessage> PostInstallmentAsync<T>(string key, T payload)
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, "/api/installments") { Content = JsonContent.Create(payload) };
            message.Headers.Add("Idempotency-Key", key);
            return await Client.SendAsync(message);
        }

        /// <summary>讀取唯一一筆刷卡的目前欄位。</summary>
        public async Task<Installment> ReadInstallmentAsync()
        {
            await using var scope = App.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Installments.AsNoTracking().SingleAsync();
        }

        /// <summary>計算指定實體的資料筆數。</summary>
        public async Task<int> CountAsync<TEntity>() where TEntity : class
        {
            await using var scope = App.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Set<TEntity>().CountAsync();
        }

        /// <summary>讀取指定冪等鍵保存的請求摘要。</summary>
        public async Task<string> ReadReceiptHashAsync(string key)
        {
            await using var scope = App.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            return (await db.IdempotencyRecords.SingleAsync(item => item.Key == key)).RequestHash;
        }

        /// <summary>模擬加入分類前建立的刷卡與收據，摘要依當時的規範化欄位計算。</summary>
        public async Task<int> SeedLegacyReceiptAsync(string key)
        {
            await using var scope = App.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var installment = new Installment { CardId = CardId, TotalAmount = 450m, Periods = 3, PerPeriod = 150m, PurchaseDate = new DateOnly(2026, 8, 1), Description = "舊收據" };
            db.Installments.Add(installment);
            await db.SaveChangesAsync();
            db.IdempotencyRecords.Add(new IdempotencyRecord
            {
                Key = key,
                Operation = "standalone-installment",
                RequestHash = IdempotencyRequestHasher.Compute(new
                {
                    transactionId = (int?)null,
                    cardId = (int?)CardId,
                    totalAmount = 450m,
                    periods = 3,
                    purchaseDate = "2026-08-01",
                    description = "舊收據",
                }),
                InstallmentId = installment.Id,
                CreatedAt = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
            return installment.Id;
        }

        /// <summary>
        /// 建立受保護的歷史刷卡：72 期（超過現行 60 期上限）、首期已繳且由匯款結清、第二期手動已繳，
        /// 並關聯一筆舊普通交易。
        /// </summary>
        public async Task<(int InstallmentId, int TransactionId)> SeedProtectedHistoryAsync()
        {
            await using var scope = App.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var transaction = new Transaction { Type = TransactionType.Expense, Amount = 7200m, Date = new DateOnly(2026, 1, 5), Description = "舊複合", CategoryId = OtherExpenseId };
            db.Transactions.Add(transaction);
            await db.SaveChangesAsync();
            var installment = new Installment { TransactionId = transaction.Id, CardId = CardId, TotalAmount = 7200m, Periods = 72, PerPeriod = 100m, PurchaseDate = new DateOnly(2026, 1, 5), Description = "歷史超限" };
            db.Installments.Add(installment);
            await db.SaveChangesAsync();
            var payments = Enumerable.Range(1, 72).Select(period => new InstallmentPayment
            {
                InstallmentId = installment.Id,
                Period = period,
                Amount = 100m,
                DueDate = new DateOnly(2026, 2, 23).AddMonths(period - 1),
                IsPaid = period <= 2,
                PaidDate = period <= 2 ? new DateOnly(2026, 2, 20).AddMonths(period - 1) : null,
            }).ToList();
            db.InstallmentPayments.AddRange(payments);
            await db.SaveChangesAsync();
            var withdrawal = new Withdrawal
            {
                Amount = 100m,
                Date = new DateOnly(2026, 2, 20),
                BankAccountId = BankAccountId,
                Kind = WithdrawalKind.CardTransfer,
                CardId = CardId,
                DueMonth = "2026-02",
                SelectedTotal = 100m,
                Difference = 0m,
                BalanceApplied = true,
                AppliedCurrencyCode = "TWD",
            };
            db.Withdrawals.Add(withdrawal);
            await db.SaveChangesAsync();
            db.WithdrawalPayments.Add(new WithdrawalPayment { WithdrawalId = withdrawal.Id, InstallmentPaymentId = payments[0].Id, Amount = 100m });
            await db.SaveChangesAsync();
            return (installment.Id, transaction.Id);
        }

        /// <summary>序列化分類以外的分期欄位、全部期款、匯款關聯與舊交易，供分類變更前後逐欄比對。</summary>
        public async Task<string> ReadProtectedStateAsync(int installmentId, int transactionId)
        {
            await using var scope = App.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var installment = await db.Installments.AsNoTracking().SingleAsync(item => item.Id == installmentId);
            var payments = await db.InstallmentPayments.AsNoTracking().Where(item => item.InstallmentId == installmentId).OrderBy(item => item.Id)
                .Select(item => new { item.Id, item.Period, item.Amount, item.DueDate, item.IsPaid, item.PaidDate }).ToListAsync();
            var links = await db.WithdrawalPayments.AsNoTracking().OrderBy(item => item.Id)
                .Select(item => new { item.Id, item.WithdrawalId, item.InstallmentPaymentId, item.Amount }).ToListAsync();
            var withdrawals = await db.Withdrawals.AsNoTracking().OrderBy(item => item.Id).Select(item => new { item.Id, item.Amount, item.Date }).ToListAsync();
            var transaction = await db.Transactions.IgnoreQueryFilters().AsNoTracking().SingleAsync(item => item.Id == transactionId);
            return JsonSerializer.Serialize(new
            {
                installment = new { installment.TransactionId, installment.CardId, installment.TotalAmount, installment.Periods, installment.PerPeriod, installment.PurchaseDate, installment.Description, installment.CreatedAt },
                payments,
                links,
                withdrawals,
                transaction = new { transaction.Amount, transaction.Date, transaction.Description, transaction.CategoryId, transaction.DeletedAt },
            });
        }

        /// <summary>停止測試 host 並釋放共享記憶體資料庫連線。</summary>
        public async ValueTask DisposeAsync()
        {
            await App.StopAsync();
            await App.DisposeAsync();
            await Connection.DisposeAsync();
        }
    }
}
