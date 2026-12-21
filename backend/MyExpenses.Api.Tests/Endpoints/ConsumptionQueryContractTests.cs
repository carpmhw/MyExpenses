using System.Net;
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

public class ConsumptionQueryContractTests
{
    /// <summary>驗證重新命名的生活分類仍排除描述中的卡費，但備註關鍵字不影響消費或卡費原始查詢。</summary>
    [Fact]
    public async Task GetConsumption_RepaymentPredicateUsesSystemCodeAndDescriptionOnly()
    {
        await using var app = await CreateAppAsync();
        var living = await app.SeedCategoryAsync("生活", "living");
        var notesOnly = await app.SeedOrdinaryExpenseAsync(100m, new DateOnly(2026, 9, 5), "日用品", living, "信用卡帳單");
        var repayment = await app.SeedOrdinaryExpenseAsync(3000m, new DateOnly(2026, 9, 5), "九月信用卡帳單", living);
        var other = await app.SeedOrdinaryExpenseAsync(200m, new DateOnly(2026, 9, 5), "信用卡帳單", app.CategoryId);
        await app.SeedTransactionAsync(900m, new DateOnly(2026, 9, 5), "信用卡帳單", living, TransactionType.Income);
        await app.RenameCategoryAsync(living, "重新命名的生活分類");

        var consumption = await app.Client.GetAsync("/api/consumption?startDate=2026-09-01&endDate=2026-09-30");
        Assert.Equal(HttpStatusCode.OK, consumption.StatusCode);
        using var body = JsonDocument.Parse(await consumption.Content.ReadAsStringAsync());
        Assert.Equal(300m, body.RootElement.GetProperty("summary").GetProperty("totalAmount").GetDecimal());
        Assert.Equal(new[] { other, notesOnly }, body.RootElement.GetProperty("items").EnumerateArray()
            .Select(item => item.GetProperty("sourceId").GetInt32()).ToArray());

        var raw = await app.Client.GetAsync("/api/transactions?startDate=2026-09-01&endDate=2026-09-30&repaymentOnly=true");
        Assert.Equal(HttpStatusCode.OK, raw.StatusCode);
        using var rawBody = JsonDocument.Parse(await raw.Content.ReadAsStringAsync());
        Assert.Equal(repayment, Assert.Single(rawBody.RootElement.GetProperty("items").EnumerateArray()).GetProperty("id").GetInt32());
        Assert.Equal(3000m, rawBody.RootElement.GetProperty("summary").GetProperty("totalExpense").GetDecimal());
    }

    /// <summary>驗證信用消費不受付款狀態、付款日期及本期到期的期間外分期影響，查詢也不改動付款。</summary>
    [Fact]
    public async Task GetConsumption_IsIndependentOfPaidStateAndDoesNotMutatePayments()
    {
        await using var app = await CreateAppAsync();
        await using var scope = app.App.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var service = new InstallmentCommandService(db, scope.ServiceProvider.GetRequiredService<TimeZoneService>());
        foreach (var date in new[] { new DateOnly(2026, 9, 5), new DateOnly(2026, 8, 5) })
        {
            await service.CreateStandaloneInstallmentAsync(new MyExpenses.Api.Models.Requests.CreateStandaloneInstallmentRequest
            {
                CardId = app.CardId, TotalAmount = 1200m, Periods = 3,
                PurchaseDate = date, Description = "付款獨立性",
            }, Guid.NewGuid().ToString());
        }
        db.ChangeTracker.Clear();
        Assert.Equal(6, await db.InstallmentPayments.CountAsync());
        foreach (var paid in new[] { false, true, false })
        {
            var payments = await db.InstallmentPayments.ToListAsync();
            foreach (var payment in payments)
            {
                payment.IsPaid = paid;
                payment.PaidDate = paid ? new DateOnly(2026, 9, 10) : null;
                payment.DueDate = new DateOnly(2026, 9, 15);
            }
            await db.SaveChangesAsync();
            var before = JsonSerializer.Serialize(payments.OrderBy(item => item.Id).Select(item =>
                new { item.Id, item.Amount, item.DueDate, item.IsPaid, item.PaidDate }));

            var response = await app.Client.GetAsync("/api/consumption?startDate=2026-09-01&endDate=2026-09-30");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal(1200m, body.RootElement.GetProperty("summary").GetProperty("totalAmount").GetDecimal());
            Assert.Equal(1, body.RootElement.GetProperty("total").GetInt32());
            Assert.Equal(1200m, Assert.Single(body.RootElement.GetProperty("items").EnumerateArray()).GetProperty("amount").GetDecimal());
            db.ChangeTracker.Clear();
            var after = await db.InstallmentPayments.OrderBy(item => item.Id).Select(item =>
                new { item.Id, item.Amount, item.DueDate, item.IsPaid, item.PaidDate }).ToListAsync();
            Assert.Equal(before, JsonSerializer.Serialize(after));
        }
    }

    /// <summary>
    /// 驗證查餐飲時合併一般 150 與已分類刷卡 500 共 650，另揭露未分類刷卡 1 筆 200 不在分類內；
    /// 不依描述推測分類，未限定分類時未分類已含在總額內。
    /// </summary>
    [Fact]
    public async Task GetConsumption_CategoryFilterMergesCategorizedCreditAndDisclosesUncategorized()
    {
        await using var app = await CreateAppAsync();
        var meal = await app.SeedCategoryAsync("飲食", "meal");
        var ordinaryMeal = await app.SeedOrdinaryExpenseAsync(150m, new DateOnly(2026, 9, 5), "午餐", meal);
        var creditMeal = await app.SeedInstallmentAsync(500m, 2, new DateOnly(2026, 9, 6), "聚餐", meal);
        await app.SeedInstallmentAsync(200m, 1, new DateOnly(2026, 9, 7), "晚餐餐廳");
        await app.SeedInstallmentAsync(300m, 1, new DateOnly(2026, 9, 8), "加油", app.CategoryId);
        await app.SeedOrdinaryExpenseAsync(50m, new DateOnly(2026, 9, 9), "雜支");

        using var dining = await GetJsonAsync(app, $"startDate=2026-09-01&endDate=2026-09-30&categoryId={meal}");
        Assert.Equal(new[] { $"credit_card:{creditMeal}", $"ordinary:{ordinaryMeal}" }, ReadItemKeys(dining));
        AssertSummary(dining, 650m, 150m, 500m, 2);
        AssertUncategorized(dining, 1, 200m);
        var coverage = dining.RootElement.GetProperty("coverage");
        Assert.True(coverage.GetProperty("creditCardCategoriesAvailable").GetBoolean());
        Assert.Contains("未分類", coverage.GetProperty("categoryNote").GetString());
        var creditItem = dining.RootElement.GetProperty("items")[0];
        Assert.Equal(meal, creditItem.GetProperty("categoryId").GetInt32());
        Assert.Equal("飲食", creditItem.GetProperty("categoryName").GetString());
        Assert.Equal("meal", creditItem.GetProperty("categorySystemCode").GetString());

        using var all = await GetJsonAsync(app, "startDate=2026-09-01&endDate=2026-09-30");
        AssertSummary(all, 1200m, 200m, 1000m, 5);
        AssertUncategorized(all, 1, 200m);

        using var creditOnly = await GetJsonAsync(app, $"startDate=2026-09-01&endDate=2026-09-30&source=credit_card&categoryId={meal}");
        Assert.Equal(new[] { $"credit_card:{creditMeal}" }, ReadItemKeys(creditOnly));
        AssertSummary(creditOnly, 500m, 0m, 500m, 1);
        AssertUncategorized(creditOnly, 1, 200m);

        using var ordinaryOnly = await GetJsonAsync(app, $"startDate=2026-09-01&endDate=2026-09-30&source=ordinary&categoryId={meal}");
        Assert.Equal(new[] { $"ordinary:{ordinaryMeal}" }, ReadItemKeys(ordinaryOnly));
        AssertSummary(ordinaryOnly, 150m, 150m, 0m, 1);
        AssertUncategorized(ordinaryOnly, 0, 0m);

        var unused = await app.SeedCategoryAsync("教育", "education");
        using var empty = await GetJsonAsync(app, $"startDate=2026-09-01&endDate=2026-09-30&source=credit_card&categoryId={unused}");
        Assert.Empty(ReadItemKeys(empty));
        AssertSummary(empty, 0m, 0m, 0m, 0);
        AssertUncategorized(empty, 1, 200m);
    }

    /// <summary>驗證未分類涵蓋依相同日期、來源、搜尋與去重條件計算，在分類篩選與分頁前統計。</summary>
    [Fact]
    public async Task GetConsumption_UncategorizedCoverageFollowsFiltersBeforeCategoryAndPaging()
    {
        await using var app = await CreateAppAsync();
        var meal = await app.SeedCategoryAsync("飲食", "meal");
        for (var day = 1; day <= 25; day++)
            await app.SeedInstallmentAsync(10m, 1, new DateOnly(2026, 9, day), day % 2 == 0 ? "Coffee 未分類" : "其他未分類");
        await app.SeedInstallmentAsync(999m, 1, new DateOnly(2026, 10, 1), "Coffee 期間外");
        await app.SeedInstallmentAsync(70m, 1, new DateOnly(2026, 9, 3), "coffee 已分類", meal);
        await app.SeedLinkedInstallmentAsync(40m, new DateOnly(2026, 9, 4), new DateOnly(2026, 9, 4), "COFFEE 歷史關聯");

        using var page2 = await GetJsonAsync(app, "startDate=2026-09-01&endDate=2026-09-30&page=2&pageSize=20");
        AssertUncategorized(page2, 26, 290m);
        Assert.Equal(7, page2.RootElement.GetProperty("items").GetArrayLength());

        using var search = await GetJsonAsync(app, $"startDate=2026-09-01&endDate=2026-09-30&search=coffee&categoryId={meal}&page=3&pageSize=1");
        AssertSummary(search, 70m, 0m, 70m, 1);
        AssertUncategorized(search, 13, 160m);
        Assert.Empty(ReadItemKeys(search));
    }

    /// <summary>驗證 source=credit_card 搭配 0 或負數分類仍回 400 分類參數錯誤。</summary>
    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    public async Task GetConsumption_RejectsInvalidCategoryForCreditSource(string categoryId)
    {
        await using var app = await CreateAppAsync();
        var response = await app.Client.GetAsync(
            $"/api/consumption?startDate=2026-09-01&endDate=2026-09-30&source=credit_card&categoryId={categoryId}");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>驗證分類識別碼格式錯誤時回傳 400，而非成功的空集合。</summary>
    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("abc")]
    [InlineData("2147483648")]
    public async Task GetConsumption_RejectsInvalidCategoryId(string categoryId)
    {
        await using var app = await CreateAppAsync();
        var response = await app.Client.GetAsync(
            $"/api/consumption?startDate=2026-09-01&endDate=2026-09-30&categoryId={categoryId}");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>驗證極大頁碼不會溢位回到第一頁，完整摘要仍保持不變。</summary>
    [Theory]
    [InlineData(2147483647, 100)]
    [InlineData(1073741825, 4)]
    public async Task GetConsumption_LargePageReturnsEmptyWithoutOverflow(int page, int pageSize)
    {
        await using var app = await CreateAppAsync();
        await app.SeedOrdinaryExpenseAsync(100m, new DateOnly(2026, 9, 5), "測試分頁");
        var response = await app.Client.GetAsync(
            $"/api/consumption?startDate=2026-09-01&endDate=2026-09-30&page={page}&pageSize={pageSize}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Empty(body.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal(1, body.RootElement.GetProperty("total").GetInt32());
        Assert.Equal(100m, body.RootElement.GetProperty("summary").GetProperty("totalAmount").GetDecimal());
    }

    /// <summary>驗證同日跨來源及相同數值識別碼的排序，在跨頁與重複查詢時保持穩定。</summary>
    [Fact]
    public async Task GetConsumption_PaginatesWithStableSourceAwareOrdering()
    {
        await using var app = await CreateAppAsync();
        await app.SeedOrdinaryExpenseAsync(10m, new DateOnly(2026, 9, 5), "普通一");
        await app.SeedOrdinaryExpenseAsync(20m, new DateOnly(2026, 9, 5), "普通二");
        await app.SeedInstallmentAsync(30m, 1, new DateOnly(2026, 9, 5), "信用一");
        await app.SeedInstallmentAsync(40m, 1, new DateOnly(2026, 9, 5), "信用二");
        await app.SeedOrdinaryExpenseAsync(50m, new DateOnly(2026, 9, 6), "最新");
        var expected = new[] { "ordinary:3", "credit_card:2", "credit_card:1", "ordinary:2", "ordinary:1" };
        for (var repeat = 0; repeat < 2; repeat++)
        {
            var actual = new List<string>();
            for (var page = 1; page <= 3; page++)
            {
                var response = await app.Client.GetAsync(
                    $"/api/consumption?startDate=2026-09-01&endDate=2026-09-30&page={page}&pageSize=2");
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                actual.AddRange(body.RootElement.GetProperty("items").EnumerateArray().Select(item =>
                    $"{item.GetProperty("sourceType").GetString()}:{item.GetProperty("sourceId").GetInt32()}"));
                Assert.Equal(150m, body.RootElement.GetProperty("summary").GetProperty("totalAmount").GetDecimal());
            }
            Assert.Equal(expected, actual);
        }
    }

    /// <summary>驗證消費查詢按購買日把普通支出與信用卡總額合併。</summary>
    [Fact]
    public async Task GetConsumption_CombinesOrdinaryAndCreditPurchaseFullAmount()
    {
        await using var app = await CreateAppAsync();
        await app.SeedOrdinaryExpenseAsync(150m, new DateOnly(2026, 9, 5), "現金午餐");
        await app.SeedInstallmentAsync(24000m, 12, new DateOnly(2026, 9, 5), "刷卡手機");

        var response = await app.Client.GetAsync(
            "/api/consumption?startDate=2026-09-01&endDate=2026-09-30");

        Assert.True(response.StatusCode == HttpStatusCode.OK,
            $"Expected OK, got {response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var summary = body.RootElement.GetProperty("summary");
        Assert.Equal(24150m, summary.GetProperty("totalAmount").GetDecimal());
        Assert.Equal(150m, summary.GetProperty("ordinaryAmount").GetDecimal());
        Assert.Equal(24000m, summary.GetProperty("creditCardAmount").GetDecimal());
        Assert.Equal(2, summary.GetProperty("count").GetInt32());
    }

    /// <summary>驗證卡費繳款排除於消費，且期間外分期不受本期未付款影響。</summary>
    [Fact]
    public async Task GetConsumption_ExcludesCardRepaymentAndOutOfPeriodInstallment()
    {
        await using var app = await CreateAppAsync();
        var livingCategoryId = await app.SeedCategoryAsync("生活", "living");
        await app.SeedOrdinaryExpenseAsync(100m, new DateOnly(2026, 9, 5), "生活用品");
        await app.SeedOrdinaryExpenseAsync(
            3000m,
            new DateOnly(2026, 9, 6),
            "信用卡帳單 9 月",
            livingCategoryId);
        await app.SeedInstallmentAsync(3000m, 3, new DateOnly(2026, 8, 20), "八月刷卡");

        var response = await app.Client.GetAsync(
            "/api/consumption?startDate=2026-09-01&endDate=2026-09-30");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var summary = body.RootElement.GetProperty("summary");
        Assert.Equal(100m, summary.GetProperty("totalAmount").GetDecimal());
        Assert.Equal(1, summary.GetProperty("count").GetInt32());
    }

    /// <summary>驗證歷史複合交易依明確關聯去重且信用端以購買日認列。</summary>
    [Fact]
    public async Task GetConsumption_DeduplicatesLinkedTransactionBeforeDateFiltering()
    {
        await using var app = await CreateAppAsync();
        var linked = await app.SeedLinkedInstallmentAsync(
            500m,
            new DateOnly(2026, 10, 5),
            new DateOnly(2026, 9, 28),
            "歷史複合");

        var september = await app.Client.GetAsync(
            "/api/consumption?startDate=2026-09-01&endDate=2026-09-30");
        var october = await app.Client.GetAsync(
            "/api/consumption?startDate=2026-10-01&endDate=2026-10-31");

        Assert.Equal(0m, await ReadSummaryAmountAsync(september));
        Assert.Equal(500m, await ReadSummaryAmountAsync(october));
        await app.DeleteInstallmentAsync(linked.InstallmentId);
        var afterDelete = await app.Client.GetAsync(
            "/api/consumption?startDate=2026-09-01&endDate=2026-09-30");
        Assert.Equal(500m, await ReadSummaryAmountAsync(afterDelete));
    }

    /// <summary>驗證普通關聯端軟刪除不會讓仍存在的信用消費消失，且 ordinary filter 不會回補關聯端。</summary>
    [Fact]
    public async Task GetConsumption_PreservesCreditAfterLinkedTransactionSoftDelete()
    {
        await using var app = await CreateAppAsync();
        var linked = await app.SeedLinkedInstallmentAsync(
            800m,
            new DateOnly(2026, 9, 5),
            new DateOnly(2026, 9, 5),
            "關聯手機");
        await app.SoftDeleteTransactionAsync(linked.TransactionId);

        var credit = await app.Client.GetAsync(
            "/api/consumption?startDate=2026-09-01&endDate=2026-09-30&source=credit_card");
        var ordinary = await app.Client.GetAsync(
            $"/api/consumption?startDate=2026-09-01&endDate=2026-09-30&source=ordinary&categoryId={app.CategoryId}&search=關聯手機");

        Assert.Equal(800m, await ReadSummaryAmountAsync(credit));
        Assert.Equal(0m, await ReadSummaryAmountAsync(ordinary));
    }

    /// <summary>驗證無明確關聯的相同金額紀錄仍各自計入，空集合也保留完整期間 metadata。</summary>
    [Fact]
    public async Task GetConsumption_PreservesUnrelatedEqualRecordsAndEmptyMetadata()
    {
        await using var app = await CreateAppAsync();
        await app.SeedOrdinaryExpenseAsync(500m, new DateOnly(2026, 9, 5), "相同消費");
        await app.SeedInstallmentAsync(500m, 1, new DateOnly(2026, 9, 5), "相同消費");

        var both = await app.Client.GetAsync(
            "/api/consumption?startDate=2026-09-01&endDate=2026-09-30");
        Assert.Equal(1000m, await ReadSummaryAmountAsync(both));

        var empty = await app.Client.GetAsync(
            "/api/consumption?startDate=2026-10-01&endDate=2026-10-31");
        using var emptyBody = JsonDocument.Parse(await empty.Content.ReadAsStringAsync());
        Assert.Equal(0, emptyBody.RootElement.GetProperty("total").GetInt32());
        Assert.Equal("2026-10-01", emptyBody.RootElement.GetProperty("period").GetProperty("startDate").GetString());
        Assert.Equal(0m, emptyBody.RootElement.GetProperty("summary").GetProperty("totalAmount").GetDecimal());
    }

    /// <summary>驗證消費查詢回傳完整集合摘要、coverage 與參數錯誤。</summary>
    [Fact]
    public async Task GetConsumption_ReturnsCompleteSummaryAndValidatesFilters()
    {
        await using var app = await CreateAppAsync();
        await app.SeedOrdinaryExpenseAsync(100m, new DateOnly(2026, 9, 1), "第一筆");
        await app.SeedOrdinaryExpenseAsync(200m, new DateOnly(2026, 9, 2), "第二筆");
        await app.SeedOrdinaryExpenseAsync(300m, new DateOnly(2026, 9, 3), "第三筆");

        var paged = await app.Client.GetAsync(
            "/api/consumption?startDate=2026-09-01&endDate=2026-09-30&page=1&pageSize=1");
        Assert.Equal(HttpStatusCode.OK, paged.StatusCode);
        using (var body = JsonDocument.Parse(await paged.Content.ReadAsStringAsync()))
        {
            Assert.Equal(1, body.RootElement.GetProperty("items").GetArrayLength());
            Assert.Equal(3, body.RootElement.GetProperty("total").GetInt32());
            Assert.Equal(600m, body.RootElement.GetProperty("summary").GetProperty("totalAmount").GetDecimal());
            Assert.True(body.RootElement.GetProperty("coverage").GetProperty("creditCardCategoriesAvailable").GetBoolean());
        }

        var invalidSource = await app.Client.GetAsync(
            "/api/consumption?startDate=2026-09-01&endDate=2026-09-30&source=unknown");
        var missingDate = await app.Client.GetAsync("/api/consumption?startDate=2026-09-01");
        var creditCategory = await app.Client.GetAsync(
            $"/api/consumption?startDate=2026-09-01&endDate=2026-09-30&source=credit_card&categoryId={app.CategoryId}");

        Assert.Equal(HttpStatusCode.BadRequest, invalidSource.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, missingDate.StatusCode);
        Assert.Equal(HttpStatusCode.OK, creditCategory.StatusCode);
    }

    /// <summary>驗證信用卡來源可查詢描述，且多重歷史關聯會回傳資料品質警告。</summary>
    [Fact]
    public async Task GetConsumption_SearchesCreditDescriptionAndReportsMultipleLinks()
    {
        await using var app = await CreateAppAsync();
        var linked = await app.SeedLinkedInstallmentAsync(
            600m,
            new DateOnly(2026, 9, 5),
            new DateOnly(2026, 9, 5),
            "手機分期");
        await app.SeedInstallmentForExistingTransactionAsync(
            linked.TransactionId,
            700m,
            new DateOnly(2026, 9, 5),
            "另一筆關聯");

        var response = await app.Client.GetAsync(
            "/api/consumption?startDate=2026-09-01&endDate=2026-09-30&source=credit_card&search=手機");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(1, body.RootElement.GetProperty("items").GetArrayLength());
        Assert.Equal(600m, body.RootElement.GetProperty("summary").GetProperty("totalAmount").GetDecimal());
        Assert.NotEmpty(body.RootElement.GetProperty("warnings").EnumerateArray());
    }

    /// <summary>驗證收入、軟刪除與卡費 predicate 邊界不會污染 consumption。</summary>
    [Fact]
    public async Task GetConsumption_ExcludesIncomeDeletedAndNotesOnlyRepaymentMarker()
    {
        await using var app = await CreateAppAsync();
        var livingCategoryId = await app.SeedCategoryAsync("原生活名稱", "living");
        await app.SeedOrdinaryExpenseAsync(100m, new DateOnly(2026, 9, 5), "生活用品", livingCategoryId);
        await app.SeedOrdinaryExpenseAsync(
            50m,
            new DateOnly(2026, 9, 5),
            "備註含關鍵字",
            app.CategoryId,
            "信用卡帳單");
        await app.SeedTransactionAsync(
            999m,
            new DateOnly(2026, 9, 5),
            "薪資",
            app.CategoryId,
            TransactionType.Income);
        var deletedId = await app.SeedOrdinaryExpenseAsync(
            777m,
            new DateOnly(2026, 9, 5),
            "已刪除",
            app.CategoryId);
        await app.SoftDeleteTransactionAsync(deletedId);
        await app.RenameCategoryAsync(livingCategoryId, "生活重新命名");

        var response = await app.Client.GetAsync(
            "/api/consumption?startDate=2026-09-01&endDate=2026-09-30");

        Assert.Equal(150m, await ReadSummaryAmountAsync(response));
    }

    /// <summary>驗證資料超過單頁時 summary 仍涵蓋完整篩選集合。</summary>
    [Fact]
    public async Task GetConsumption_SummarizesOneHundredTwentyFiveRecordsAcrossPages()
    {
        await using var app = await CreateAppAsync();
        await app.SeedOrdinaryExpensesAsync(125, new DateOnly(2026, 9, 5));

        var response = await app.Client.GetAsync(
            "/api/consumption?startDate=2026-09-01&endDate=2026-09-30&page=2&pageSize=20");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(20, body.RootElement.GetProperty("items").GetArrayLength());
        Assert.Equal(125, body.RootElement.GetProperty("total").GetInt32());
        Assert.Equal(125, body.RootElement.GetProperty("summary").GetProperty("count").GetInt32());
        Assert.Equal(1250m, body.RootElement.GetProperty("summary").GetProperty("totalAmount").GetDecimal());
    }

    /// <summary>驗證歷史關聯端跨月時，普通交易在任何期間與來源篩選下都不會回補，信用端保留關聯識別碼。</summary>
    [Fact]
    public async Task GetConsumption_LinkedTransactionStaysExcludedAcrossPeriodsAndSources()
    {
        await using var app = await CreateAppAsync();
        var linked = await app.SeedLinkedInstallmentAsync(
            500m,
            new DateOnly(2026, 10, 5),
            new DateOnly(2026, 9, 28),
            "跨月複合");

        foreach (var query in new[]
        {
            "startDate=2026-09-01&endDate=2026-09-30",
            "startDate=2026-09-01&endDate=2026-09-30&source=ordinary",
            $"startDate=2026-09-01&endDate=2026-09-30&source=ordinary&categoryId={app.CategoryId}&search=跨月",
        })
        {
            using var body = await GetJsonAsync(app, query);
            Assert.Equal(0, body.RootElement.GetProperty("total").GetInt32());
        }

        using var october = await GetJsonAsync(app, "startDate=2026-09-01&endDate=2026-10-31");
        var item = Assert.Single(october.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal("credit_card", item.GetProperty("sourceType").GetString());
        Assert.Equal(linked.InstallmentId, item.GetProperty("sourceId").GetInt32());
        Assert.Equal(linked.TransactionId, item.GetProperty("transactionId").GetInt32());
        Assert.Equal("2026-10-05", item.GetProperty("date").GetString());
    }

    /// <summary>驗證多重關聯警告依全域資料產生，不受期間、來源、分類或搜尋影響，且內容與順序固定。</summary>
    [Fact]
    public async Task GetConsumption_ReportsGlobalMultipleLinkWarningsRegardlessOfFilters()
    {
        await using var app = await CreateAppAsync();
        var first = await app.SeedLinkedInstallmentAsync(600m, new DateOnly(2025, 1, 5), new DateOnly(2025, 1, 5), "舊關聯");
        var second = await app.SeedLinkedInstallmentAsync(700m, new DateOnly(2025, 2, 5), new DateOnly(2025, 2, 5), "另一關聯");
        await app.SeedInstallmentForExistingTransactionAsync(second.TransactionId, 10m, new DateOnly(2025, 2, 6), "重複二");
        await app.SeedInstallmentForExistingTransactionAsync(first.TransactionId, 20m, new DateOnly(2025, 1, 6), "重複一");
        await app.SeedInstallmentForExistingTransactionAsync(first.TransactionId, 30m, new DateOnly(2025, 1, 7), "重複一之二");
        await app.SeedLinkedInstallmentAsync(800m, new DateOnly(2025, 3, 5), new DateOnly(2025, 3, 5), "單一關聯");
        await app.SoftDeleteTransactionAsync(first.TransactionId);
        var expected = new[]
        {
            $"Transaction {first.TransactionId} is referenced by multiple installment records",
            $"Transaction {second.TransactionId} is referenced by multiple installment records",
        };

        foreach (var query in new[]
        {
            "startDate=2026-09-01&endDate=2026-09-30",
            "startDate=2026-09-01&endDate=2026-09-30&source=ordinary",
            "startDate=2026-09-01&endDate=2026-09-30&source=credit_card&search=不存在",
            $"startDate=2025-01-01&endDate=2025-12-31&categoryId={app.CategoryId}&page=99",
        })
        {
            using var body = await GetJsonAsync(app, query);
            Assert.Equal(expected, body.RootElement.GetProperty("warnings").EnumerateArray()
                .Select(warning => warning.GetString()).ToArray());
        }
    }

    /// <summary>驗證搜尋以修剪後文字做不分大小寫比對，普通端涵蓋描述與備註，信用端只比對描述。</summary>
    [Fact]
    public async Task GetConsumption_SearchIsTrimmedCaseInsensitiveAndSourceAware()
    {
        await using var app = await CreateAppAsync();
        var description = await app.SeedOrdinaryExpenseAsync(10m, new DateOnly(2026, 9, 1), "Morning COFFEE");
        var notes = await app.SeedOrdinaryExpenseAsync(20m, new DateOnly(2026, 9, 2), "早餐", app.CategoryId, "with coffee beans");
        var credit = await app.SeedInstallmentAsync(30m, 1, new DateOnly(2026, 9, 3), "CoFfEe 機");
        await app.SeedOrdinaryExpenseAsync(40m, new DateOnly(2026, 9, 4), "茶飲");
        await app.SeedInstallmentAsync(50m, 1, new DateOnly(2026, 9, 5), "其他刷卡");

        using var body = await GetJsonAsync(app, "startDate=2026-09-01&endDate=2026-09-30&search=%20%20cOfFeE%20");

        Assert.Equal(
            new[] { $"credit_card:{credit}", $"ordinary:{notes}", $"ordinary:{description}" },
            ReadItemKeys(body));
        Assert.Equal("cOfFeE", body.RootElement.GetProperty("filters").GetProperty("search").GetString());
        var summary = body.RootElement.GetProperty("summary");
        Assert.Equal(60m, summary.GetProperty("totalAmount").GetDecimal());
        Assert.Equal(30m, summary.GetProperty("ordinaryAmount").GetDecimal());
        Assert.Equal(30m, summary.GetProperty("creditCardAmount").GetDecimal());

        using var chinese = await GetJsonAsync(app, "startDate=2026-09-01&endDate=2026-09-30&search=茶");
        Assert.Single(chinese.RootElement.GetProperty("items").EnumerateArray());
        using var blank = await GetJsonAsync(app, "startDate=2026-09-01&endDate=2026-09-30&search=%20%20");
        Assert.Equal(5, blank.RootElement.GetProperty("total").GetInt32());
        Assert.Equal(JsonValueKind.Null, blank.RootElement.GetProperty("filters").GetProperty("search").ValueKind);
    }

    /// <summary>驗證卡費繳款在搜尋、來源與分類篩選下都不會進入消費結果。</summary>
    [Fact]
    public async Task GetConsumption_ExcludesRepaymentUnderEveryFilter()
    {
        await using var app = await CreateAppAsync();
        var living = await app.SeedCategoryAsync("生活", "living");
        var kept = await app.SeedOrdinaryExpenseAsync(100m, new DateOnly(2026, 9, 5), "信用卡年費", living);
        await app.SeedOrdinaryExpenseAsync(3000m, new DateOnly(2026, 9, 6), "繳信用卡帳單", living);

        foreach (var query in new[]
        {
            "startDate=2026-09-01&endDate=2026-09-30&search=信用卡",
            "startDate=2026-09-01&endDate=2026-09-30&source=ordinary",
            $"startDate=2026-09-01&endDate=2026-09-30&categoryId={living}",
        })
        {
            using var body = await GetJsonAsync(app, query);
            Assert.Equal(new[] { $"ordinary:{kept}" }, ReadItemKeys(body));
            Assert.Equal(100m, body.RootElement.GetProperty("summary").GetProperty("totalAmount").GetDecimal());
        }
    }

    /// <summary>驗證摘要以 decimal 精確累計小數，不產生二進位浮點誤差，且各來源小計一致。</summary>
    [Fact]
    public async Task GetConsumption_SummaryUsesExactDecimalArithmetic()
    {
        await using var app = await CreateAppAsync();
        foreach (var amount in new[] { 0.1m, 0.2m, 33.33m })
            await app.SeedOrdinaryExpenseAsync(amount, new DateOnly(2026, 9, 5), "小數");
        await app.SeedInstallmentAsync(66.67m, 1, new DateOnly(2026, 9, 5), "小數刷卡");
        await app.SeedInstallmentAsync(0.01m, 1, new DateOnly(2026, 9, 6), "一分");

        using var body = await GetJsonAsync(app, "startDate=2026-09-01&endDate=2026-09-30&pageSize=1");

        var summary = body.RootElement.GetProperty("summary");
        Assert.Equal("100.31", summary.GetProperty("totalAmount").GetRawText());
        Assert.Equal("33.63", summary.GetProperty("ordinaryAmount").GetRawText());
        Assert.Equal("66.68", summary.GetProperty("creditCardAmount").GetRawText());
        Assert.Equal(5, summary.GetProperty("count").GetInt32());
        Assert.Equal(5, body.RootElement.GetProperty("total").GetInt32());
    }

    /// <summary>驗證普通與信用卡項目逐欄輸出，包含分類、付款方式、卡片與空值欄位。</summary>
    [Fact]
    public async Task GetConsumption_ReturnsEveryItemFieldForBothSources()
    {
        await using var app = await CreateAppAsync();
        var ordinary = await app.SeedOrdinaryExpenseAsync(123.45m, new DateOnly(2026, 9, 5), "午餐", app.CategoryId, "同事聚餐");
        var credit = await app.SeedInstallmentAsync(999.99m, 3, new DateOnly(2026, 9, 5), "家電");

        using var body = await GetJsonAsync(app, "startDate=2026-09-01&endDate=2026-09-30");

        var items = body.RootElement.GetProperty("items").EnumerateArray().Select(item => item.GetRawText()).ToArray();
        Assert.Equal(
            $$"""{"sourceType":"credit_card","sourceId":{{credit}},"date":"2026-09-05","amount":999.99,"description":"家電","notes":null,"categoryId":null,"categoryName":null,"categorySystemCode":null,"paymentMethodId":null,"paymentMethodName":null,"card":{"id":{{app.CardId}},"bankName":"測試銀行","lastFourDigits":"1234"},"transactionId":null}""",
            items[0]);
        Assert.Equal(
            $$"""{"sourceType":"ordinary","sourceId":{{ordinary}},"date":"2026-09-05","amount":123.45,"description":"午餐","notes":"同事聚餐","categoryId":{{app.CategoryId}},"categoryName":"其他","categorySystemCode":"other-expense","paymentMethodId":{{app.CashPaymentMethodId}},"paymentMethodName":"現金","card":null,"transactionId":{{ordinary}}}""",
            items[1]);
        Assert.Equal(2, items.Length);
    }

    /// <summary>驗證查詢遵循已取消的 token，不會繼續讀取資料。</summary>
    [Fact]
    public async Task QueryAsync_HonorsCancelledToken()
    {
        await using var app = await CreateAppAsync();
        await app.SeedOrdinaryExpenseAsync(100m, new DateOnly(2026, 9, 5), "取消測試");
        await using var scope = app.App.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<ConsumptionQueryService>();
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.QueryAsync(
            new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 30), null, null, null, null, null, cancellation.Token));
    }

    /// <summary>
    /// 驗證整次查詢共用同一快照：第一條 SQL 完成後另一連線嘗試寫入，必須等到查詢結束才能提交，
    /// 因此本次回應的項目、總數與摘要彼此一致，下一次查詢才看得到新資料。
    /// </summary>
    [Fact]
    public async Task QueryAsync_KeepsOneSnapshotWhileConcurrentWriteWaits()
    {
        var path = Path.Combine(Path.GetTempPath(), $"consumption-snapshot-{Guid.NewGuid():N}.db");
        var connectionString = $"Data Source={path};Pooling=False";
        try
        {
            var plainOptions = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connectionString).Options;
            int categoryId;
            int cardId;
            await using (var setup = new AppDbContext(plainOptions))
            {
                await setup.Database.EnsureCreatedAsync();
                var category = new Category { Name = "其他", Type = CategoryType.Expense, SystemCode = "other-expense" };
                var card = new CreditCard { BankName = "測試銀行", LastFourDigits = "1234", StatementDay = 15, DueDay = 23 };
                setup.AddRange(category, card);
                await setup.SaveChangesAsync();
                setup.Transactions.Add(new Transaction { Type = TransactionType.Expense, Amount = 100m, Date = new DateOnly(2026, 9, 5), Description = "既有", CategoryId = category.Id });
                setup.Installments.Add(new Installment { CardId = card.Id, TotalAmount = 200m, Periods = 1, PerPeriod = 200m, PurchaseDate = new DateOnly(2026, 9, 6), Description = "既有刷卡" });
                await setup.SaveChangesAsync();
                (categoryId, cardId) = (category.Id, card.Id);
            }

            var interceptor = new ConcurrentWriteInterceptor(() =>
            {
                using var writer = new AppDbContext(plainOptions);
                writer.Transactions.Add(new Transaction { Type = TransactionType.Expense, Amount = 50m, Date = new DateOnly(2026, 9, 7), Description = "並行寫入", CategoryId = categoryId });
                writer.Installments.Add(new Installment { CardId = cardId, TotalAmount = 70m, Periods = 1, PerPeriod = 70m, PurchaseDate = new DateOnly(2026, 9, 8), Description = "並行刷卡" });
                writer.SaveChanges();
            });
            await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(connectionString)
                .AddInterceptors(interceptor)
                .Options);
            var service = new ConsumptionQueryService(db, new TimeZoneService(
                Microsoft.Extensions.Options.Options.Create(new TimeZoneOptions { Default = "Asia/Taipei" })));

            var during = await service.QueryAsync(new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 30), null, null, null, 1, 1);
            Assert.True(interceptor.WriteWasBlocked);
            await interceptor.WriteTask!;
            var after = await service.QueryAsync(new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 30), null, null, null, 1, 1);

            Assert.Equal((2, 300m, 100m, 200m), (during.Total, during.Summary.TotalAmount, during.Summary.OrdinaryAmount, during.Summary.CreditCardAmount));
            Assert.Equal(new DateOnly(2026, 9, 6), Assert.Single(during.Items).Date);
            Assert.Equal((4, 420m), (after.Total, after.Summary.TotalAmount));
            Assert.Equal(new DateOnly(2026, 9, 8), Assert.Single(after.Items).Date);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }

    /// <summary>以指定 query string 呼叫 consumption endpoint，確認成功後回傳 JSON 文件。</summary>
    private static async Task<JsonDocument> GetJsonAsync(TestApp app, string query)
    {
        var response = await app.Client.GetAsync($"/api/consumption?{query}");
        var content = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"Expected OK for {query}, got {response.StatusCode}: {content}");
        return JsonDocument.Parse(content);
    }

    /// <summary>斷言完整篩選集合的總額、一般與刷卡小計及筆數。</summary>
    private static void AssertSummary(JsonDocument body, decimal total, decimal ordinary, decimal credit, int count)
    {
        var summary = body.RootElement.GetProperty("summary");
        Assert.Equal(
            (total, ordinary, credit, count),
            (summary.GetProperty("totalAmount").GetDecimal(), summary.GetProperty("ordinaryAmount").GetDecimal(),
                summary.GetProperty("creditCardAmount").GetDecimal(), summary.GetProperty("count").GetInt32()));
    }

    /// <summary>斷言 coverage 揭露的未分類刷卡筆數與金額。</summary>
    private static void AssertUncategorized(JsonDocument body, int count, decimal amount)
    {
        var coverage = body.RootElement.GetProperty("coverage");
        Assert.Equal(
            (count, amount),
            (coverage.GetProperty("uncategorizedCount").GetInt32(), coverage.GetProperty("uncategorizedAmount").GetDecimal()));
    }

    /// <summary>讀取當頁項目的「來源:識別碼」順序，供排序與篩選斷言使用。</summary>
    private static string[] ReadItemKeys(JsonDocument body)
        => body.RootElement.GetProperty("items").EnumerateArray()
            .Select(item => $"{item.GetProperty("sourceType").GetString()}:{item.GetProperty("sourceId").GetInt32()}")
            .ToArray();

    /// <summary>讀取 consumption 回應中的完整摘要金額。</summary>
    private static async Task<decimal> ReadSummaryAmountAsync(HttpResponseMessage response)
    {
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("summary").GetProperty("totalAmount").GetDecimal();
    }

    /// <summary>建立 consumption endpoint 測試 host 與空的 SQLite 記憶體資料庫。</summary>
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
        builder.Services.Configure<TimeZoneOptions>(options => options.Default = "Asia/Taipei");
        builder.Services.AddSingleton<TimeZoneService>();
        builder.Services.AddScoped<ConsumptionQueryService>();
        builder.Services.AddScoped<TransactionCommandService>();
        builder.Services.ConfigureHttpJsonOptions(options =>
        {
            options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
            options.SerializerOptions.ReferenceHandler = ReferenceHandler.IgnoreCycles;
        });

        var app = builder.Build();
        app.MapConsumptionEndpoints();
        app.MapTransactionEndpoints();
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Database.EnsureCreatedAsync();
            var category = new Category
            {
                Name = "其他",
                Type = CategoryType.Expense,
                SystemCode = "other-expense",
            };
            var cash = new PaymentMethod
            {
                Name = "現金",
                SystemCode = "cash",
            };
            var card = new CreditCard
            {
                BankName = "測試銀行",
                LastFourDigits = "1234",
                StatementDay = 15,
                DueDay = 23,
            };
            db.AddRange(category, cash, card);
            await db.SaveChangesAsync();
            await app.StartAsync();
            return new TestApp(app, connection, category.Id, cash.Id, card.Id);
        }
    }

    /// <summary>
    /// 在查詢的第一條 SQL 讀取完成後，於背景以另一連線執行寫入，並短暫等待它是否能在查詢期間提交。
    /// 只觸發一次；等待逾時代表寫入被查詢快照擋住，查詢結束後再由測試等待寫入完成。
    /// </summary>
    private sealed class ConcurrentWriteInterceptor(Action write) : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        /// <summary>背景寫入工作；尚未觸發時為 null。</summary>
        public Task? WriteTask { get; private set; }

        /// <summary>寫入是否在查詢進行中被擋住。</summary>
        public bool WriteWasBlocked { get; private set; }

        /// <summary>第一條 SQL 讀取結束後觸發並行寫入。</summary>
        public override ValueTask<System.Data.Common.DbDataReader> ReaderExecutedAsync(
            System.Data.Common.DbCommand command,
            Microsoft.EntityFrameworkCore.Diagnostics.CommandExecutedEventData eventData,
            System.Data.Common.DbDataReader result,
            CancellationToken cancellationToken = default)
        {
            if (WriteTask is null)
            {
                WriteTask = Task.Run(write);
                WriteWasBlocked = !WriteTask.Wait(TimeSpan.FromMilliseconds(500));
            }
            return base.ReaderExecutedAsync(command, eventData, result, cancellationToken);
        }
    }

    /// <summary>保存 consumption 測試 host 與參考資料識別碼。</summary>
    private sealed record TestApp(
        WebApplication App,
        SqliteConnection Connection,
        int CategoryId,
        int CashPaymentMethodId,
        int CardId) : IAsyncDisposable
    {
        /// <summary>取得測試 host 的 HTTP client。</summary>
        public HttpClient Client { get; } = App.GetTestClient();

        /// <summary>新增一筆普通支出 fixture。</summary>
        public async Task<int> SeedOrdinaryExpenseAsync(decimal amount, DateOnly date, string description)
            => await SeedOrdinaryExpenseAsync(amount, date, description, CategoryId);

        /// <summary>新增指定分類的普通支出 fixture。</summary>
        public async Task<int> SeedOrdinaryExpenseAsync(
            decimal amount,
            DateOnly date,
            string description,
            int categoryId,
            string? notes = null)
        {
            await using var scope = App.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var transaction = new Transaction
            {
                Type = TransactionType.Expense,
                Amount = amount,
                Date = date,
                Description = description,
                Notes = notes,
                CategoryId = categoryId,
                PaymentMethodId = CashPaymentMethodId,
            };
            db.Transactions.Add(transaction);
            await db.SaveChangesAsync();
            return transaction.Id;
        }

        /// <summary>新增指定數量的普通支出 fixture，測試跨頁 summary。</summary>
        public async Task SeedOrdinaryExpensesAsync(int count, DateOnly date)
        {
            await using var scope = App.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Transactions.AddRange(Enumerable.Range(1, count).Select(index => new Transaction
            {
                Type = TransactionType.Expense,
                Amount = 10m,
                Date = date,
                Description = $"跨頁支出 {index}",
                CategoryId = CategoryId,
                PaymentMethodId = CashPaymentMethodId,
            }));
            await db.SaveChangesAsync();
        }

        /// <summary>新增收入 fixture 以確認 consumption 僅納入 Expense。</summary>
        public async Task<int> SeedTransactionAsync(
            decimal amount,
            DateOnly date,
            string description,
            int categoryId,
            TransactionType type,
            string? notes = null)
        {
            await using var scope = App.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var transaction = new Transaction
            {
                Type = type,
                Amount = amount,
                Date = date,
                Description = description,
                Notes = notes,
                CategoryId = categoryId,
                PaymentMethodId = CashPaymentMethodId,
            };
            db.Transactions.Add(transaction);
            await db.SaveChangesAsync();
            return transaction.Id;
        }

        /// <summary>新增一個 consumption 測試分類並回傳其識別碼。</summary>
        public async Task<int> SeedCategoryAsync(string name, string systemCode)
        {
            await using var scope = App.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var category = new Category
            {
                Name = name,
                Type = CategoryType.Expense,
                SystemCode = systemCode,
            };
            db.Categories.Add(category);
            await db.SaveChangesAsync();
            return category.Id;
        }

        /// <summary>新增一筆獨立信用卡消費 fixture 並回傳分期識別碼；省略分類代表未分類。</summary>
        public async Task<int> SeedInstallmentAsync(decimal amount, int periods, DateOnly date, string description, int? categoryId = null)
        {
            await using var scope = App.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var installment = new Installment
            {
                CardId = CardId,
                TotalAmount = amount,
                Periods = periods,
                PerPeriod = amount / periods,
                PurchaseDate = date,
                Description = description,
                CategoryId = categoryId,
            };
            db.Installments.Add(installment);
            await db.SaveChangesAsync();
            return installment.Id;
        }

        /// <summary>新增一筆帶歷史普通交易關聯的複合 consumption fixture。</summary>
        public async Task<(int TransactionId, int InstallmentId)> SeedLinkedInstallmentAsync(
            decimal amount,
            DateOnly purchaseDate,
            DateOnly transactionDate,
            string description)
        {
            await using var scope = App.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var transaction = new Transaction
            {
                Type = TransactionType.Expense,
                Amount = amount,
                Date = transactionDate,
                Description = description,
                CategoryId = CategoryId,
                PaymentMethodId = CashPaymentMethodId,
            };
            db.Transactions.Add(transaction);
            await db.SaveChangesAsync();
            var installment = new Installment
            {
                TransactionId = transaction.Id,
                CardId = CardId,
                TotalAmount = amount,
                Periods = 1,
                PerPeriod = amount,
                PurchaseDate = purchaseDate,
                Description = description,
            };
            db.Installments.Add(installment);
            await db.SaveChangesAsync();
            return (transaction.Id, installment.Id);
        }

        /// <summary>新增另一筆指向既有交易的信用卡 fixture。</summary>
        public async Task SeedInstallmentForExistingTransactionAsync(
            int transactionId,
            decimal amount,
            DateOnly purchaseDate,
            string description)
        {
            await using var scope = App.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Installments.Add(new Installment
            {
                TransactionId = transactionId,
                CardId = CardId,
                TotalAmount = amount,
                Periods = 1,
                PerPeriod = amount,
                PurchaseDate = purchaseDate,
                Description = description,
            });
            await db.SaveChangesAsync();
        }

        /// <summary>刪除指定分期，驗證刪除後普通關聯端可重新參與消費。</summary>
        public async Task DeleteInstallmentAsync(int installmentId)
        {
            await using var scope = App.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var installment = await db.Installments.SingleAsync(item => item.Id == installmentId);
            db.Installments.Remove(installment);
            await db.SaveChangesAsync();
        }

        /// <summary>軟刪除普通交易以驗證 consumption 遵循原始資料生命週期。</summary>
        public async Task SoftDeleteTransactionAsync(int transactionId)
        {
            await using var scope = App.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var transaction = await db.Transactions.IgnoreQueryFilters().SingleAsync(item => item.Id == transactionId);
            transaction.DeletedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
        }

        /// <summary>修改分類顯示名稱，確認 consumption 依 systemCode 判斷卡費。</summary>
        public async Task RenameCategoryAsync(int categoryId, string name)
        {
            await using var scope = App.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var category = await db.Categories.SingleAsync(item => item.Id == categoryId);
            category.Name = name;
            await db.SaveChangesAsync();
        }

        /// <summary>釋放 consumption 測試 host 與 SQLite 連線。</summary>
        public async ValueTask DisposeAsync()
        {
            await App.StopAsync();
            await App.DisposeAsync();
            await Connection.DisposeAsync();
        }
    }
}
