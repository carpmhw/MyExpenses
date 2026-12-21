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
using MyExpenses.Api.Options;
using MyExpenses.Api.Services;
using Xunit;

namespace MyExpenses.Api.Tests.Endpoints;

/// <summary>週期規則 API 的整合測試；共用的測試 host 與時鐘也供待辦與確認測試使用。</summary>
public sealed class RecurringRuleApiTests
{
    // 台北 2026-03-10 中午；種子資料：支出類別 1、收入類別 2、現金 1、卡片 1。
    private static readonly DateTimeOffset Noon = new(2026, 3, 10, 4, 0, 0, TimeSpan.Zero);

    /// <summary>驗證匿名回 401、具全部現有 scopes 的 API token 回 403，規則與待辦不被讀寫。</summary>
    [Theory]
    [InlineData("GET", "/api/recurring-transactions")]
    [InlineData("GET", "/api/recurring-transactions/1")]
    [InlineData("POST", "/api/recurring-transactions")]
    [InlineData("POST", "/api/recurring-transactions/preview")]
    [InlineData("PUT", "/api/recurring-transactions/1")]
    [InlineData("POST", "/api/recurring-transactions/1/pause")]
    [InlineData("POST", "/api/recurring-transactions/1/resume")]
    [InlineData("POST", "/api/recurring-transactions/1/terminate")]
    [InlineData("GET", "/api/recurring-transactions/pending")]
    [InlineData("GET", "/api/recurring-transactions/history")]
    [InlineData("POST", "/api/recurring-transactions/1/occurrences/2026-03-10/confirm")]
    [InlineData("POST", "/api/recurring-transactions/1/occurrences/2026-03-10/skip")]
    public async Task Routes_RequireOwnerAndRejectApiTokens(string method, string path)
    {
        await using var test = await RecurringTestApp.CreateAsync(Noon);
        await test.CreateRuleAsync(Monthly("2026-03-10"));
        var before = await test.SnapshotAsync();
        HttpRequestMessage Request() => new(new HttpMethod(method), path) { Content = method is "POST" or "PUT" ? JsonContent.Create(Monthly("2026-03-10")) : null };
        var client = test.App.GetTestClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(Request())).StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", test.Token);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(Request())).StatusCode);
        Assert.Equal(before, await test.SnapshotAsync());
    }

    /// <summary>當日修改不影響今天到期的金額，隔天起生效；同日再改只取代尚未生效的版本。</summary>
    [Fact]
    public async Task Change_TakesEffectNextDayAndSameDayEditsReplaceThePendingVersion()
    {
        await using var test = await RecurringTestApp.CreateAsync(Noon);
        var id = await test.CreateRuleAsync(Monthly("2026-03-10"));

        var first = await test.Owner.PutAsJsonAsync($"/api/recurring-transactions/{id}", new { amount = 120m, description = "影音 新方案" });
        var second = await test.Owner.PutAsJsonAsync($"/api/recurring-transactions/{id}", new { amount = 130m, description = "影音 新方案" });

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var rule = await second.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(100m, rule.GetProperty("amount").GetDecimal());
        Assert.Equal("2026-03-11", rule.GetProperty("scheduledChange").GetProperty("effectiveFrom").GetString());
        Assert.Equal(130m, rule.GetProperty("scheduledChange").GetProperty("amount").GetDecimal());
        Assert.Equal(2, await test.CountAsync<RecurringRuleVersion>());
        Assert.Equal(100m, (await test.PendingAsync()).Single().GetProperty("amount").GetDecimal());

        test.Clock.Set(Noon.AddMonths(1));
        var pending = await test.PendingAsync();
        Assert.Equal([100m, 130m], pending.Select(item => item.GetProperty("amount").GetDecimal()));
        Assert.Equal("影音 新方案", pending[1].GetProperty("description").GetString());
        var current = await test.Owner.GetFromJsonAsync<JsonElement>($"/api/recurring-transactions/{id}");
        Assert.Equal(130m, current.GetProperty("amount").GetDecimal());
        Assert.Equal(JsonValueKind.Null, current.GetProperty("scheduledChange").ValueKind);
    }

    /// <summary>替換唯一的未開始版本或同日已排定版本時，中斷不得留下部分變更。</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Change_InterruptedReplacementPreservesRuleAndAllowsRetry(bool futureStart, bool cancel)
    {
        await using var test = await RecurringTestApp.CreateAsync(Noon);
        const string path = "/api/recurring-transactions";
        var id = await test.CreateRuleAsync(Monthly(futureStart ? "2026-04-10" : "2026-02-10"));
        if (!futureStart)
        {
            (await test.Owner.PostAsync($"{path}/{id}/occurrences/2026-02-10/skip", null)).EnsureSuccessStatusCode();
            (await test.Owner.PutAsJsonAsync($"{path}/{id}", new { amount = 120m, description = "第一次" })).EnsureSuccessStatusCode();
        }
        var snapshot = await test.SnapshotAsync();
        var list = await test.Owner.GetStringAsync(path);
        var pending = await test.Owner.GetStringAsync($"{path}/pending");
        var history = await test.Owner.GetStringAsync($"{path}/history");
        test.Clock.Set(Noon.AddHours(1));
        using var cancellation = new CancellationTokenSource();
        await using (var db = RecurringTestApp.CreateDb(test.Connection))
        {
            var service = new RecurringRuleService(db, test.App.Services.GetRequiredService<TimeZoneService>(), test.Clock);
            if (cancel)
            {
                db.SavedChanges += (_, _) => cancellation.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    service.ChangeAsync(id, new(130m, "替換"), cancellation.Token));
            }
            else
            {
                await db.Database.ExecuteSqlRawAsync("""
                    CREATE TEMP TRIGGER reject_version BEFORE INSERT ON RecurringRuleVersions
                    BEGIN SELECT RAISE(ABORT, 'reject version'); END;
                    """);
                var error = await Assert.ThrowsAsync<DbUpdateException>(() => service.ChangeAsync(id, new(130m, "替換")));
                Assert.Contains("reject version", error.InnerException!.Message);
                await db.Database.ExecuteSqlRawAsync("DROP TRIGGER reject_version");
            }
        }

        Assert.Equal(snapshot, await test.SnapshotAsync());
        Assert.Equal(list, await test.Owner.GetStringAsync(path));
        Assert.Equal(pending, await test.Owner.GetStringAsync($"{path}/pending"));
        var retry = await test.Owner.PutAsJsonAsync($"{path}/{id}", new { amount = 130m, description = "替換" });
        retry.EnsureSuccessStatusCode();
        await using var check = RecurringTestApp.CreateDb(test.Connection);
        var rule = await check.RecurringRules.Include(item => item.Versions).SingleAsync();
        Assert.Equal(Noon.AddHours(1).UtcDateTime, rule.UpdatedAt);
        var replacement = Assert.Single(rule.Versions, item => item.EffectiveFrom > new DateOnly(2026, 3, 10));
        Assert.Equal((new DateOnly(2026, 3, 11), 130m, "替換"),
            (replacement.EffectiveFrom, replacement.Amount, replacement.Description));
        test.Clock.Set(Noon.AddDays(1));
        Assert.Equal(pending, await test.Owner.GetStringAsync($"{path}/pending"));
        test.Clock.Set(Noon.AddMonths(1));
        var items = await test.PendingAsync();
        Assert.Equal(futureStart ? new[] { 130m } : [100m, 130m], items.Select(item => item.GetProperty("amount").GetDecimal()));
        Assert.Equal("2026-04-10", items[^1].GetProperty("dueDate").GetString());
        Assert.Equal(history, await test.Owner.GetStringAsync($"{path}/history"));
    }

    /// <summary>暫停保留當日，暫停期間不補列；恢復後依原錨點從隔天繼續。</summary>
    [Fact]
    public async Task PauseAndResume_KeepTodayAndSkipTheGap()
    {
        await using var test = await RecurringTestApp.CreateAsync(Noon);
        var id = await test.CreateRuleAsync(Weekly("2026-02-24"));
        Assert.Equal(3, (await test.PendingAsync()).Count);

        var paused = await (await test.Owner.PostAsync($"/api/recurring-transactions/{id}/pause", null)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Paused", paused.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, paused.GetProperty("nextDueDate").ValueKind);
        Assert.Equal(HttpStatusCode.Conflict, (await test.Owner.PostAsync($"/api/recurring-transactions/{id}/pause", null)).StatusCode);

        test.Clock.Set(Noon.AddDays(14));
        Assert.Equal(3, (await test.PendingAsync()).Count);
        var resumed = await (await test.Owner.PostAsync($"/api/recurring-transactions/{id}/resume", null)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Active", resumed.GetProperty("status").GetString());
        Assert.Equal("2026-03-31", resumed.GetProperty("nextDueDate").GetString());
        Assert.Equal(3, (await test.PendingAsync()).Count);

        test.Clock.Set(Noon.AddDays(21));
        Assert.Equal(["2026-02-24", "2026-03-03", "2026-03-10", "2026-03-31"], (await test.PendingAsync()).Select(item => item.GetProperty("dueDate").GetString()));
    }

    /// <summary>終止保留當日到期，之後不再產生，且不可再修改、暫停或恢復。</summary>
    [Fact]
    public async Task Terminate_KeepsTodayAndBlocksFurtherChanges()
    {
        await using var test = await RecurringTestApp.CreateAsync(Noon);
        var id = await test.CreateRuleAsync(Weekly("2026-03-10"));

        var terminated = await (await test.Owner.PostAsync($"/api/recurring-transactions/{id}/terminate", null)).Content.ReadFromJsonAsync<JsonElement>();
        test.Clock.Set(Noon.AddDays(30));

        Assert.Equal("Terminated", terminated.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, terminated.GetProperty("nextDueDate").ValueKind);
        Assert.Equal(["2026-03-10"], (await test.PendingAsync()).Select(item => item.GetProperty("dueDate").GetString()));
        foreach (var (method, path) in new[] { ("PUT", ""), ("POST", "/pause"), ("POST", "/resume"), ("POST", "/terminate") })
        {
            var response = await test.Owner.SendAsync(new HttpRequestMessage(new HttpMethod(method), $"/api/recurring-transactions/{id}{path}")
            {
                Content = method == "PUT" ? JsonContent.Create(new { amount = 1m, description = "x" }) : null,
            });
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal("rule_terminated", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        }
    }

    /// <summary>規則持有內容副本：刪除範本不影響規則，終止規則也不影響範本。</summary>
    [Fact]
    public async Task RulesAndTemplates_AreIndependent()
    {
        await using var test = await RecurringTestApp.CreateAsync(Noon);
        var template = await (await test.Owner.PostAsJsonAsync("/api/transaction-templates", new { name = "影音", kind = "Expense", amount = 100m, categoryId = 1, description = "影音" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var id = await test.CreateRuleAsync(Monthly("2026-03-10"));
        var rule = await test.Owner.GetStringAsync($"/api/recurring-transactions/{id}");

        Assert.Equal(HttpStatusCode.NoContent, (await test.Owner.DeleteAsync($"/api/transaction-templates/{template.GetProperty("id").GetInt32()}")).StatusCode);
        Assert.Equal(rule, await test.Owner.GetStringAsync($"/api/recurring-transactions/{id}"));

        await test.Owner.PostAsJsonAsync("/api/transaction-templates", new { name = "留存", kind = "Expense", categoryId = 1 });
        await test.Owner.PostAsync($"/api/recurring-transactions/{id}/terminate", null);
        Assert.Single(await test.Owner.GetFromJsonAsync<List<JsonElement>>("/api/transaction-templates") ?? []);
    }

    /// <summary>非法內容以欄位錯誤拒絕且不寫入；預覽回報回溯待辦數量但不寫入。</summary>
    [Fact]
    public async Task CreateAndPreview_ValidateWithoutWriting()
    {
        await using var test = await RecurringTestApp.CreateAsync(Noon);

        var invalid = await test.Owner.PostAsJsonAsync("/api/recurring-transactions", new
        {
            kind = "Income", amount = 0m, description = " ", categoryId = 1, cardId = 1, isSubscription = true,
            startDate = "2026-03-10", intervalUnit = "Month", intervalCount = 0, endDate = "2026-03-01",
        });
        var preview = await test.Owner.PostAsJsonAsync("/api/recurring-transactions/preview", Monthly("2025-12-31"));

        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var errors = (await invalid.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors");
        foreach (var field in new[] { "amount", "description", "categoryId", "cardId", "isSubscription", "intervalCount", "endDate" })
            Assert.True(errors.TryGetProperty(field, out _), field);
        var body = await preview.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(3, body.GetProperty("pendingCount").GetInt32());
        Assert.Equal("2025-12-31", body.GetProperty("firstPendingDate").GetString());
        Assert.Equal("2026-03-31", body.GetProperty("nextDueDate").GetString());
        Assert.Equal(0, await test.CountAsync<RecurringRule>());
    }

    [Theory]
    [InlineData("Week", "2026-03-17", "2028-06-27")]
    [InlineData("Month", "2026-04-10", "2036-03-10")]
    public async Task IntervalBounds_ApplyToPreviewAndCreate(string unit, string next, string longest)
    {
        await using var test = await RecurringTestApp.CreateAsync(Noon);
        const string path = "/api/recurring-transactions";
        foreach (var (count, expected) in new (decimal, string?)[]
                 { (0, null), (121, null), (1.5m, null), (1, next), (120, longest) })
        {
            var request = new
            {
                kind = "Expense", amount = 100m, description = "訂閱", categoryId = 1,
                startDate = "2026-03-10", intervalUnit = unit, intervalCount = count,
            };
            var before = await test.SnapshotAsync();
            var preview = await test.Owner.PostAsJsonAsync($"{path}/preview", request);
            Assert.Equal(before, await test.SnapshotAsync());
            var create = await test.Owner.PostAsJsonAsync(path, request);
            if (expected is null)
            {
                Assert.Equal(HttpStatusCode.BadRequest, preview.StatusCode);
                Assert.Equal(HttpStatusCode.BadRequest, create.StatusCode);
                Assert.Equal(before, await test.SnapshotAsync());
                continue;
            }
            Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            foreach (var response in new[] { preview, create })
                Assert.Equal(expected, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("nextDueDate").GetString());
        }
        Assert.Equal(2, await test.CountAsync<RecurringRule>());
    }

    [Theory]
    [InlineData("2026-12-21", "2050-01-31", "2050-01-31", "2050-01-31", 0, 0)]
    [InlineData("2026-12-21", "2026-01-31", "2026-02-28", null, 2, 2)]
    [InlineData("2026-02-28", "2026-01-31", "2026-03-31", "2026-03-31", 2, 3)]
    [InlineData("9999-12-30", "9999-10-31", null, "9999-12-31", 2, 3)]
    [InlineData("9999-12-31", "9999-10-31", null, null, 3, 3)]
    public async Task NextDueDate_AgreesAcrossPreviewDetailAndList(
        string today, string start, string? end, string? next, int pending, int planned)
    {
        await using var test = await RecurringTestApp.CreateAsync(DateTimeOffset.Parse($"{today}T04:00:00Z"));
        const string path = "/api/recurring-transactions";
        var request = Monthly(start, end: end);
        var preview = await test.Owner.PostAsJsonAsync($"{path}/preview", request);
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        var body = await preview.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(next, body.GetProperty("nextDueDate").GetString());
        Assert.Equal(pending, body.GetProperty("pendingCount").GetInt32());
        var id = await test.CreateRuleAsync(request);
        var detail = await test.Owner.GetFromJsonAsync<JsonElement>($"{path}/{id}");
        var listed = Assert.Single(await test.Owner.GetFromJsonAsync<List<JsonElement>>(path) ?? []);
        foreach (var rule in new[] { detail, listed })
        {
            Assert.Equal(next, rule.GetProperty("nextDueDate").GetString());
            Assert.Equal(pending, rule.GetProperty("pendingCount").GetInt32());
            var estimate = rule.GetProperty("annualEstimate");
            Assert.Equal(planned, estimate.GetProperty("plannedCount").GetInt32());
            Assert.Equal(planned * 100m, estimate.GetProperty("plannedAmount").GetDecimal());
        }
        Assert.Equal(pending, (await test.PendingAsync()).Count);
    }

    /// <summary>每月一般支出規則。</summary>
    internal static object Monthly(string start, decimal amount = 100m, bool subscription = true, string? end = null) => new
    {
        kind = "Expense", amount, description = "影音", categoryId = 1, paymentMethodId = 1, notes = "家庭方案",
        isSubscription = subscription, startDate = start, intervalUnit = "Month", intervalCount = 1, endDate = end,
    };

    /// <summary>每週一般支出規則。</summary>
    internal static object Weekly(string start) => new
    {
        kind = "Expense", amount = 50m, description = "洗衣", categoryId = 1, isSubscription = false,
        startDate = start, intervalUnit = "Week", intervalCount = 1,
    };
}

/// <summary>
/// 週期規則測試 host：真實 token middleware、owner 認證、可調整的時鐘，以及確認流程需要的交易、刷卡、範本與參照路由。
/// </summary>
internal sealed class RecurringTestApp : IAsyncDisposable
{
    public required WebApplication App { get; init; }
    public required SqliteConnection Connection { get; init; }
    public required string Token { get; init; }
    public required MutableClock Clock { get; init; }
    public HttpClient Owner { get; private init; } = null!;

    /// <summary>在隔離 SQLite 種入參照資料、owner 與具全部現有 scopes 的 API token。</summary>
    public static async Task<RecurringTestApp> CreateAsync(DateTimeOffset now)
    {
        var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        await using (var db = CreateDb(connection))
        {
            await db.Database.MigrateAsync();
            db.Categories.AddRange(new Category { Name = "娛樂", Type = CategoryType.Expense }, new Category { Name = "薪資", Type = CategoryType.Income });
            db.PaymentMethods.Add(new PaymentMethod { Name = "現金", SystemCode = "cash" });
            db.CreditCards.Add(new CreditCard { BankName = "甲銀行", LastFourDigits = "1234", StatementDay = 15, DueDay = 3 });
            db.SystemSettings.Add(new SystemSetting { TimeZoneId = "Asia/Taipei" });
            db.Users.Add(new User { Id = 1, Email = "owner@example.com", DisplayName = "owner", PasswordHash = "unused" });
            await db.SaveChangesAsync();
        }
        var token = "oc_" + Guid.NewGuid().ToString("N");
        await using (var db = CreateDb(connection))
        {
            var scopes = typeof(ApiTokenScopes).GetFields().Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!).ToArray();
            db.ApiTokens.Add(new ApiToken { UserId = 1, Name = "test", TokenHash = BCrypt.Net.BCrypt.HashPassword(token), Prefix = token[..12], Scopes = JsonSerializer.Serialize(scopes) });
            await db.SaveChangesAsync();
        }

        var clock = new MutableClock(now);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Development });
        builder.WebHost.UseTestServer();
        builder.Services.AddDbContext<AppDbContext>(o => o.UseSqlite(connection));
        builder.Services.Configure<TimeZoneOptions>(options => options.Default = "Asia/Taipei");
        builder.Services.AddSingleton<TimeProvider>(clock);
        builder.Services.AddSingleton<TimeZoneService>();
        builder.Services.AddScoped<TransactionDefaultsService>();
        builder.Services.AddScoped<TransactionTemplateService>();
        builder.Services.AddScoped<TransactionCommandService>();
        builder.Services.AddScoped<InstallmentCommandService>();
        builder.Services.AddScoped<RecurringRuleService>();
        builder.Services.AddScoped<RecurringOccurrenceService>();
        builder.Services.Configure<JsonOptions>(options =>
        {
            options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
            options.SerializerOptions.ReferenceHandler = ReferenceHandler.IgnoreCycles;
        });
        builder.Services.AddAuthentication("Owner").AddScheme<AuthenticationSchemeOptions, OwnerHandler>("Owner", _ => { });
        builder.Services.AddAuthorization();
        builder.Logging.ClearProviders();
        var app = builder.Build();
        app.UseAuthentication();
        app.UseMiddleware<ApiTokenAuthMiddleware>();
        app.UseMiddleware<ApiTokenScopeMiddleware>();
        app.UseAuthorization();
        app.MapRecurringTransactionEndpoints();
        app.MapTransactionTemplateEndpoints();
        app.MapTransactionEndpoints();
        app.MapCategoryEndpoints();
        app.MapCreditCardEndpoints();
        app.MapPaymentMethodEndpoints();
        await app.StartAsync();
        var owner = app.GetTestClient();
        owner.DefaultRequestHeaders.Add("X-Owner", "1");
        return new RecurringTestApp { App = app, Connection = connection, Token = token, Clock = clock, Owner = owner };
    }

    /// <summary>建立規則並回傳 ID；失敗時讓測試直接顯示回應。</summary>
    public async Task<int> CreateRuleAsync(object rule)
    {
        var response = await Owner.PostAsJsonAsync("/api/recurring-transactions", rule);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
    }

    /// <summary>讀取第一頁待辦（足夠容納測試資料）。</summary>
    public async Task<List<JsonElement>> PendingAsync()
        => (await Owner.GetFromJsonAsync<JsonElement>("/api/recurring-transactions/pending?pageSize=100")).GetProperty("items").EnumerateArray().ToList();

    /// <summary>計算某張表的筆數（不套用軟刪除篩選）。</summary>
    public async Task<int> CountAsync<T>() where T : class
    {
        await using var db = CreateDb(Connection);
        return await db.Set<T>().IgnoreQueryFilters().CountAsync();
    }

    /// <summary>序列化與財務及規則相關的全部表，供「沒有寫入」的前後比對。</summary>
    public async Task<string> SnapshotAsync()
    {
        await using var db = CreateDb(Connection);
        return JsonSerializer.Serialize(new
        {
            rules = await db.RecurringRules.AsNoTracking().OrderBy(item => item.Id).Select(item => new { item.Id, item.TerminatedOn, item.UpdatedAt }).ToListAsync(),
            versions = await db.RecurringRuleVersions.AsNoTracking().OrderBy(item => item.Id).ToListAsync(),
            pauses = await db.RecurringRulePauses.AsNoTracking().OrderBy(item => item.Id).ToListAsync(),
            occurrences = await db.RecurringOccurrences.AsNoTracking().OrderBy(item => item.Id).ToListAsync(),
            transactions = await db.Transactions.IgnoreQueryFilters().AsNoTracking().OrderBy(item => item.Id).Select(item => new { item.Id, item.Amount, item.Date, item.DeletedAt }).ToListAsync(),
            installments = await db.Installments.AsNoTracking().OrderBy(item => item.Id).Select(item => new { item.Id, item.TotalAmount }).ToListAsync(),
            payments = await db.InstallmentPayments.CountAsync(),
            receipts = await db.IdempotencyRecords.CountAsync(),
        });
    }

    public static AppDbContext CreateDb(SqliteConnection connection)
        => new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);

    /// <summary>釋放 host 與隔離資料庫。</summary>
    public async ValueTask DisposeAsync()
    {
        await App.DisposeAsync();
        await Connection.DisposeAsync();
    }

    /// <summary>可在測試中推進的時鐘，模擬跨日與停機後重新登入。</summary>
    internal sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        /// <summary>將目前時間改為指定時間。</summary>
        public void Set(DateTimeOffset value) => _now = value;

        /// <summary>回傳目前設定的時間。</summary>
        public override DateTimeOffset GetUtcNow() => _now;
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
