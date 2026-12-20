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
    [Fact]
    public async Task Templates_DeletedReferencesStayInvalidAndAreNeverRepointed()
    {
        await using var test = await CreateTestAsync();
        var client = OwnerClient(test.App);
        await client.PostAsJsonAsync("/api/transaction-templates", new { name = "刷卡", kind = "CreditCard", cardId = 2, categoryId = 3, periods = 3 });
        await client.PostAsJsonAsync("/api/transaction-templates", new { name = "一般", kind = "Expense", categoryId = 3, paymentMethodId = 2 });

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/api/credit-cards/2")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/api/categories/3")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/api/payment-methods/2")).StatusCode);
        await using (var db = CreateDb(test.Connection))
        {
            db.CreditCards.Add(new CreditCard { BankName = "新卡", LastFourDigits = "9999" });
            db.Categories.Add(new Category { Name = "新類別", Type = CategoryType.Expense });
            db.PaymentMethods.Add(new PaymentMethod { Name = "新方式" });
            await db.SaveChangesAsync();
            Assert.DoesNotContain(2, await db.CreditCards.Select(item => item.Id).ToListAsync());
            Assert.DoesNotContain(3, await db.Categories.Select(item => item.Id).ToListAsync());
            Assert.DoesNotContain(2, await db.PaymentMethods.Select(item => item.Id).ToListAsync());
        }

        var templates = await ListAsync(client);
        var credit = templates.Single(item => item.GetProperty("name").GetString() == "刷卡");
        var ordinary = templates.Single(item => item.GetProperty("name").GetString() == "一般");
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
