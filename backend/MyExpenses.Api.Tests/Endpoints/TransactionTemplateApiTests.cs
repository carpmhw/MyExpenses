using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MyExpenses.Api.Data;
using MyExpenses.Api.Endpoints;
using MyExpenses.Api.Models;
using MyExpenses.Api.Services;
using Xunit;

namespace MyExpenses.Api.Tests.Endpoints;

public sealed class TransactionTemplateApiTests
{
    // 種子資料固定 ID：支出類別 1、收入類別 2、現金 1、卡片 1 與 2。
    private static readonly object ExpenseTemplate = new { name = "午餐", kind = "Expense", amount = 150.5m, categoryId = 1, paymentMethodId = 1, description = "午餐", notes = "便當" };

    [Theory]
    [InlineData(1, false, false)]
    [InlineData(2, false, false)]
    [InlineData(1, true, false)]
    [InlineData(1, false, true)]
    public async Task CategoryType_RejectsPostedReferencesButAllowsRename(int id, bool deleted, bool card)
    {
        await using var test = await CreateTestAsync();
        var client = OwnerClient(test.App);
        await using (var db = CreateDb(test.Connection))
        {
            if (card)
                db.Installments.Add(new Installment { CategoryId = id, CardId = 1, Periods = 1, TotalAmount = 100, PerPeriod = 100, PurchaseDate = new(2026, 12, 1) });
            else
                db.Transactions.Add(new Transaction
                {
                    CategoryId = id, Type = id == 1 ? TransactionType.Expense : TransactionType.Income,
                    Amount = 100, Date = new(2026, 12, 1), DeletedAt = deleted ? DateTime.UtcNow : null
                });
            await db.SaveChangesAsync();
        }
        var path = $"/api/categories/{id}";
        var before = await client.GetStringAsync(path);
        var financial = await DumpFinancialAsync(test.Connection);
        var edit = new { name = "改名", type = id == 1 ? "Income" : "Expense", icon = "Car", color = "#123456", sortOrder = 42 };

        var response = await client.PutAsJsonAsync(path, edit);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("category_type_in_use", body.GetProperty("code").GetString());
        Assert.Contains("類型", body.GetProperty("error").GetString());
        Assert.Equal(before, await client.GetStringAsync(path));
        var rename = await client.PutAsJsonAsync(path, edit with { type = id == 1 ? "Expense" : "Income" });
        Assert.Equal(HttpStatusCode.OK, rename.StatusCode);
        Assert.Equal("改名", (await client.GetFromJsonAsync<JsonElement>(path)).GetProperty("name").GetString());
        Assert.Equal(financial, await DumpFinancialAsync(test.Connection));
    }

    [Fact]
    public async Task CategoryCreate_OnlyPersistsCategoryFields()
    {
        await using var test = await CreateTestAsync();
        var client = OwnerClient(test.App);
        var before = await DumpFinancialAsync(test.Connection);
        var response = await client.PostAsJsonAsync("/api/categories", new
        {
            name = "午餐", type = "Expense",
            transactions = new[] { new { amount = 80, type = "Expense", date = "2026-12-01" } }
        });
        Assert.Equal(before, await DumpFinancialAsync(test.Connection));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task CategoryType_RestoreDefaultsCannotChangePostedType()
    {
        await using var test = await CreateTestAsync();
        var client = OwnerClient(test.App);
        await using var db = CreateDb(test.Connection);
        (await db.Categories.SingleAsync(c => c.Id == 1)).SystemCode = "salary";
        db.Transactions.Add(new Transaction { CategoryId = 1, Type = TransactionType.Expense, Amount = 100, Date = new(2026, 12, 1) });
        await db.SaveChangesAsync();
        var before = await client.GetStringAsync("/api/categories?all=true");

        var response = await client.PostAsync("/api/categories/restore-defaults", null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(before, await client.GetStringAsync("/api/categories?all=true"));
    }

    [Fact]
    public async Task CategoryType_AllowsUnusedAndTemplateOnlyChangesAndInvalidatesTemplate()
    {
        await using var test = await CreateTestAsync();
        var client = OwnerClient(test.App);
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/api/transaction-templates", ExpenseTemplate)).StatusCode);
        foreach (var id in new[] { 1, 3 })
        {
            var path = $"/api/categories/{id}";
            var response = await client.PutAsJsonAsync(path, new { name = "收入分類", type = "Income" });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("Income", (await client.GetFromJsonAsync<JsonElement>(path)).GetProperty("type").GetString());
        }
        Assert.Equal("Invalid", Assert.Single(await ListAsync(client)).GetProperty("references").GetProperty("category").GetString());
    }

    /// <summary>驗證 owner 新增後，另一個登入 session 與重啟後的 host 都讀到相同範本，且另存不建立交易。</summary>
    [Fact]
    public async Task Templates_PersistAcrossSessionsAndHostRestartWithoutCreatingTransactions()
    {
        await using var test = await CreateTestAsync();
        var first = OwnerClient(test.App);
        Assert.Equal(HttpStatusCode.Created, (await first.PostAsJsonAsync("/api/transaction-templates", new { name = "薪水", kind = "Income", categoryId = 2 })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await first.PostAsJsonAsync("/api/transaction-templates", ExpenseTemplate)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await first.PostAsJsonAsync("/api/transaction-templates", new { name = "午餐", kind = "CreditCard", cardId = 1, periods = 1 })).StatusCode);

        var otherDevice = await ListAsync(OwnerClient(test.App));
        Assert.Equal(new[] { "午餐", "午餐", "薪水" }, otherDevice.Select(item => item.GetProperty("name").GetString()));
        Assert.Equal(new[] { "Expense", "CreditCard" }, otherDevice.Take(2).Select(item => item.GetProperty("kind").GetString()));
        Assert.Equal(150.5m, otherDevice[0].GetProperty("amount").GetDecimal());
        Assert.Equal("Valid", otherDevice[0].GetProperty("references").GetProperty("paymentMethod").GetString());
        await test.App.DisposeAsync();
        test.App = await CreateAppAsync(test.Connection);
        Assert.Equal(3, (await ListAsync(OwnerClient(test.App))).Count);
        await using var db = CreateDb(test.Connection);
        Assert.Empty(await db.Transactions.IgnoreQueryFilters().ToListAsync());
        Assert.Empty(await db.Installments.ToListAsync());
    }

    /// <summary>驗證匿名回 401、具全部現有 scopes 的 API token 回 403，範本不被讀寫。</summary>
    [Theory]
    [InlineData("GET", "/api/transaction-templates")]
    [InlineData("GET", "/api/transaction-templates/1")]
    [InlineData("POST", "/api/transaction-templates")]
    [InlineData("PUT", "/api/transaction-templates/1")]
    [InlineData("DELETE", "/api/transaction-templates/1")]
    public async Task Templates_RequireOwnerAndRejectApiTokens(string method, string path)
    {
        await using var test = await CreateTestAsync();
        await OwnerClient(test.App).PostAsJsonAsync("/api/transaction-templates", ExpenseTemplate);
        var before = await ListRawAsync(OwnerClient(test.App));
        HttpRequestMessage Request() => new(new HttpMethod(method), path) { Content = method is "POST" or "PUT" ? JsonContent.Create(new { name = "改名", kind = "Expense" }) : null };
        var client = test.App.GetTestClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(Request())).StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", test.Token);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(Request())).StatusCode);
        Assert.Equal(before, await ListRawAsync(OwnerClient(test.App)));
    }

    /// <summary>驗證非法修改回欄位錯誤且原範本不變；不存在的範本回 404。</summary>
    [Fact]
    public async Task Templates_InvalidUpdateReturnsFieldErrorsAndKeepsOriginal()
    {
        await using var test = await CreateTestAsync();
        var client = OwnerClient(test.App);
        var id = (await (await client.PostAsJsonAsync("/api/transaction-templates", ExpenseTemplate)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var before = await ListRawAsync(client);

        var response = await client.PutAsJsonAsync($"/api/transaction-templates/{id}", new { name = " ", kind = "Expense", amount = -1, cardId = 1 });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors");
        Assert.True(errors.TryGetProperty("name", out _) && errors.TryGetProperty("amount", out _) && errors.TryGetProperty("cardId", out _), errors.ToString());
        Assert.Equal(before, await ListRawAsync(client));
        Assert.Equal(HttpStatusCode.NotFound, (await client.PutAsJsonAsync("/api/transaction-templates/999", ExpenseTemplate)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/transaction-templates/999")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/transaction-templates", new { name = "x", kind = "Withdrawal" })).StatusCode);
    }

    /// <summary>
    /// 驗證範本不阻止參照刪除；刪除後新增的資料取得新 ID，範本仍保留原 ID 並標示失效，不會誤指向新資料。
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Templates_DeletedReferencesStayInvalidAndAreNeverRepointed(bool sendOldId)
    {
        await using var test = await CreateTestAsync();
        var client = OwnerClient(test.App);
        await client.PostAsJsonAsync("/api/transaction-templates", new { name = "刷卡", kind = "CreditCard", cardId = 2, categoryId = 3, periods = 3 });
        await client.PostAsJsonAsync("/api/transaction-templates", new { name = "一般", kind = "Expense", categoryId = 3, paymentMethodId = 2 });

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/api/credit-cards/2")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/api/categories/3")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/api/payment-methods/2")).StatusCode);
        var replacements = new (string Path, int OldId, object Body)[]
        {
            ("/api/credit-cards", 2, new { bankName = "B", lastFourDigits = "2345", statementDay = 15, dueDay = 23 }),
            ("/api/categories", 3, new { name = "娛樂", type = "Expense" }),
            ("/api/payment-methods", 2, new { name = "轉帳" })
        };
        var newIds = new List<int>();
        foreach (var (path, oldId, body) in replacements)
        {
            var payload = JsonSerializer.SerializeToNode(body)!.AsObject();
            if (sendOldId) payload["id"] = oldId;
            var response = await client.PostAsJsonAsync(path, payload);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var newId = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
            Assert.Equal($"{path}/{newId}", response.Headers.Location?.OriginalString);
            Assert.Equal(newId, (await client.GetFromJsonAsync<JsonElement>($"{path}/{newId}")).GetProperty("id").GetInt32());
            newIds.Add(newId);
        }
        Assert.Equal(new[] { 3, 4, 3 }, newIds);
        foreach (var (path, oldId, _) in replacements)
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{path}/{oldId}")).StatusCode);

        var templates = await ListAsync(client);
        var credit = templates.Single(item => item.GetProperty("name").GetString() == "刷卡");
        var ordinary = templates.Single(item => item.GetProperty("name").GetString() == "一般");
        Assert.Equal(3, credit.GetProperty("categoryId").GetInt32());
        Assert.Equal(3, ordinary.GetProperty("categoryId").GetInt32());
        Assert.Equal(2, ordinary.GetProperty("paymentMethodId").GetInt32());
        Assert.Equal((2, "Invalid", "Invalid"), (credit.GetProperty("cardId").GetInt32(), credit.GetProperty("references").GetProperty("card").GetString(), credit.GetProperty("references").GetProperty("category").GetString()));
        Assert.Equal(("Invalid", "Invalid"), (ordinary.GetProperty("references").GetProperty("category").GetString(), ordinary.GetProperty("references").GetProperty("paymentMethod").GetString()));
    }

    /// <summary>驗證刪除範本只移除範本本身，交易與刷卡逐欄不變；重複刪除回 404。</summary>
    [Fact]
    public async Task Templates_DeleteDoesNotTouchTransactions()
    {
        await using var test = await CreateTestAsync();
        var client = OwnerClient(test.App);
        var id = (await (await client.PostAsJsonAsync("/api/transaction-templates", ExpenseTemplate)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        await using (var db = CreateDb(test.Connection))
        {
            db.Transactions.Add(new Transaction { Type = TransactionType.Expense, Amount = 150.5m, Date = new DateOnly(2026, 12, 1), Description = "午餐", Notes = "便當", CategoryId = 1, PaymentMethodId = 1 });
            db.Installments.Add(new Installment { CardId = 1, TotalAmount = 300m, Periods = 1, PerPeriod = 300m, PurchaseDate = new DateOnly(2026, 12, 1), Description = "午餐" });
            await db.SaveChangesAsync();
        }
        var before = await DumpFinancialAsync(test.Connection);

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/transaction-templates/{id}")).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"/api/transaction-templates/{id}")).StatusCode);
        Assert.Empty(await ListAsync(client));
        Assert.Equal(before, await DumpFinancialAsync(test.Connection));
    }

    /// <summary>讀取範本列表 JSON。</summary>
    private static async Task<List<JsonElement>> ListAsync(HttpClient client)
        => (await client.GetFromJsonAsync<List<JsonElement>>("/api/transaction-templates"))!;

    /// <summary>以原始 JSON 文字比對範本是否完全未變。</summary>
    private static Task<string> ListRawAsync(HttpClient client) => client.GetStringAsync("/api/transaction-templates");

    /// <summary>序列化交易與刷卡全部欄位，供刪除範本前後比對。</summary>
    private static async Task<string> DumpFinancialAsync(SqliteConnection connection)
    {
        await using var db = CreateDb(connection);
        var transactions = await db.Transactions.IgnoreQueryFilters().AsNoTracking().OrderBy(item => item.Id)
            .Select(item => new { item.Id, item.Amount, item.Date, item.Description, item.Notes, item.CategoryId, item.PaymentMethodId, item.DeletedAt }).ToListAsync();
        var installments = await db.Installments.AsNoTracking().OrderBy(item => item.Id)
            .Select(item => new { item.Id, item.CardId, item.TotalAmount, item.Periods, item.PurchaseDate, item.Description, item.CategoryId }).ToListAsync();
        return JsonSerializer.Serialize(new { transactions, installments });
    }

    /// <summary>建立獨立的 owner 登入 session。</summary>
    private static HttpClient OwnerClient(WebApplication app)
    {
        var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Owner", "1");
        return client;
    }

    /// <summary>建立與測試共享連線但不共享追蹤狀態的 context。</summary>
    private static AppDbContext CreateDb(SqliteConnection connection)
        => new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);

    /// <summary>建立具真實 token middleware、owner 認證、範本與參照刪除路由的測試 host。</summary>
    private static async Task<WebApplication> CreateAppAsync(SqliteConnection connection)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Development });
        builder.WebHost.UseTestServer();
        builder.Services.AddDbContext<AppDbContext>(o => o.UseSqlite(connection));
        builder.Services.AddSingleton<TimeZoneService>();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddScoped<TransactionDefaultsService>();
        builder.Services.AddScoped<TransactionTemplateService>();
        builder.Services.Configure<JsonOptions>(options => options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
        builder.Services.AddAuthentication("Owner").AddScheme<AuthenticationSchemeOptions, OwnerHandler>("Owner", _ => { });
        builder.Services.AddAuthorization();
        var app = builder.Build();
        app.UseAuthentication();
        app.UseMiddleware<ApiTokenAuthMiddleware>();
        app.UseMiddleware<ApiTokenScopeMiddleware>();
        app.UseAuthorization();
        app.MapTransactionTemplateEndpoints();
        app.MapCreditCardEndpoints();
        app.MapCategoryEndpoints();
        app.MapPaymentMethodEndpoints();
        await app.StartAsync();
        return app;
    }

    /// <summary>在隔離 SQLite 種入參照資料、owner 與具全部現有 scopes 的 API token。</summary>
    private static async Task<TestApp> CreateTestAsync()
    {
        var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        await using var db = CreateDb(connection);
        await db.Database.MigrateAsync();
        db.Categories.AddRange(
            new Category { Name = "飲食", Type = CategoryType.Expense },
            new Category { Name = "薪資", Type = CategoryType.Income },
            new Category { Name = "娛樂", Type = CategoryType.Expense });
        db.PaymentMethods.AddRange(new PaymentMethod { Name = "現金", SystemCode = "cash" }, new PaymentMethod { Name = "轉帳" });
        db.CreditCards.AddRange(new CreditCard { BankName = "A", LastFourDigits = "1234" }, new CreditCard { BankName = "B", LastFourDigits = "2345" });
        db.SystemSettings.Add(new SystemSetting { TimeZoneId = "Asia/Taipei" });
        db.Users.Add(new User { Id = 1, Email = "owner@example.com", DisplayName = "owner", PasswordHash = "unused" });
        await db.SaveChangesAsync();
        var token = "oc_" + Guid.NewGuid().ToString("N");
        var scopes = typeof(ApiTokenScopes).GetFields().Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!).ToArray();
        db.ApiTokens.Add(new ApiToken { UserId = 1, Name = "test", TokenHash = BCrypt.Net.BCrypt.HashPassword(token), Prefix = token[..12], Scopes = JsonSerializer.Serialize(scopes) });
        await db.SaveChangesAsync();
        return new TestApp(await CreateAppAsync(connection), connection, token);
    }

    private sealed class TestApp(WebApplication app, SqliteConnection connection, string token) : IAsyncDisposable
    {
        public WebApplication App { get; set; } = app;
        public SqliteConnection Connection { get; } = connection;
        public string Token { get; } = token;

        /// <summary>釋放 host 與隔離資料庫。</summary>
        public async ValueTask DisposeAsync()
        {
            await App.DisposeAsync();
            await Connection.DisposeAsync();
        }
    }

    private sealed class OwnerHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        /// <summary>以每個 request 的標頭模擬 owner 登入，不繞過 token middleware。</summary>
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
            => Task.FromResult(Request.Headers.ContainsKey("X-Owner")
                ? AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "1")], "Owner")), "Owner"))
                : AuthenticateResult.NoResult());
    }
}
