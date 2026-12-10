using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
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

public sealed class PeriodSummaryEndpointsTests
{
    private static readonly DateTime Now = new(2026, 12, 10, 3, 0, 0, DateTimeKind.Utc);

    /// <summary>匿名 client 不可讀取或標記任何總結報告端點。</summary>
    [Theory]
    [InlineData("GET", "/api/period-summaries")]
    [InlineData("GET", "/api/period-summaries/1")]
    [InlineData("GET", "/api/period-summaries/unread")]
    [InlineData("POST", "/api/period-summaries/1/read")]
    public async Task Endpoints_RejectAnonymousCaller(string method, string url)
    {
        await using var app = await CreateAppAsync();
        var client = app.App.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Anonymous", "1");

        var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), url));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    /// <summary>讀取端點只接受具 reports:read 的 API token。</summary>
    [Theory]
    [InlineData("/api/period-summaries")]
    [InlineData("/api/period-summaries/1")]
    [InlineData("/api/period-summaries/unread")]
    public async Task ReadEndpoints_RequireReportsReadScope(string url)
    {
        await using var app = await CreateAppAsync();
        await app.SeedAsync(Report(2026, 11));

        var deniedClient = await app.CreateTokenClient(ApiTokenScopes.TransactionsRead);
        var allowedClient = await app.CreateTokenClient(ApiTokenScopes.ReportsRead);

        var denied = await deniedClient.GetAsync(url);
        var allowed = await allowedClient.GetAsync(url);

        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
    }

    /// <summary>API token 即使具備 reports:read 也不可標記已讀，且狀態不變。</summary>
    [Fact]
    public async Task MarkRead_RejectsApiTokenWithoutChangingState()
    {
        await using var app = await CreateAppAsync();
        await app.SeedAsync(Report(2026, 11));
        var client = await app.CreateTokenClient(ApiTokenScopes.ReportsRead);

        var response = await client.PostAsync("/api/period-summaries/1/read", null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var detail = await app.GetJsonAsync("/api/period-summaries/1");
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("readAtUtc").ValueKind);
    }

    /// <summary>重複標記已讀回傳成功並保留第一次的 UTC 時間。</summary>
    [Fact]
    public async Task MarkRead_KeepsFirstReadTime()
    {
        await using var app = await CreateAppAsync();
        await app.SeedAsync(Report(2026, 11));
        var client = app.App.GetTestClient();

        var first = await client.PostAsync("/api/period-summaries/1/read", null);
        app.Clock.UtcNow = Now.AddHours(5);
        var second = await client.PostAsync("/api/period-summaries/1/read", null);

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, second.StatusCode);
        var detail = await app.GetJsonAsync("/api/period-summaries/1");
        Assert.Equal("2026-12-10T03:00:00Z", detail.GetProperty("readAtUtc").GetString());
    }

    /// <summary>不存在的報告以 ProblemDetails 回 404。</summary>
    [Theory]
    [InlineData("GET", "/api/period-summaries/999")]
    [InlineData("POST", "/api/period-summaries/999/read")]
    public async Task MissingReport_ReturnsProblemDetails404(string method, string url)
    {
        await using var app = await CreateAppAsync();

        var response = await app.App.GetTestClient()
            .SendAsync(new HttpRequestMessage(new HttpMethod(method), url));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    /// <summary>沒有任何報告時仍回傳系統時區下一個月結時槽。</summary>
    [Fact]
    public async Task List_ReturnsEmptyPageWithNextScheduledTime()
    {
        await using var app = await CreateAppAsync();

        var list = await app.GetJsonAsync("/api/period-summaries");

        Assert.Equal(0, list.GetProperty("items").GetArrayLength());
        Assert.Equal(0, list.GetProperty("total").GetInt32());
        Assert.Equal(1, list.GetProperty("page").GetInt32());
        Assert.Equal(PaginationPolicy.DefaultPageSize, list.GetProperty("pageSize").GetInt32());
        Assert.Equal("2026-12-31T15:50:00Z", list.GetProperty("nextScheduledAtUtc").GetString());
    }

    /// <summary>列表依期間新到舊排序，同年年報固定排在 12 月月報之前，並套用分頁。</summary>
    [Fact]
    public async Task List_OrdersByPeriodWithAnnualBeforeDecemberAndPaginates()
    {
        await using var app = await CreateAppAsync();
        await app.SeedAsync(
            Report(2026, 11),
            Report(2027, 1),
            Report(2026, 12),
            Report(2026, null, isBackfilled: true, readAtUtc: Now));

        var first = await app.GetJsonAsync("/api/period-summaries?page=1&pageSize=3");
        var second = await app.GetJsonAsync("/api/period-summaries?page=2&pageSize=3");

        Assert.Equal(4, first.GetProperty("total").GetInt32());
        Assert.Equal(
            ["2027-1", "2026-", "2026-12"],
            first.GetProperty("items").EnumerateArray().Select(PeriodKey).ToArray());
        Assert.Equal(["2026-11"], second.GetProperty("items").EnumerateArray().Select(PeriodKey).ToArray());
        var annual = first.GetProperty("items")[1];
        Assert.Equal("Year", annual.GetProperty("periodType").GetString());
        Assert.True(annual.GetProperty("isBackfilled").GetBoolean());
        Assert.True(annual.GetProperty("isRead").GetBoolean());
        Assert.Equal(50000m, annual.GetProperty("income").GetDecimal());
        Assert.Equal(1234.56m, annual.GetProperty("expense").GetDecimal());
        Assert.Equal("2026-12-10T03:00:00Z", annual.GetProperty("generatedAtUtc").GetString());
    }

    /// <summary>單份報告回傳 metadata 與結構化內容，而非 JSON 字串。</summary>
    [Fact]
    public async Task Detail_ReturnsMetadataAndStructuredContent()
    {
        await using var app = await CreateAppAsync();
        await app.SeedAsync(Report(2026, 11, isBackfilled: true));

        var detail = await app.GetJsonAsync("/api/period-summaries/1");

        Assert.Equal("Month", detail.GetProperty("periodType").GetString());
        Assert.Equal(2026, detail.GetProperty("year").GetInt32());
        Assert.Equal(11, detail.GetProperty("month").GetInt32());
        Assert.True(detail.GetProperty("isBackfilled").GetBoolean());
        Assert.Equal(1, detail.GetProperty("schemaVersion").GetInt32());
        var content = detail.GetProperty("content");
        Assert.Equal(1234.56m, content.GetProperty("incomeExpense").GetProperty("expense").GetDecimal());
        Assert.Equal(
            "MissingEndSnapshot",
            content.GetProperty("netWorth").GetProperty("end").GetProperty("unavailableReason").GetString());
    }

    /// <summary>未讀摘要取期間最新的未讀報告，帶出淨值差額與支出第一名分類。</summary>
    [Fact]
    public async Task Unread_ReturnsCountAndLatestUnreadSummary()
    {
        await using var app = await CreateAppAsync();
        await app.SeedAsync(
            Report(2026, 11, netWorthDifference: 800.5m, topCategory: "餐飲"),
            Report(2026, 10),
            Report(2026, 12, readAtUtc: Now));

        var unread = await app.GetJsonAsync("/api/period-summaries/unread");

        Assert.Equal(2, unread.GetProperty("unreadCount").GetInt32());
        var latest = unread.GetProperty("latest");
        Assert.Equal(1, latest.GetProperty("id").GetInt32());
        Assert.Equal("2026-11", PeriodKey(latest));
        Assert.Equal(50000m, latest.GetProperty("income").GetDecimal());
        Assert.Equal(1234.56m, latest.GetProperty("expense").GetDecimal());
        Assert.Equal(800.5m, latest.GetProperty("netWorthDifference").GetDecimal());
        Assert.Equal(JsonValueKind.Null, latest.GetProperty("netWorthDifferenceUnavailableReason").ValueKind);
        Assert.Equal("餐飲", latest.GetProperty("topExpenseCategory").GetProperty("name").GetString());
        Assert.Equal(900m, latest.GetProperty("topExpenseCategory").GetProperty("amount").GetDecimal());
        Assert.False(latest.GetProperty("isBackfilled").GetBoolean());
    }

    /// <summary>淨值差額不可用時帶原因且不以 0 代替；沒有支出分類時為 null。</summary>
    [Theory]
    [InlineData(null, "MissingEndSnapshot")]
    [InlineData(PeriodSummaryUnavailableReason.IncompatibleNetWorthBasis, "IncompatibleNetWorthBasis")]
    public async Task Unread_ReportsWhyNetWorthDifferenceIsUnavailable(
        PeriodSummaryUnavailableReason? differenceReason,
        string expected)
    {
        await using var app = await CreateAppAsync();
        await app.SeedAsync(Report(2026, 11, differenceReason: differenceReason));

        var latest = (await app.GetJsonAsync("/api/period-summaries/unread")).GetProperty("latest");

        Assert.Equal(JsonValueKind.Null, latest.GetProperty("netWorthDifference").ValueKind);
        Assert.Equal(expected, latest.GetProperty("netWorthDifferenceUnavailableReason").GetString());
        Assert.Equal(JsonValueKind.Null, latest.GetProperty("topExpenseCategory").ValueKind);
    }

    /// <summary>沒有未讀報告時回傳零與 null。</summary>
    [Fact]
    public async Task Unread_ReturnsNullWhenEverythingIsRead()
    {
        await using var app = await CreateAppAsync();
        await app.SeedAsync(Report(2026, 11, readAtUtc: Now));

        var unread = await app.GetJsonAsync("/api/period-summaries/unread");

        Assert.Equal(0, unread.GetProperty("unreadCount").GetInt32());
        Assert.Equal(JsonValueKind.Null, unread.GetProperty("latest").ValueKind);
    }

    /// <summary>快照列表與明細只有被報告引用者標示月結。</summary>
    [Fact]
    public async Task Snapshots_MarkOnlyReferencedSnapshotsAsMonthEnd()
    {
        await using var app = await CreateAppAsync();
        using (var scope = app.App.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.SnapshotBatches.AddRange(
                new SnapshotBatch { Name = "月結", SnapshotDate = Now.AddDays(-10) },
                new SnapshotBatch { Name = "手動", SnapshotDate = Now.AddDays(-5) });
            await db.SaveChangesAsync();
        }

        var report = Report(2026, 11);
        report.MonthEndSnapshotId = 1;
        await app.SeedAsync(report);

        var list = await app.GetJsonAsync("/api/snapshots");
        var referenced = await app.GetJsonAsync("/api/snapshots/1");
        var unreferenced = await app.GetJsonAsync("/api/snapshots/2");

        Assert.Equal(
            [("手動", false), ("月結", true)],
            list.GetProperty("items").EnumerateArray()
                .Select(item => (item.GetProperty("name").GetString()!, item.GetProperty("isMonthEnd").GetBoolean()))
                .ToArray());
        Assert.True(referenced.GetProperty("isMonthEnd").GetBoolean());
        Assert.False(unreferenced.GetProperty("isMonthEnd").GetBoolean());
    }

    /// <summary>將回應中的期間組成便於比較排序的字串。</summary>
    private static string PeriodKey(JsonElement item)
        => $"{item.GetProperty("year").GetInt32()}-"
            + (item.GetProperty("month").ValueKind == JsonValueKind.Null
                ? ""
                : item.GetProperty("month").GetInt32().ToString());

    /// <summary>建立內容固定、僅期間與少數欄位可變的報告列。</summary>
    private static PeriodSummaryReport Report(
        int year,
        int? month,
        bool isBackfilled = false,
        DateTime? readAtUtc = null,
        decimal? netWorthDifference = null,
        PeriodSummaryUnavailableReason? differenceReason = null,
        string? topCategory = null)
    {
        var snapshot = new PeriodSummarySnapshotValue(
            7, new DateOnly(2026, 11, 30), 1000m, NetWorthBasis.AssetsMinusLiabilities, 600m, 400m);
        var hasEnd = netWorthDifference is not null || differenceReason is not null;
        var content = new PeriodSummaryContent
        {
            IncomeExpense = new(50000m, 1234.56m, 48765.44m),
            TopCategories = topCategory is null
                ? []
                : [new(1, topCategory, 900m, 72.9m, null), new(2, "交通", 100m, 8.1m, null)],
            CreditCard = new(0m, []),
            Installments = new(0m, 0m, 0m, null),
            NetWorth = new(
                new(snapshot),
                hasEnd
                    ? new(snapshot)
                    : new(null, PeriodSummaryUnavailableReason.MissingEndSnapshot),
                netWorthDifference is { } difference ? new(difference, difference, 0m) : null,
                differenceReason),
            Investment = new(0m, 0m),
        };
        return new PeriodSummaryReport
        {
            PeriodType = month is null ? PeriodSummaryPeriodType.Year : PeriodSummaryPeriodType.Month,
            Year = year,
            Month = month,
            GeneratedAtUtc = Now,
            IsBackfilled = isBackfilled,
            ReadAtUtc = readAtUtc,
            ContentJson = JsonSerializer.Serialize(content, PeriodSummaryContent.JsonOptions),
        };
    }

    /// <summary>建立含 SQLite、fake owner authentication 與 API token middleware 的測試 host。</summary>
    private static async Task<TestApp> CreateAppAsync()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var clock = new MutableTimeProvider { UtcNow = Now };
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Development,
        });
        builder.WebHost.UseTestServer();
        builder.Services.AddDbContext<AppDbContext>(options => options.UseSqlite(connection));
        builder.Services.Configure<TimeZoneOptions>(options => options.Default = "Asia/Taipei");
        builder.Services.AddSingleton<TimeZoneService>();
        builder.Services.AddSingleton<TimeProvider>(clock);
        // 快照端點的建立路由需要匯率服務才能完成 endpoint metadata 推斷。
        builder.Services.AddSingleton<IExchangeRateService>(_ => throw new NotSupportedException());
        // 與 Program.cs 相同的 enum 序列化設定。
        builder.Services.ConfigureHttpJsonOptions(options =>
            options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
        builder.Services.AddAuthentication(TestAuthHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });
        builder.Services.AddAuthorization(options =>
        {
            options.FallbackPolicy = new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .Build();
        });

        var app = builder.Build();
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Database.EnsureCreatedAsync();
            db.Users.Add(new User
            {
                Id = 1,
                Email = "summary-owner@example.com",
                DisplayName = "Summary Owner",
                PasswordHash = "unused",
            });
            await db.SaveChangesAsync();
        }

        app.UseAuthentication();
        app.UseMiddleware<ApiTokenAuthMiddleware>();
        app.UseMiddleware<ApiTokenScopeMiddleware>();
        app.UseAuthorization();
        app.MapPeriodSummaryEndpoints();
        app.MapSnapshotEndpoints();
        await app.StartAsync();
        return new TestApp(app, connection, clock);
    }

    /// <summary>保存測試 host、SQLite connection 與可控時間。</summary>
    private sealed record TestApp(WebApplication App, SqliteConnection Connection, MutableTimeProvider Clock)
        : IAsyncDisposable
    {
        /// <summary>寫入報告列；ID 依傳入順序遞增。</summary>
        public async Task SeedAsync(params PeriodSummaryReport[] reports)
        {
            foreach (var report in reports)
            {
                using var scope = App.Services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                db.PeriodSummaryReports.Add(report);
                await db.SaveChangesAsync();
            }
        }

        /// <summary>以 browser owner 身分讀取 JSON。</summary>
        public Task<JsonElement> GetJsonAsync(string url)
            => App.GetTestClient().GetFromJsonAsync<JsonElement>(url);

        /// <summary>建立帶有指定 scope API token 的 client。</summary>
        public async Task<HttpClient> CreateTokenClient(string scope)
        {
            var token = "oc_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
            using var serviceScope = App.Services.CreateScope();
            var db = serviceScope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.ApiTokens.Add(new ApiToken
            {
                UserId = 1,
                Name = scope,
                TokenHash = BCrypt.Net.BCrypt.HashPassword(token),
                Prefix = token[..12],
                Scopes = JsonSerializer.Serialize(new[] { scope }),
                CreatedAt = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
            var client = App.GetTestClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return client;
        }

        /// <summary>釋放測試 host 與資料庫連線。</summary>
        public async ValueTask DisposeAsync()
        {
            await App.DisposeAsync();
            await Connection.DisposeAsync();
        }
    }

    /// <summary>可在測試中推進的時間來源。</summary>
    private sealed class MutableTimeProvider : TimeProvider
    {
        public DateTime UtcNow { get; set; }

        /// <summary>回傳測試指定的 UTC 時間。</summary>
        public override DateTimeOffset GetUtcNow() => new(UtcNow, TimeSpan.Zero);
    }

    /// <summary>預設視為 browser owner；帶 X-Anonymous header 的 request 視為匿名。</summary>
    private sealed class TestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "PeriodSummaryTest";

        /// <summary>依 request header 建立 owner principal 或匿名結果。</summary>
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (Request.Headers.ContainsKey("X-Anonymous"))
                return Task.FromResult(AuthenticateResult.NoResult());
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "1")], SchemeName);
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
        }
    }
}
