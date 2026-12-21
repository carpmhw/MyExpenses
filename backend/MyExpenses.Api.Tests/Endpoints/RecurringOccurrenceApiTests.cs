using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MyExpenses.Api.Models;
using Xunit;

namespace MyExpenses.Api.Tests.Endpoints;

/// <summary>逐期確認、略過與處理紀錄的整合測試。</summary>
public sealed class RecurringOccurrenceApiTests
{
    // 台北 2026-03-10 中午。
    private static readonly DateTimeOffset Noon = new(2026, 3, 10, 4, 0, 0, TimeSpan.Zero);

    /// <summary>確認時修改當次金額與日期只影響這筆交易，不回寫規則；期別仍以原到期日識別。</summary>
    [Fact]
    public async Task Confirm_WithEditedDraftCreatesOneTransactionAndKeepsRule()
    {
        await using var test = await RecurringTestApp.CreateAsync(Noon);
        var id = await test.CreateRuleAsync(RecurringRuleApiTests.Monthly("2026-03-10"));

        var response = await ConfirmAsync(test, id, "2026-03-10", Guid.NewGuid().ToString(), Draft(amount: 120m, date: "2026-03-12"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("2026-03-10", result.GetProperty("dueDate").GetString());
        await using var db = RecurringTestApp.CreateDb(test.Connection);
        var transaction = await db.Transactions.SingleAsync();
        Assert.Equal(result.GetProperty("transactionId").GetInt32(), transaction.Id);
        Assert.Equal((120m, new DateOnly(2026, 3, 12), "影音", "家庭方案", 1), (transaction.Amount, transaction.Date, transaction.Description, transaction.Notes!, transaction.PaymentMethodId!.Value));
        Assert.Equal(100m, (await test.Owner.GetFromJsonAsync<JsonElement>($"/api/recurring-transactions/{id}")).GetProperty("amount").GetDecimal());
        Assert.Empty(await test.PendingAsync());
        var history = (await test.Owner.GetFromJsonAsync<JsonElement>("/api/recurring-transactions/history")).GetProperty("items").EnumerateArray().Single();
        Assert.Equal(("Confirmed", "2026-03-10", true), (history.GetProperty("status").GetString(), history.GetProperty("dueDate").GetString(), history.GetProperty("sourceAvailable").GetBoolean()));
        Assert.Equal(1, await db.IdempotencyRecords.CountAsync());
    }

    /// <summary>同鍵同內容回放同一結果；同鍵不同內容與另一把鍵重複確認都回 409，且只有一筆交易。</summary>
    [Fact]
    public async Task Confirm_ReplaysSameKeyAndRejectsConflicts()
    {
        await using var test = await RecurringTestApp.CreateAsync(Noon);
        var id = await test.CreateRuleAsync(RecurringRuleApiTests.Monthly("2026-03-10"));
        var key = Guid.NewGuid().ToString();

        var first = await ConfirmAsync(test, id, "2026-03-10", key, Draft());
        var replay = await ConfirmAsync(test, id, "2026-03-10", key, Draft());
        var changedPayload = await ConfirmAsync(test, id, "2026-03-10", key, Draft(amount: 101m));
        var otherKey = await ConfirmAsync(test, id, "2026-03-10", Guid.NewGuid().ToString(), Draft());
        var missingKey = await test.Owner.PostAsJsonAsync($"/api/recurring-transactions/{id}/occurrences/2026-03-10/confirm", Draft());

        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.True(replay.Headers.Contains("X-Idempotent-Replay"));
        Assert.Equal(
            (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("transactionId").GetInt32(),
            (await replay.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("transactionId").GetInt32());
        Assert.Equal(HttpStatusCode.Conflict, changedPayload.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, otherKey.StatusCode);
        Assert.Equal("occurrence_processed", (await otherKey.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, missingKey.StatusCode);
        Assert.Equal(1, await test.CountAsync<Transaction>());
        Assert.Equal(1, await test.CountAsync<RecurringOccurrence>());
    }

    /// <summary>刷卡規則確認建立一筆單期刷卡與一筆期款，不建立一般交易。</summary>
    [Fact]
    public async Task Confirm_CardRuleCreatesSinglePeriodInstallment()
    {
        await using var test = await RecurringTestApp.CreateAsync(Noon);
        var id = await test.CreateRuleAsync(new
        {
            kind = "CreditCard", amount = 149m, description = "音樂", categoryId = 1, cardId = 1, isSubscription = true,
            startDate = "2026-03-01", intervalUnit = "Month", intervalCount = 1,
        });

        var response = await ConfirmAsync(test, id, "2026-03-01", Guid.NewGuid().ToString(), new { amount = 149m, date = "2026-03-01", description = "音樂", categoryId = 1, cardId = 1 });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await using var db = RecurringTestApp.CreateDb(test.Connection);
        var installment = await db.Installments.Include(item => item.Payments).SingleAsync();
        Assert.Equal((149m, 1, new DateOnly(2026, 3, 1), 1, (int?)null), (installment.TotalAmount, installment.Periods, installment.PurchaseDate, installment.CategoryId!.Value, installment.TransactionId));
        Assert.Single(installment.Payments);
        Assert.Equal(0, await db.Transactions.CountAsync());
        Assert.Equal(installment.Id, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("installmentId").GetInt32());
    }

    /// <summary>規則參照失效時以原參照確認不落帳；在草稿改用有效參照後才入帳，規則本身仍保留原參照。</summary>
    [Fact]
    public async Task Confirm_WithInvalidReferenceDoesNotWriteUntilFixed()
    {
        await using var test = await RecurringTestApp.CreateAsync(Noon);
        var newCategory = await (await test.Owner.PostAsJsonAsync("/api/categories", new { name = "串流", type = "Expense", icon = "tv", color = "#000" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var id = await test.CreateRuleAsync(RecurringRuleApiTests.Monthly("2026-03-10"));
        await using (var db = RecurringTestApp.CreateDb(test.Connection))
            await db.Database.ExecuteSqlRawAsync("DELETE FROM Categories WHERE Id = 1");
        var before = await test.SnapshotAsync();

        var invalid = await ConfirmAsync(test, id, "2026-03-10", Guid.NewGuid().ToString(), Draft());
        Assert.Equal(HttpStatusCode.NotFound, invalid.StatusCode);
        Assert.Equal(before, await test.SnapshotAsync());

        var item = (await test.PendingAsync()).Single();
        Assert.Equal("Invalid", item.GetProperty("references").GetProperty("category").GetString());
        var fixedResponse = await ConfirmAsync(test, id, "2026-03-10", Guid.NewGuid().ToString(), Draft(categoryId: newCategory.GetProperty("id").GetInt32()));
        Assert.Equal(HttpStatusCode.OK, fixedResponse.StatusCode);
        Assert.Equal(1, (await test.Owner.GetFromJsonAsync<JsonElement>($"/api/recurring-transactions/{id}")).GetProperty("categoryId").GetInt32());
    }

    /// <summary>未到期、非有效日期與不存在的規則都不能確認或略過，且不寫入。</summary>
    [Theory]
    [InlineData("2026-04-10", HttpStatusCode.Conflict)]
    [InlineData("2026-03-11", HttpStatusCode.NotFound)]
    [InlineData("2026-02-10", HttpStatusCode.NotFound)]
    public async Task ConfirmAndSkip_RejectDatesThatAreNotDue(string dueDate, HttpStatusCode expected)
    {
        await using var test = await RecurringTestApp.CreateAsync(Noon);
        var id = await test.CreateRuleAsync(RecurringRuleApiTests.Monthly("2026-03-10"));
        var before = await test.SnapshotAsync();

        var confirm = await ConfirmAsync(test, id, dueDate, Guid.NewGuid().ToString(), Draft(date: dueDate));
        var skip = await test.Owner.PostAsync($"/api/recurring-transactions/{id}/occurrences/{dueDate}/skip", null);
        var missingRule = await test.Owner.PostAsync($"/api/recurring-transactions/999/occurrences/2026-03-10/skip", null);

        Assert.Equal(expected, confirm.StatusCode);
        Assert.Equal(expected, skip.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missingRule.StatusCode);
        Assert.Equal(before, await test.SnapshotAsync());
    }

    /// <summary>略過不建立財務資料；重複略過維持同一終態，略過後不可確認，確認後不可略過。</summary>
    [Fact]
    public async Task Skip_CreatesNoFinancialDataAndIsTerminal()
    {
        await using var test = await RecurringTestApp.CreateAsync(Noon);
        var id = await test.CreateRuleAsync(RecurringRuleApiTests.Weekly("2026-03-03"));

        var skipped = await test.Owner.PostAsync($"/api/recurring-transactions/{id}/occurrences/2026-03-03/skip", null);
        var again = await test.Owner.PostAsync($"/api/recurring-transactions/{id}/occurrences/2026-03-03/skip", null);
        var confirmSkipped = await ConfirmAsync(test, id, "2026-03-03", Guid.NewGuid().ToString(), Draft(date: "2026-03-03"));
        await ConfirmAsync(test, id, "2026-03-10", Guid.NewGuid().ToString(), Draft());
        var skipConfirmed = await test.Owner.PostAsync($"/api/recurring-transactions/{id}/occurrences/2026-03-10/skip", null);

        Assert.Equal(HttpStatusCode.OK, skipped.StatusCode);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, confirmSkipped.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, skipConfirmed.StatusCode);
        Assert.Empty(await test.PendingAsync());
        Assert.Equal(1, await test.CountAsync<Transaction>());
        await using var db = RecurringTestApp.CreateDb(test.Connection);
        var skipRecord = await db.RecurringOccurrences.SingleAsync(item => item.Status == RecurringOccurrenceStatus.Skipped);
        Assert.Null(skipRecord.IdempotencyKey);
        Assert.Null(skipRecord.TransactionId);
    }

    /// <summary>刪除確認產生的交易後，該期不會重新成為待辦，處理紀錄標示來源不可用。</summary>
    [Fact]
    public async Task DeletingSource_DoesNotReopenOccurrence()
    {
        await using var test = await RecurringTestApp.CreateAsync(Noon);
        var id = await test.CreateRuleAsync(RecurringRuleApiTests.Monthly("2026-03-10"));
        var result = await (await ConfirmAsync(test, id, "2026-03-10", Guid.NewGuid().ToString(), Draft())).Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.NoContent, (await test.Owner.DeleteAsync($"/api/transactions/{result.GetProperty("transactionId").GetInt32()}")).StatusCode);

        Assert.Empty(await test.PendingAsync());
        var history = (await test.Owner.GetFromJsonAsync<JsonElement>("/api/recurring-transactions/history")).GetProperty("items").EnumerateArray().Single();
        Assert.False(history.GetProperty("sourceAvailable").GetBoolean());
        var rule = await test.Owner.GetFromJsonAsync<JsonElement>($"/api/recurring-transactions/{id}");
        Assert.Equal(0m, rule.GetProperty("annualEstimate").GetProperty("actualAmount").GetDecimal());
    }

    /// <summary>以規則預設內容組成一般支出確認草稿，可覆寫當次欄位。</summary>
    internal static object Draft(decimal amount = 100m, string date = "2026-03-10", int categoryId = 1) => new
    {
        amount, date, description = "影音", categoryId, paymentMethodId = 1, notes = "家庭方案",
    };

    /// <summary>以指定冪等鍵送出確認。</summary>
    internal static async Task<HttpResponseMessage> ConfirmAsync(RecurringTestApp test, int ruleId, string dueDate, string key, object draft)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, $"/api/recurring-transactions/{ruleId}/occurrences/{dueDate}/confirm")
        {
            Content = JsonContent.Create(draft),
        };
        message.Headers.Add("Idempotency-Key", key);
        return await test.Owner.SendAsync(message);
    }
}
