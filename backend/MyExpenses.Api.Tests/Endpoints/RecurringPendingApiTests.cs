using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MyExpenses.Api.Models;
using Xunit;

namespace MyExpenses.Api.Tests.Endpoints;

/// <summary>待辦、續訂與年度估算的按需計算測試。</summary>
public sealed class RecurringPendingApiTests
{
    // 台北 2026-03-10 中午。
    private static readonly DateTimeOffset Noon = new(2026, 3, 10, 4, 0, 0, TimeSpan.Zero);

    /// <summary>停機三週後重新讀取：錯過的每期各列一次、不自動入帳，重複讀取（含列表與單筆）都不寫入。</summary>
    [Fact]
    public async Task Downtime_ListsEachMissedOccurrenceOnceAndReadsNeverWrite()
    {
        await using var test = await RecurringTestApp.CreateAsync(Noon);
        var id = await test.CreateRuleAsync(RecurringRuleApiTests.Weekly("2026-03-10"));
        test.Clock.Set(Noon.AddDays(21));
        var before = await test.SnapshotAsync();

        var first = await test.PendingAsync();
        var second = await test.PendingAsync();
        await test.Owner.GetStringAsync("/api/recurring-transactions");
        await test.Owner.GetStringAsync($"/api/recurring-transactions/{id}");
        await test.Owner.GetStringAsync("/api/recurring-transactions/history");

        string[] expected = ["2026-03-10", "2026-03-17", "2026-03-24", "2026-03-31"];
        Assert.Equal(expected, first.Select(item => item.GetProperty("dueDate").GetString()));
        Assert.Equal(expected, second.Select(item => item.GetProperty("dueDate").GetString()));
        Assert.Equal(before, await test.SnapshotAsync());
        Assert.Equal(0, await test.CountAsync<Transaction>());
    }

    /// <summary>分頁依到期日與規則 ID 穩定排序，Total 為完整筆數而非本頁筆數。</summary>
    [Fact]
    public async Task Pending_IsPagedWithFullTotal()
    {
        await using var test = await RecurringTestApp.CreateAsync(Noon);
        var weekly = await test.CreateRuleAsync(RecurringRuleApiTests.Weekly("2026-02-24"));
        var monthly = await test.CreateRuleAsync(RecurringRuleApiTests.Monthly("2026-03-10"));

        var page = await test.Owner.GetFromJsonAsync<JsonElement>("/api/recurring-transactions/pending?page=2&pageSize=2");

        Assert.Equal(4, page.GetProperty("total").GetInt32());
        Assert.Equal(2, page.GetProperty("page").GetInt32());
        var items = page.GetProperty("items").EnumerateArray()
            .Select(item => (item.GetProperty("dueDate").GetString(), item.GetProperty("ruleId").GetInt32())).ToList();
        Assert.Equal([("2026-03-10", weekly), ("2026-03-10", monthly)], items);
    }

    /// <summary>
    /// 計算範例（每月 15 日、每期 100，2025-11-15 起算；今天 2026-03-10 改為 130，隔天生效；1 月已略過；2 月已確認實付 105）：
    /// 待辦為 2025-11-15、2025-12-15（2 月已確認、1 月已略過）；下次續訂 2026-03-15。
    /// 2026 年計畫值 = 2 月 100 + 3～12 月 10 期 × 130 = 1400，共 11 期（略過的 1 月不計，已確認的 2 月仍依計畫金額）；
    /// 實際值另列 105。跨年後重新以新年度計算：2027 年 12 期 × 130 = 1560，實際 0。
    /// </summary>
    [Fact]
    public async Task AnnualEstimate_ExcludesSkippedKeepsActualSeparateAndRollsOverYear()
    {
        await using var test = await RecurringTestApp.CreateAsync(Noon);
        var id = await test.CreateRuleAsync(RecurringRuleApiTests.Monthly("2025-11-15"));
        await test.Owner.PutAsJsonAsync($"/api/recurring-transactions/{id}", new { amount = 130m, description = "影音" });
        var transaction = await (await test.Owner.PostAsJsonAsync("/api/transactions", new
        {
            type = "Expense", amount = 105m, date = "2026-02-16", description = "影音", categoryId = 1,
        })).Content.ReadFromJsonAsync<JsonElement>();
        await using (var db = RecurringTestApp.CreateDb(test.Connection))
        {
            db.RecurringOccurrences.AddRange(
                new RecurringOccurrence { RuleId = id, DueDate = new DateOnly(2026, 1, 15), Status = RecurringOccurrenceStatus.Skipped, ProcessedAtUtc = Noon.UtcDateTime },
                new RecurringOccurrence
                {
                    RuleId = id, DueDate = new DateOnly(2026, 2, 15), Status = RecurringOccurrenceStatus.Confirmed, ProcessedAtUtc = Noon.UtcDateTime,
                    IdempotencyKey = Guid.NewGuid().ToString(), TransactionId = transaction.GetProperty("id").GetInt32(),
                });
            await db.SaveChangesAsync();
        }

        var rule = await test.Owner.GetFromJsonAsync<JsonElement>($"/api/recurring-transactions/{id}");

        Assert.Equal(["2025-11-15", "2025-12-15"], (await test.PendingAsync()).Select(item => item.GetProperty("dueDate").GetString()));
        Assert.Equal(2, rule.GetProperty("pendingCount").GetInt32());
        Assert.Equal("2026-03-15", rule.GetProperty("nextDueDate").GetString());
        var estimate = rule.GetProperty("annualEstimate");
        Assert.Equal(2026, estimate.GetProperty("year").GetInt32());
        Assert.Equal(1400m, estimate.GetProperty("plannedAmount").GetDecimal());
        Assert.Equal(11, estimate.GetProperty("plannedCount").GetInt32());
        Assert.Equal([(100m, 1), (130m, 10)], estimate.GetProperty("basis").EnumerateArray()
            .Select(item => (item.GetProperty("amount").GetDecimal(), item.GetProperty("count").GetInt32())).OrderBy(item => item.Item1));
        Assert.Equal(105m, estimate.GetProperty("actualAmount").GetDecimal());
        Assert.Equal(1, estimate.GetProperty("actualCount").GetInt32());
        Assert.Equal(100m, rule.GetProperty("amount").GetDecimal());

        test.Clock.Set(new DateTimeOffset(2026, 12, 31, 16, 0, 0, TimeSpan.Zero));
        var nextYear = (await test.Owner.GetFromJsonAsync<JsonElement>($"/api/recurring-transactions/{id}")).GetProperty("annualEstimate");
        Assert.Equal(2027, nextYear.GetProperty("year").GetInt32());
        Assert.Equal(1560m, nextYear.GetProperty("plannedAmount").GetDecimal());
        Assert.Equal(0m, nextYear.GetProperty("actualAmount").GetDecimal());
    }

    /// <summary>暫停中的規則假設維持暫停：年度計畫只計暫停當日以前，且沒有下次續訂日。</summary>
    [Fact]
    public async Task AnnualEstimate_WhilePausedStopsAtPauseDay()
    {
        await using var test = await RecurringTestApp.CreateAsync(Noon);
        var id = await test.CreateRuleAsync(RecurringRuleApiTests.Monthly("2026-01-10"));

        var paused = await (await test.Owner.PostAsync($"/api/recurring-transactions/{id}/pause", null)).Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.OK, (await test.Owner.GetAsync($"/api/recurring-transactions/{id}")).StatusCode);
        Assert.Equal(300m, paused.GetProperty("annualEstimate").GetProperty("plannedAmount").GetDecimal());
        Assert.Equal(JsonValueKind.Null, paused.GetProperty("nextDueDate").ValueKind);
        Assert.Equal(3, paused.GetProperty("pendingCount").GetInt32());
    }
}
