using System.Net;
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

public sealed class WithdrawalCommandContractTests
{
    // ---------- 1.2 建立 ATM 與輸入驗證 ----------

    /// <summary>驗證 ATM 以帳戶原幣扣款，並記錄同步旗標與扣帳幣別。</summary>
    [Theory]
    [InlineData("TWD", 50000, 3000, 47000)]
    [InlineData("USD", 1000, 200.5, 799.5)]
    public async Task PostAtm_DeductsOriginalCurrencyBalance(string currency, decimal balance, decimal amount, decimal expected)
    {
        await using var app = await CreateAppAsync();
        var accountId = await app.SeedAccountAsync(balance, currency);

        var response = await app.PostAsync(Atm(accountId, amount));

        await AssertStatusAsync(HttpStatusCode.Created, response);
        using var body = await ReadJsonAsync(response);
        Assert.True(body.RootElement.GetProperty("balanceApplied").GetBoolean());
        Assert.Equal(currency, body.RootElement.GetProperty("appliedCurrencyCode").GetString());
        Assert.Equal("Atm", body.RootElement.GetProperty("kind").GetString());
        Assert.Equal(expected, body.RootElement.GetProperty("bankAccount").GetProperty("balance").GetDecimal());
        Assert.Equal(expected, await app.GetBalanceAsync(accountId));
    }

    /// <summary>驗證用戶端無法偽造同步旗標或識別碼，新命令一律同步扣款。</summary>
    [Fact]
    public async Task PostAtm_IgnoresForgedSyncFlag()
    {
        await using var app = await CreateAppAsync();
        var accountId = await app.SeedAccountAsync(1000m);

        var response = await app.PostAsync(new
        {
            id = 999,
            kind = "Atm",
            amount = 100m,
            date = "2026-07-01",
            bankAccountId = accountId,
            balanceApplied = false,
            appliedCurrencyCode = "USD",
        });

        await AssertStatusAsync(HttpStatusCode.Created, response);
        using var body = await ReadJsonAsync(response);
        Assert.NotEqual(999, body.RootElement.GetProperty("id").GetInt32());
        Assert.True(body.RootElement.GetProperty("balanceApplied").GetBoolean());
        Assert.Equal("TWD", body.RootElement.GetProperty("appliedCurrencyCode").GetString());
        Assert.Equal(900m, await app.GetBalanceAsync(accountId));
    }

    /// <summary>驗證非正數、缺日期、缺帳戶、無效類型及 ATM 夾帶期款皆拒絕且不寫入。</summary>
    [Theory]
    [InlineData("""{"kind":"Atm","amount":0,"date":"2026-07-01","bankAccountId":ACCOUNT}""")]
    [InlineData("""{"kind":"Atm","amount":-1,"date":"2026-07-01","bankAccountId":ACCOUNT}""")]
    [InlineData("""{"kind":"Atm","amount":10.005,"date":"2026-07-01","bankAccountId":ACCOUNT}""")]
    [InlineData("""{"kind":"Atm","amount":100,"bankAccountId":ACCOUNT}""")]
    [InlineData("""{"kind":"Atm","amount":100,"date":"2026-07-01"}""")]
    [InlineData("""{"amount":100,"date":"2026-07-01","bankAccountId":ACCOUNT}""")]
    [InlineData("""{"kind":999,"amount":100,"date":"2026-07-01","bankAccountId":ACCOUNT}""")]
    [InlineData("""{"kind":"Atm","amount":100,"date":"2026-07-01","bankAccountId":ACCOUNT,"cardId":1}""")]
    [InlineData("""{"kind":"Atm","amount":100,"date":"2026-07-01","bankAccountId":ACCOUNT,"confirmedResultingBalance":5}""")]
    public async Task PostAtm_InvalidInput_DoesNotWrite(string template)
    {
        await using var app = await CreateAppAsync();
        var accountId = await app.SeedAccountAsync(1000m);
        app.UseNewKey();
        using var content = new StringContent(
            template.Replace("ACCOUNT", accountId.ToString()),
            System.Text.Encoding.UTF8,
            "application/json");

        var response = await app.Client.PostAsync("/api/withdrawals", content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(1000m, await app.GetBalanceAsync(accountId));
        Assert.Equal(0, await app.CountAsync(db => db.Withdrawals));
        Assert.Equal(0, await app.CountAsync(db => db.IdempotencyRecords));
    }

    /// <summary>驗證帳戶不存在時回應 404 而非建立孤立紀錄。</summary>
    [Fact]
    public async Task PostAtm_UnknownAccount_ReturnsNotFound()
    {
        await using var app = await CreateAppAsync();

        var response = await app.PostAsync(Atm(4242, 100m));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, await app.CountAsync(db => db.Withdrawals));
    }

    // ---------- 1.3 編輯、換帳戶與刪除 ----------

    /// <summary>驗證同帳戶 5,000 改 6,000 只再扣 1,000，重送相同目標金額不重複扣差額。</summary>
    [Fact]
    public async Task PutAtm_SameAccount_DeductsOnlyDifferenceOnce()
    {
        await using var app = await CreateAppAsync();
        var accountId = await app.SeedAccountAsync(20000m);
        var id = await app.CreateAtmAsync(accountId, 5000m);

        var first = await app.Client.PutAsJsonAsync($"/api/withdrawals/{id}", AtmUpdate(accountId, 6000m));
        var repeat = await app.Client.PutAsJsonAsync($"/api/withdrawals/{id}", AtmUpdate(accountId, 6000m));

        await AssertStatusAsync(HttpStatusCode.OK, first);
        await AssertStatusAsync(HttpStatusCode.OK, repeat);
        Assert.Equal(14000m, await app.GetBalanceAsync(accountId));
    }

    /// <summary>驗證只改日期與說明不異動餘額，降低金額會加回差額。</summary>
    [Fact]
    public async Task PutAtm_OnlyDescriptionOrDate_KeepsBalance()
    {
        await using var app = await CreateAppAsync();
        var accountId = await app.SeedAccountAsync(20000m);
        var id = await app.CreateAtmAsync(accountId, 5000m);

        var descriptionOnly = await app.Client.PutAsJsonAsync(
            $"/api/withdrawals/{id}",
            AtmUpdate(accountId, 5000m, date: "2026-07-09", description: "改說明"));
        Assert.Equal(15000m, await app.GetBalanceAsync(accountId));
        var lower = await app.Client.PutAsJsonAsync($"/api/withdrawals/{id}", AtmUpdate(accountId, 4000m));

        await AssertStatusAsync(HttpStatusCode.OK, descriptionOnly);
        await AssertStatusAsync(HttpStatusCode.OK, lower);
        Assert.Equal(16000m, await app.GetBalanceAsync(accountId));
    }

    /// <summary>驗證換帳戶時原帳戶加回原金額，新帳戶依其原幣扣新金額並更新扣帳幣別。</summary>
    [Fact]
    public async Task PutAtm_ChangeAccount_RefundsSourceAndDeductsTarget()
    {
        await using var app = await CreateAppAsync();
        var source = await app.SeedAccountAsync(10000m);
        var target = await app.SeedAccountAsync(500m, "USD");
        var id = await app.CreateAtmAsync(source, 3000m);

        var response = await app.Client.PutAsJsonAsync($"/api/withdrawals/{id}", AtmUpdate(target, 200m));

        await AssertStatusAsync(HttpStatusCode.OK, response);
        using var body = await ReadJsonAsync(response);
        Assert.Equal("USD", body.RootElement.GetProperty("appliedCurrencyCode").GetString());
        Assert.Equal(10000m, await app.GetBalanceAsync(source));
        Assert.Equal(300m, await app.GetBalanceAsync(target));
    }

    /// <summary>驗證升級前的未同步歷史提款編輯、換帳戶與刪除都不調整任何餘額。</summary>
    [Fact]
    public async Task LegacyAtm_EditAndDelete_NeverTouchBalances()
    {
        await using var app = await CreateAppAsync();
        var source = await app.SeedAccountAsync(10000m);
        var target = await app.SeedAccountAsync(8000m);
        var id = await app.SeedLegacyWithdrawalAsync(source, 3000m);

        var update = await app.Client.PutAsJsonAsync($"/api/withdrawals/{id}", AtmUpdate(target, 4500m));
        await AssertStatusAsync(HttpStatusCode.OK, update);
        using (var body = await ReadJsonAsync(update))
            Assert.False(body.RootElement.GetProperty("balanceApplied").GetBoolean());
        var delete = await app.Client.DeleteAsync($"/api/withdrawals/{id}");

        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.Equal(10000m, await app.GetBalanceAsync(source));
        Assert.Equal(8000m, await app.GetBalanceAsync(target));
    }

    /// <summary>驗證帳戶幣別與扣帳幣別不同時拒絕調整金額或刪除，原帳務不變。</summary>
    [Fact]
    public async Task AppliedAtm_CurrencyMismatch_RejectsBalanceAdjustment()
    {
        await using var app = await CreateAppAsync();
        var accountId = await app.SeedAccountAsync(10000m);
        var id = await app.CreateAtmAsync(accountId, 1000m);
        await app.ChangeAccountCurrencyAsync(accountId, "JPY");

        var update = await app.Client.PutAsJsonAsync($"/api/withdrawals/{id}", AtmUpdate(accountId, 2000m));
        var delete = await app.Client.DeleteAsync($"/api/withdrawals/{id}");
        var descriptionOnly = await app.Client.PutAsJsonAsync(
            $"/api/withdrawals/{id}",
            AtmUpdate(accountId, 1000m, description: "只改說明"));

        await AssertProblemCodeAsync(update, HttpStatusCode.Conflict, "currency_mismatch");
        await AssertProblemCodeAsync(delete, HttpStatusCode.Conflict, "currency_mismatch");
        await AssertStatusAsync(HttpStatusCode.OK, descriptionOnly);
        Assert.Equal(9000m, await app.GetBalanceAsync(accountId));
        Assert.Equal(1, await app.CountAsync(db => db.Withdrawals));
    }

    /// <summary>驗證刪除只加回一次實付，重複刪除回應 404 且不再退款。</summary>
    [Fact]
    public async Task DeleteAtm_RefundsOnce()
    {
        await using var app = await CreateAppAsync();
        var accountId = await app.SeedAccountAsync(10000m);
        var id = await app.CreateAtmAsync(accountId, 2500m);
        await app.SetBalanceAsync(accountId, 4000m);

        var first = await app.Client.DeleteAsync($"/api/withdrawals/{id}");
        var second = await app.Client.DeleteAsync($"/api/withdrawals/{id}");

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, second.StatusCode);
        Assert.Equal(6500m, await app.GetBalanceAsync(accountId));
    }

    // ---------- 1.4 餘額不足確認與帳戶編輯保護 ----------

    /// <summary>驗證恰好扣至零不需透支確認。</summary>
    [Fact]
    public async Task PostAtm_ExactlyToZero_NeedsNoConfirmation()
    {
        await using var app = await CreateAppAsync();
        var accountId = await app.SeedAccountAsync(5000m);

        var response = await app.PostAsync(Atm(accountId, 5000m));

        await AssertStatusAsync(HttpStatusCode.Created, response);
        Assert.Equal(0m, await app.GetBalanceAsync(accountId));
    }

    /// <summary>驗證 5,000 扣 7,000 未確認不寫入，以過期數值確認仍拒絕，確認 -2,000 後才落帳。</summary>
    [Fact]
    public async Task PostAtm_Overdraft_RequiresMatchingConfirmation()
    {
        await using var app = await CreateAppAsync();
        var accountId = await app.SeedAccountAsync(5000m);

        var unconfirmed = await app.PostAsync(Atm(accountId, 7000m));
        using (var problem = await AssertProblemCodeAsync(unconfirmed, HttpStatusCode.Conflict, "confirmation_required"))
        {
            Assert.Equal(5000m, problem.RootElement.GetProperty("currentBalance").GetDecimal());
            Assert.Equal(-2000m, problem.RootElement.GetProperty("resultingBalance").GetDecimal());
            Assert.True(problem.RootElement.GetProperty("requiresBalanceConfirmation").GetBoolean());
        }
        var stale = await app.PostAsync(Atm(accountId, 7000m, confirmedResultingBalance: -1000m));
        await AssertProblemCodeAsync(stale, HttpStatusCode.Conflict, "confirmation_required");
        Assert.Equal(5000m, await app.GetBalanceAsync(accountId));
        Assert.Equal(0, await app.CountAsync(db => db.IdempotencyRecords));

        var confirmed = await app.PostAsync(Atm(accountId, 7000m, confirmedResultingBalance: -2000m));

        await AssertStatusAsync(HttpStatusCode.Created, confirmed);
        Assert.Equal(-2000m, await app.GetBalanceAsync(accountId));
    }

    /// <summary>驗證修改增加扣款造成負餘額時同樣需確認，減少扣款則不需要。</summary>
    [Fact]
    public async Task PutAtm_IncreaseToNegative_RequiresConfirmation()
    {
        await using var app = await CreateAppAsync();
        var accountId = await app.SeedAccountAsync(6000m);
        var id = await app.CreateAtmAsync(accountId, 5000m);

        var unconfirmed = await app.Client.PutAsJsonAsync($"/api/withdrawals/{id}", AtmUpdate(accountId, 7000m));
        await AssertProblemCodeAsync(unconfirmed, HttpStatusCode.Conflict, "confirmation_required");
        Assert.Equal(1000m, await app.GetBalanceAsync(accountId));

        var confirmed = await app.Client.PutAsJsonAsync(
            $"/api/withdrawals/{id}",
            AtmUpdate(accountId, 7000m, confirmedResultingBalance: -1000m));

        await AssertStatusAsync(HttpStatusCode.OK, confirmed);
        Assert.Equal(-1000m, await app.GetBalanceAsync(accountId));
    }

    /// <summary>驗證載入後才發生扣款的過期帳戶表單不能覆寫新餘額，重新載入後可正常儲存。</summary>
    [Fact]
    public async Task PutBankAccount_StaleForm_DoesNotOverwriteNewBalance()
    {
        await using var app = await CreateAppAsync();
        var accountId = await app.SeedAccountAsync(10000m);
        using var loaded = await ReadJsonAsync(await app.Client.GetAsync($"/api/bank-accounts/{accountId}"));
        var staleUpdatedAt = loaded.RootElement.GetProperty("updatedAt").GetDateTime();
        await app.CreateAtmAsync(accountId, 3000m);

        var stale = await app.Client.PutAsJsonAsync($"/api/bank-accounts/{accountId}", AccountForm(10000m, staleUpdatedAt));
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(7000m, await app.GetBalanceAsync(accountId));

        using var reloaded = await ReadJsonAsync(await app.Client.GetAsync($"/api/bank-accounts/{accountId}"));
        var fresh = await app.Client.PutAsJsonAsync(
            $"/api/bank-accounts/{accountId}",
            AccountForm(7100m, reloaded.RootElement.GetProperty("updatedAt").GetDateTime()));

        await AssertStatusAsync(HttpStatusCode.OK, fresh);
        Assert.Equal(7100m, await app.GetBalanceAsync(accountId));
    }

    // ---------- 1.5 冪等回執 ----------

    /// <summary>驗證缺少 Idempotency-Key 時回應 400，不退回無冪等保護的寫入。</summary>
    [Fact]
    public async Task Post_WithoutKey_IsRejected()
    {
        await using var app = await CreateAppAsync();
        var accountId = await app.SeedAccountAsync(1000m);

        var response = await app.Client.PostAsJsonAsync("/api/withdrawals", Atm(accountId, 100m));

        await AssertProblemCodeAsync(response, HttpStatusCode.BadRequest, "idempotency_key_required");
        Assert.Equal(1000m, await app.GetBalanceAsync(accountId));
        Assert.Equal(0, await app.CountAsync(db => db.Withdrawals));
    }

    /// <summary>驗證同鍵同內容回放原紀錄只扣一次；同鍵異內容回應 409 且不寫入。</summary>
    [Fact]
    public async Task Post_SameKey_ReplaysOrConflicts()
    {
        await using var app = await CreateAppAsync();
        var accountId = await app.SeedAccountAsync(1000m);
        app.UseNewKey();

        var first = await app.Client.PostAsJsonAsync("/api/withdrawals", Atm(accountId, 100m));
        var replay = await app.Client.PostAsJsonAsync("/api/withdrawals", Atm(accountId, 100m));
        var changed = await app.Client.PostAsJsonAsync("/api/withdrawals", Atm(accountId, 150m));

        await AssertStatusAsync(HttpStatusCode.Created, first);
        await AssertStatusAsync(HttpStatusCode.Created, replay);
        Assert.Equal("true", replay.Headers.GetValues("X-Idempotent-Replay").Single());
        using (var firstBody = await ReadJsonAsync(first))
        using (var replayBody = await ReadJsonAsync(replay))
        {
            Assert.Equal(
                firstBody.RootElement.GetProperty("id").GetInt32(),
                replayBody.RootElement.GetProperty("id").GetInt32());
        }
        await AssertProblemCodeAsync(changed, HttpStatusCode.Conflict, "idempotency_key_reused");
        Assert.Equal(900m, await app.GetBalanceAsync(accountId));
        Assert.Equal(1, await app.CountAsync(db => db.Withdrawals));
    }

    /// <summary>驗證結果刪除後以原鍵重送回報 result_unavailable，不重建也不再扣款。</summary>
    [Fact]
    public async Task Post_ReplayAfterDelete_ReportsResultUnavailable()
    {
        await using var app = await CreateAppAsync();
        var accountId = await app.SeedAccountAsync(1000m);
        app.UseNewKey();
        var first = await app.Client.PostAsJsonAsync("/api/withdrawals", Atm(accountId, 100m));
        using var body = await ReadJsonAsync(first);
        await app.Client.DeleteAsync($"/api/withdrawals/{body.RootElement.GetProperty("id").GetInt32()}");

        var replay = await app.Client.PostAsJsonAsync("/api/withdrawals", Atm(accountId, 100m));

        await AssertProblemCodeAsync(replay, HttpStatusCode.Gone, "result_unavailable");
        Assert.Equal(1000m, await app.GetBalanceAsync(accountId));
        Assert.Equal(0, await app.CountAsync(db => db.Withdrawals));
    }

    // ---------- 3.2 匯款選取重驗 ----------

    /// <summary>驗證空選卻帶合計、重複、跨卡、跨月、過期金額、已繳、已刪除與非 TWD 帳戶皆整筆拒絕。</summary>
    [Theory]
    [InlineData("emptyWithTotal", HttpStatusCode.BadRequest, null)]
    [InlineData("duplicate", HttpStatusCode.BadRequest, null)]
    [InlineData("crossCard", HttpStatusCode.UnprocessableEntity, "selection_mismatch")]
    [InlineData("crossMonth", HttpStatusCode.UnprocessableEntity, "selection_mismatch")]
    [InlineData("staleTotal", HttpStatusCode.Conflict, "selection_changed")]
    [InlineData("paid", HttpStatusCode.Conflict, "selection_changed")]
    [InlineData("deleted", HttpStatusCode.Conflict, "selection_changed")]
    [InlineData("foreignAccount", HttpStatusCode.UnprocessableEntity, "currency_not_supported")]
    public async Task PostTransfer_InvalidSelection_RejectsWholeCommand(string scenario, HttpStatusCode status, string? code)
    {
        await using var app = await CreateAppAsync();
        var twd = await app.SeedAccountAsync(50000m);
        var usd = await app.SeedAccountAsync(50000m, "USD");
        var card = await app.SeedCardAsync();
        var otherCard = await app.SeedCardAsync();
        var july = await app.SeedInstallmentAsync(card, [(3000m, "2026-07-15"), (4090m, "2026-07-15")]);
        var august = await app.SeedInstallmentAsync(card, [(500m, "2026-08-15")]);
        var other = await app.SeedInstallmentAsync(otherCard, [(800m, "2026-07-20")]);
        var paid = await app.SeedInstallmentAsync(card, [(200m, "2026-07-15")], paid: true);
        int[] ids;
        var expected = 7090m;
        var accountId = twd;
        switch (scenario)
        {
            case "emptyWithTotal": ids = []; break;
            case "duplicate": ids = [july[0], july[0]]; break;
            case "crossCard": ids = [july[0], other[0]]; expected = 3800m; break;
            case "crossMonth": ids = [july[0], august[0]]; expected = 3500m; break;
            case "staleTotal": ids = [.. july]; expected = 7000m; break;
            case "paid": ids = [july[0], paid[0]]; expected = 3200m; break;
            case "deleted": ids = [july[0], 99999]; expected = 3000m; break;
            default: ids = [.. july]; accountId = usd; break;
        }

        var response = await app.PostAsync(Transfer(accountId, card, "2026-07", ids, 7090m, expected));

        if (code is null)
            Assert.Equal(status, response.StatusCode);
        else
            await AssertProblemCodeAsync(response, status, code);
        Assert.Equal(50000m, await app.GetBalanceAsync(twd));
        Assert.Equal(50000m, await app.GetBalanceAsync(usd));
        Assert.Equal(0, await app.CountAsync(db => db.Withdrawals));
        Assert.Equal(0, await app.CountAsync(db => db.WithdrawalPayments));
        Assert.False((await app.GetPaymentAsync(july[0])).IsPaid);
    }

    // ---------- 3.3 扣實付、存差額與逐期結清 ----------

    /// <summary>驗證勾選 7,090 時實付 7,000／7,090／7,105 均扣實付、保存差額並結清所選期款。</summary>
    [Theory]
    [InlineData(7000, -90)]
    [InlineData(7090, 0)]
    [InlineData(7105, 15)]
    public async Task PostTransfer_DeductsActualAndSettlesSelection(decimal actual, decimal difference)
    {
        await using var app = await CreateAppAsync();
        var accountId = await app.SeedAccountAsync(50000m);
        var card = await app.SeedCardAsync();
        var first = await app.SeedInstallmentAsync(card, [(3000m, "2026-07-15"), (3000m, "2026-08-15")]);
        var second = await app.SeedInstallmentAsync(card, [(4090m, "2026-07-15")]);
        var unselected = await app.SeedInstallmentAsync(card, [(999m, "2026-07-15")]);
        var transactionCount = await app.CountAsync(db => db.Transactions);

        var response = await app.PostAsync(Transfer(
            accountId,
            card,
            "2026-07",
            [first[0], second[0]],
            actual,
            7090m,
            confirmedDifference: difference == 0 ? null : difference));

        await AssertStatusAsync(HttpStatusCode.Created, response);
        using var body = await ReadJsonAsync(response);
        Assert.Equal(7090m, body.RootElement.GetProperty("selectedTotal").GetDecimal());
        Assert.Equal(difference, body.RootElement.GetProperty("difference").GetDecimal());
        Assert.Equal(2, body.RootElement.GetProperty("payments").GetArrayLength());
        Assert.Equal(50000m - actual, await app.GetBalanceAsync(accountId));
        foreach (var id in new[] { first[0], second[0] })
        {
            var payment = await app.GetPaymentAsync(id);
            Assert.True(payment.IsPaid);
            Assert.Equal(new DateOnly(2026, 7, 10), payment.PaidDate);
        }
        Assert.False((await app.GetPaymentAsync(first[1])).IsPaid);
        Assert.False((await app.GetPaymentAsync(unselected[0])).IsPaid);
        using var installment = await ReadJsonAsync(await app.Client.GetAsync($"/api/installments/{(await app.GetPaymentAsync(first[0])).InstallmentId}"));
        Assert.Equal(1, installment.RootElement.GetProperty("remainingPeriods").GetInt32());
        using var settled = await ReadJsonAsync(await app.Client.GetAsync($"/api/installments/{(await app.GetPaymentAsync(second[0])).InstallmentId}"));
        Assert.Equal("PaidOff", settled.RootElement.GetProperty("status").GetString());
        Assert.Equal(
            body.RootElement.GetProperty("id").GetInt32(),
            settled.RootElement.GetProperty("payments")[0].GetProperty("linkedWithdrawalId").GetInt32());
        Assert.Equal(transactionCount, await app.CountAsync(db => db.Transactions));
    }

    /// <summary>驗證非零差額未確認時不落帳，並回傳合計與差額供核對。</summary>
    [Fact]
    public async Task PostTransfer_UnconfirmedDifference_DoesNotWrite()
    {
        await using var app = await CreateAppAsync();
        var accountId = await app.SeedAccountAsync(50000m);
        var card = await app.SeedCardAsync();
        var ids = await app.SeedInstallmentAsync(card, [(7090m, "2026-07-15")]);

        var response = await app.PostAsync(Transfer(accountId, card, "2026-07", ids, 7000m, 7090m));

        using var problem = await AssertProblemCodeAsync(response, HttpStatusCode.Conflict, "confirmation_required");
        Assert.Equal(-90m, problem.RootElement.GetProperty("difference").GetDecimal());
        Assert.True(problem.RootElement.GetProperty("requiresDifferenceConfirmation").GetBoolean());
        Assert.False(problem.RootElement.GetProperty("requiresBalanceConfirmation").GetBoolean());
        Assert.Equal(50000m, await app.GetBalanceAsync(accountId));
        Assert.False((await app.GetPaymentAsync(ids[0])).IsPaid);
    }

    // ---------- 3.4 雙確認、重試與搶同一期款 ----------

    /// <summary>驗證差額與透支同時揭露，只確認其中一項仍拒絕，兩項都確認後才扣款一次。</summary>
    [Fact]
    public async Task PostTransfer_DifferenceAndOverdraft_RequireBothConfirmations()
    {
        await using var app = await CreateAppAsync();
        var accountId = await app.SeedAccountAsync(5000m);
        var card = await app.SeedCardAsync();
        var ids = await app.SeedInstallmentAsync(card, [(7090m, "2026-07-15")]);

        var none = await app.PostAsync(Transfer(accountId, card, "2026-07", ids, 7105m, 7090m));
        using (var problem = await AssertProblemCodeAsync(none, HttpStatusCode.Conflict, "confirmation_required"))
        {
            Assert.True(problem.RootElement.GetProperty("requiresDifferenceConfirmation").GetBoolean());
            Assert.True(problem.RootElement.GetProperty("requiresBalanceConfirmation").GetBoolean());
            Assert.Equal(-2105m, problem.RootElement.GetProperty("resultingBalance").GetDecimal());
        }
        var onlyDifference = await app.PostAsync(Transfer(accountId, card, "2026-07", ids, 7105m, 7090m, confirmedDifference: 15m));
        await AssertProblemCodeAsync(onlyDifference, HttpStatusCode.Conflict, "confirmation_required");
        Assert.Equal(5000m, await app.GetBalanceAsync(accountId));

        var both = await app.PostAsync(Transfer(
            accountId, card, "2026-07", ids, 7105m, 7090m, confirmedDifference: 15m, confirmedResultingBalance: -2105m));

        await AssertStatusAsync(HttpStatusCode.Created, both);
        Assert.Equal(-2105m, await app.GetBalanceAsync(accountId));
    }

    /// <summary>驗證已結清後以同鍵重送仍回放原結果，不因期款已繳而失敗或再次扣款。</summary>
    [Fact]
    public async Task PostTransfer_SameKeyRetry_ReplaysWithoutSecondDeduction()
    {
        await using var app = await CreateAppAsync();
        var accountId = await app.SeedAccountAsync(50000m);
        var card = await app.SeedCardAsync();
        var ids = await app.SeedInstallmentAsync(card, [(7090m, "2026-07-15")]);
        app.UseNewKey();
        var request = Transfer(accountId, card, "2026-07", ids, 7090m, 7090m);

        var first = await app.Client.PostAsJsonAsync("/api/withdrawals", request);
        var retry = await app.Client.PostAsJsonAsync("/api/withdrawals", request);

        await AssertStatusAsync(HttpStatusCode.Created, first);
        await AssertStatusAsync(HttpStatusCode.Created, retry);
        Assert.Equal("true", retry.Headers.GetValues("X-Idempotent-Replay").Single());
        Assert.Equal(42910m, await app.GetBalanceAsync(accountId));
        Assert.Equal(1, await app.CountAsync(db => db.Withdrawals));
    }

    /// <summary>驗證兩筆不同匯款含同一期款時只有第一筆成功，第二筆不扣款也不改動其他期款。</summary>
    [Fact]
    public async Task PostTransfer_SecondCommandForSamePayment_IsRejected()
    {
        await using var app = await CreateAppAsync();
        var accountId = await app.SeedAccountAsync(50000m);
        var card = await app.SeedCardAsync();
        var ids = await app.SeedInstallmentAsync(card, [(3000m, "2026-07-15"), (1000m, "2026-07-15")]);

        var first = await app.PostAsync(Transfer(accountId, card, "2026-07", [ids[0]], 3000m, 3000m));
        var second = await app.PostAsync(Transfer(accountId, card, "2026-07", ids, 4000m, 4000m));

        await AssertStatusAsync(HttpStatusCode.Created, first);
        await AssertProblemCodeAsync(second, HttpStatusCode.Conflict, "selection_changed");
        Assert.Equal(47000m, await app.GetBalanceAsync(accountId));
        Assert.False((await app.GetPaymentAsync(ids[1])).IsPaid);
        Assert.Equal(1, await app.CountAsync(db => db.WithdrawalPayments));
    }

    // ---------- 3.5 匯款與期款保護 ----------

    /// <summary>驗證匯款只能改備註，修改金額、日期、帳戶、卡片、月份或類型均回應 409 且帳務不變。</summary>
    [Theory]
    [InlineData("amount")]
    [InlineData("date")]
    [InlineData("account")]
    [InlineData("card")]
    [InlineData("month")]
    [InlineData("kind")]
    public async Task PutTransfer_OnlyDescriptionIsEditable(string field)
    {
        await using var app = await CreateAppAsync();
        var accountId = await app.SeedAccountAsync(50000m);
        var otherAccount = await app.SeedAccountAsync(100m);
        var card = await app.SeedCardAsync();
        var otherCard = await app.SeedCardAsync();
        var ids = await app.SeedInstallmentAsync(card, [(7090m, "2026-07-15")]);
        var id = await app.CreateTransferAsync(accountId, card, "2026-07", ids, 7090m, 7090m);
        var body = new Dictionary<string, object?>
        {
            ["kind"] = field == "kind" ? "Atm" : "CardTransfer",
            ["amount"] = field == "amount" ? 7000m : 7090m,
            ["date"] = field == "date" ? "2026-07-11" : "2026-07-10",
            ["bankAccountId"] = field == "account" ? otherAccount : accountId,
            ["cardId"] = field == "card" ? otherCard : card,
            ["dueMonth"] = field == "month" ? "2026-08" : "2026-07",
            ["description"] = "改備註",
        };

        var response = await app.Client.PutAsJsonAsync($"/api/withdrawals/{id}", body);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(42910m, await app.GetBalanceAsync(accountId));
        Assert.True((await app.GetPaymentAsync(ids[0])).IsPaid);
    }

    /// <summary>驗證匯款只改備註可成功且不異動餘額與期款。</summary>
    [Fact]
    public async Task PutTransfer_DescriptionOnly_Succeeds()
    {
        await using var app = await CreateAppAsync();
        var accountId = await app.SeedAccountAsync(50000m);
        var card = await app.SeedCardAsync();
        var ids = await app.SeedInstallmentAsync(card, [(7090m, "2026-07-15")]);
        var id = await app.CreateTransferAsync(accountId, card, "2026-07", ids, 7090m, 7090m);

        var response = await app.Client.PutAsJsonAsync($"/api/withdrawals/{id}", new
        {
            amount = 7090m,
            date = "2026-07-10",
            bankAccountId = accountId,
            description = "七月卡費",
        });

        await AssertStatusAsync(HttpStatusCode.OK, response);
        using var body = await ReadJsonAsync(response);
        Assert.Equal("七月卡費", body.RootElement.GetProperty("description").GetString());
        Assert.Equal(42910m, await app.GetBalanceAsync(accountId));
    }

    /// <summary>驗證已連動期款不可直接取消或改實繳日，重送相同已繳狀態為無副作用成功，未連動期款手動標記正常。</summary>
    [Fact]
    public async Task PatchLinkedPayment_IsProtected_UnlinkedStillWorks()
    {
        await using var app = await CreateAppAsync();
        var accountId = await app.SeedAccountAsync(50000m);
        var card = await app.SeedCardAsync();
        var ids = await app.SeedInstallmentAsync(card, [(3000m, "2026-07-15"), (3000m, "2026-08-15")]);
        var withdrawalId = await app.CreateTransferAsync(accountId, card, "2026-07", [ids[0]], 3000m, 3000m);
        var installmentId = (await app.GetPaymentAsync(ids[0])).InstallmentId;
        var path = $"/api/installments/{installmentId}/payments";

        var cancel = await app.Client.PatchAsJsonAsync($"{path}/{ids[0]}", new { isPaid = false });
        var redate = await app.Client.PatchAsJsonAsync($"{path}/{ids[0]}", new { isPaid = true, paidDate = "2026-07-12" });
        var same = await app.Client.PatchAsJsonAsync($"{path}/{ids[0]}", new { isPaid = true, paidDate = "2026-07-10" });
        var manual = await app.Client.PatchAsJsonAsync($"{path}/{ids[1]}", new { isPaid = true, paidDate = "2026-08-01" });

        using (var problem = await AssertProblemCodeAsync(cancel, HttpStatusCode.Conflict, "payment_linked_to_transfer"))
            Assert.Equal(withdrawalId, problem.RootElement.GetProperty("withdrawalId").GetInt32());
        await AssertProblemCodeAsync(redate, HttpStatusCode.Conflict, "payment_linked_to_transfer");
        await AssertStatusAsync(HttpStatusCode.OK, same);
        await AssertStatusAsync(HttpStatusCode.OK, manual);
        var linked = await app.GetPaymentAsync(ids[0]);
        Assert.True(linked.IsPaid);
        Assert.Equal(new DateOnly(2026, 7, 10), linked.PaidDate);
        Assert.True((await app.GetPaymentAsync(ids[1])).IsPaid);
        Assert.Equal(47000m, await app.GetBalanceAsync(accountId));
    }

    /// <summary>驗證有有效匯款關聯時不可刪除分期、刪除來源交易或重建時程，期款與餘額保持不變。</summary>
    [Fact]
    public async Task LinkedSource_DeleteOrRebuild_ReturnsConflict()
    {
        await using var app = await CreateAppAsync();
        var accountId = await app.SeedAccountAsync(50000m);
        var card = await app.SeedCardAsync();
        var transactionId = await app.SeedTransactionAsync(6000m);
        var ids = await app.SeedInstallmentAsync(card, [(3000m, "2026-07-15"), (3000m, "2026-08-15")], transactionId: transactionId);
        var installmentId = (await app.GetPaymentAsync(ids[0])).InstallmentId;
        await app.CreateTransferAsync(accountId, card, "2026-07", [ids[0]], 3000m, 3000m);

        var deleteInstallment = await app.Client.DeleteAsync($"/api/installments/{installmentId}");
        var deleteTransaction = await app.Client.DeleteAsync($"/api/transactions/{transactionId}");
        var rebuild = await app.Client.PutAsJsonAsync($"/api/installments/{installmentId}", new
        {
            cardId = card,
            totalAmount = 9000m,
            periods = 3,
            purchaseDate = "2026-06-20",
        });

        await AssertProblemCodeAsync(deleteInstallment, HttpStatusCode.Conflict, "payment_linked_to_transfer");
        await AssertProblemCodeAsync(deleteTransaction, HttpStatusCode.Conflict, "payment_linked_to_transfer");
        await AssertProblemCodeAsync(rebuild, HttpStatusCode.Conflict, "payment_linked_to_transfer");
        Assert.True((await app.GetPaymentAsync(ids[0])).IsPaid);
        Assert.Equal(2, await app.CountAsync(db => db.InstallmentPayments));
        Assert.Equal(1, await app.CountAsync(db => db.Transactions));
        Assert.Equal(47000m, await app.GetBalanceAsync(accountId));
    }

    // ---------- 3.6 撤銷與解除關聯 ----------

    /// <summary>驗證刪除少繳匯款加回實付、只還原原關聯期款，其他匯款不受影響且可再次繳款與恢復一般刪除。</summary>
    [Fact]
    public async Task DeleteTransfer_RestoresActualAndOnlyItsPayments()
    {
        await using var app = await CreateAppAsync();
        var accountId = await app.SeedAccountAsync(50000m);
        var card = await app.SeedCardAsync();
        var target = await app.SeedInstallmentAsync(card, [(3000m, "2026-07-15"), (4090m, "2026-07-15")]);
        var other = await app.SeedInstallmentAsync(card, [(500m, "2026-07-15")]);
        var transferId = await app.CreateTransferAsync(accountId, card, "2026-07", target, 7000m, 7090m, confirmedDifference: -90m);
        var otherTransferId = await app.CreateTransferAsync(accountId, card, "2026-07", other, 500m, 500m);
        Assert.Equal(42500m, await app.GetBalanceAsync(accountId));

        var delete = await app.Client.DeleteAsync($"/api/withdrawals/{transferId}");

        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.Equal(49500m, await app.GetBalanceAsync(accountId));
        foreach (var id in target)
        {
            var payment = await app.GetPaymentAsync(id);
            Assert.False(payment.IsPaid);
            Assert.Null(payment.PaidDate);
        }
        Assert.True((await app.GetPaymentAsync(other[0])).IsPaid);
        Assert.Equal(1, await app.CountAsync(db => db.WithdrawalPayments));
        Assert.Equal(HttpStatusCode.OK, (await app.Client.GetAsync($"/api/withdrawals/{otherTransferId}")).StatusCode);

        var payAgain = await app.PostAsync(Transfer(accountId, card, "2026-07", target, 7090m, 7090m));
        await AssertStatusAsync(HttpStatusCode.Created, payAgain);
        using var again = await ReadJsonAsync(payAgain);
        await app.Client.DeleteAsync($"/api/withdrawals/{again.RootElement.GetProperty("id").GetInt32()}");
        var installmentId = (await app.GetPaymentAsync(target[0])).InstallmentId;
        var unlinkedDelete = await app.Client.DeleteAsync($"/api/installments/{installmentId}");
        Assert.Equal(HttpStatusCode.NoContent, unlinkedDelete.StatusCode);
    }

    // ---------- 未關聯期款的匯款 ----------

    /// <summary>驗證明確空清單在從無交易、已繳清與仍有未繳期款時都只扣實付，保存卡片與月份且不動期款。</summary>
    [Theory]
    [InlineData("noHistory")]
    [InlineData("settled")]
    [InlineData("unpaid")]
    public async Task PostUnlinkedTransfer_RecordsActualWithoutTouchingPayments(string scenario)
    {
        await using var app = await CreateAppAsync();
        var accountId = await app.SeedAccountAsync(10000m);
        var card = await app.SeedCardAsync();
        int[] ids = scenario == "noHistory"
            ? []
            : await app.SeedInstallmentAsync(card, [(7090m, "2026-07-15")], paid: scenario == "settled");

        var response = await app.PostAsync(UnlinkedTransfer(accountId, card, 3000m));

        await AssertStatusAsync(HttpStatusCode.Created, response);
        using var body = await ReadJsonAsync(response);
        Assert.Equal("CardTransfer", body.RootElement.GetProperty("kind").GetString());
        Assert.Equal(3000m, body.RootElement.GetProperty("amount").GetDecimal());
        Assert.Equal("2026-07-10", body.RootElement.GetProperty("date").GetString());
        Assert.Equal(card, body.RootElement.GetProperty("cardId").GetInt32());
        Assert.Equal("2026-07", body.RootElement.GetProperty("dueMonth").GetString());
        Assert.Equal(JsonValueKind.Null, body.RootElement.GetProperty("selectedTotal").ValueKind);
        Assert.Equal(JsonValueKind.Null, body.RootElement.GetProperty("difference").ValueKind);
        Assert.Equal(0, body.RootElement.GetProperty("payments").GetArrayLength());
        Assert.Equal(7000m, await app.GetBalanceAsync(accountId));
        Assert.Equal(0, await app.CountAsync(db => db.WithdrawalPayments));
        Assert.Equal(0, await app.CountAsync(db => db.Transactions));
        foreach (var id in ids)
        {
            var payment = await app.GetPaymentAsync(id);
            Assert.Equal(scenario == "settled", payment.IsPaid);
            Assert.Equal(scenario == "settled" ? new DateOnly(2026, 7, 1) : null, payment.PaidDate);
        }
    }

    /// <summary>驗證漏傳或 null 清單、矛盾欄位、無效卡片或月份及非 TWD 帳戶不會被當成未關聯匯款扣款。</summary>
    [Theory]
    [InlineData("missingList", HttpStatusCode.BadRequest)]
    [InlineData("nullList", HttpStatusCode.BadRequest)]
    [InlineData("zeroTotal", HttpStatusCode.BadRequest)]
    [InlineData("confirmedDifference", HttpStatusCode.BadRequest)]
    [InlineData("missingCard", HttpStatusCode.BadRequest)]
    [InlineData("unknownCard", HttpStatusCode.NotFound)]
    [InlineData("missingMonth", HttpStatusCode.BadRequest)]
    [InlineData("invalidMonth", HttpStatusCode.BadRequest)]
    [InlineData("foreignAccount", HttpStatusCode.UnprocessableEntity)]
    public async Task PostUnlinkedTransfer_InvalidInput_DoesNotDeduct(string scenario, HttpStatusCode status)
    {
        await using var app = await CreateAppAsync();
        var accountId = await app.SeedAccountAsync(10000m, scenario == "foreignAccount" ? "USD" : "TWD");
        var card = await app.SeedCardAsync();
        var payload = new Dictionary<string, object?>
        {
            ["kind"] = "CardTransfer",
            ["amount"] = 3000m,
            ["date"] = "2026-07-10",
            ["bankAccountId"] = accountId,
            ["cardId"] = card,
            ["dueMonth"] = "2026-07",
            ["installmentPaymentIds"] = Array.Empty<int>(),
        };
        switch (scenario)
        {
            case "missingList": payload.Remove("installmentPaymentIds"); break;
            case "nullList": payload["installmentPaymentIds"] = null; break;
            case "zeroTotal": payload["expectedSelectedTotal"] = 0m; break;
            case "confirmedDifference": payload["confirmedDifference"] = 3000m; break;
            case "missingCard": payload.Remove("cardId"); break;
            case "unknownCard": payload["cardId"] = 4242; break;
            case "missingMonth": payload.Remove("dueMonth"); break;
            case "invalidMonth": payload["dueMonth"] = "2026-13"; break;
        }

        var response = await app.PostAsync(payload);

        await AssertStatusAsync(status, response);
        Assert.Equal(10000m, await app.GetBalanceAsync(accountId));
        Assert.Equal(0, await app.CountAsync(db => db.Withdrawals));
        Assert.Equal(0, await app.CountAsync(db => db.IdempotencyRecords));
    }

    /// <summary>驗證未關聯匯款透支只要求餘額確認，確認後落帳；同鍵同內容回放、同鍵異內容拒絕，全程只扣一次。</summary>
    [Fact]
    public async Task PostUnlinkedTransfer_OverdraftConfirmationAndRetry_DeductOnce()
    {
        await using var app = await CreateAppAsync();
        var accountId = await app.SeedAccountAsync(2000m);
        var card = await app.SeedCardAsync();
        var ids = await app.SeedInstallmentAsync(card, [(3000m, "2026-07-15")]);

        var unconfirmed = await app.PostAsync(UnlinkedTransfer(accountId, card, 3000m));
        using (var problem = await AssertProblemCodeAsync(unconfirmed, HttpStatusCode.Conflict, "confirmation_required"))
        {
            Assert.Equal(-1000m, problem.RootElement.GetProperty("resultingBalance").GetDecimal());
            Assert.True(problem.RootElement.GetProperty("requiresBalanceConfirmation").GetBoolean());
            Assert.False(problem.RootElement.GetProperty("requiresDifferenceConfirmation").GetBoolean());
            Assert.Equal(JsonValueKind.Null, problem.RootElement.GetProperty("selectedTotal").ValueKind);
            Assert.Equal(JsonValueKind.Null, problem.RootElement.GetProperty("difference").ValueKind);
        }
        Assert.Equal(2000m, await app.GetBalanceAsync(accountId));
        Assert.Equal(0, await app.CountAsync(db => db.Withdrawals));
        Assert.Equal(0, await app.CountAsync(db => db.IdempotencyRecords));

        app.UseNewKey();
        var confirmed = UnlinkedTransfer(accountId, card, 3000m, confirmedResultingBalance: -1000m);
        var first = await app.Client.PostAsJsonAsync("/api/withdrawals", confirmed);
        var replay = await app.Client.PostAsJsonAsync("/api/withdrawals", confirmed);
        var linkedInstead = await app.Client.PostAsJsonAsync(
            "/api/withdrawals",
            Transfer(accountId, card, "2026-07", ids, 3000m, 3000m, confirmedResultingBalance: -1000m));

        await AssertStatusAsync(HttpStatusCode.Created, first);
        await AssertStatusAsync(HttpStatusCode.Created, replay);
        Assert.Equal("true", replay.Headers.GetValues("X-Idempotent-Replay").Single());
        using (var firstBody = await ReadJsonAsync(first))
        using (var replayBody = await ReadJsonAsync(replay))
        {
            Assert.Equal(
                firstBody.RootElement.GetProperty("id").GetInt32(),
                replayBody.RootElement.GetProperty("id").GetInt32());
        }
        await AssertProblemCodeAsync(linkedInstead, HttpStatusCode.Conflict, "idempotency_key_reused");
        Assert.Equal(-1000m, await app.GetBalanceAsync(accountId));
        Assert.Equal(1, await app.CountAsync(db => db.Withdrawals));
        Assert.False((await app.GetPaymentAsync(ids[0])).IsPaid);
    }

    /// <summary>驗證未關聯匯款只能改備註，改金額或月份皆拒絕且帳務不變。</summary>
    [Fact]
    public async Task PutUnlinkedTransfer_OnlyDescriptionIsEditable()
    {
        await using var app = await CreateAppAsync();
        var accountId = await app.SeedAccountAsync(10000m);
        var card = await app.SeedCardAsync();
        var id = await app.CreateUnlinkedTransferAsync(accountId, card, 3000m);

        var amount = await app.Client.PutAsJsonAsync($"/api/withdrawals/{id}", AtmUpdate(accountId, 2500m));
        var month = await app.Client.PutAsJsonAsync(
            $"/api/withdrawals/{id}",
            new { amount = 3000m, date = "2026-07-10", bankAccountId = accountId, dueMonth = "2026-08" });
        var description = await app.Client.PutAsJsonAsync(
            $"/api/withdrawals/{id}",
            AtmUpdate(accountId, 3000m, description: "七月卡費"));

        await AssertProblemCodeAsync(amount, HttpStatusCode.Conflict, "transfer_locked");
        await AssertProblemCodeAsync(month, HttpStatusCode.Conflict, "transfer_locked");
        await AssertStatusAsync(HttpStatusCode.OK, description);
        using var body = await ReadJsonAsync(description);
        Assert.Equal("七月卡費", body.RootElement.GetProperty("description").GetString());
        Assert.Equal("2026-07", body.RootElement.GetProperty("dueMonth").GetString());
        Assert.Equal(3000m, body.RootElement.GetProperty("amount").GetDecimal());
        Assert.Equal(7000m, await app.GetBalanceAsync(accountId));
    }

    /// <summary>驗證刪除未關聯匯款只退款一次，同卡同月的已結清、手動已繳、未繳期款與其他匯款都不變。</summary>
    [Fact]
    public async Task DeleteUnlinkedTransfer_RefundsOnceAndKeepsOtherRecords()
    {
        await using var app = await CreateAppAsync();
        var accountId = await app.SeedAccountAsync(10000m);
        var card = await app.SeedCardAsync();
        var linked = await app.SeedInstallmentAsync(card, [(1000m, "2026-07-15")]);
        var manual = await app.SeedInstallmentAsync(card, [(200m, "2026-07-15")], paid: true);
        var unpaid = await app.SeedInstallmentAsync(card, [(500m, "2026-07-15")]);
        var linkedId = await app.CreateTransferAsync(accountId, card, "2026-07", linked, 1000m, 1000m);
        var otherUnlinkedId = await app.CreateUnlinkedTransferAsync(accountId, card, 300m);
        var id = await app.CreateUnlinkedTransferAsync(accountId, card, 3000m);
        Assert.Equal(5700m, await app.GetBalanceAsync(accountId));

        var first = await app.Client.DeleteAsync($"/api/withdrawals/{id}");
        var second = await app.Client.DeleteAsync($"/api/withdrawals/{id}");

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, second.StatusCode);
        Assert.Equal(8700m, await app.GetBalanceAsync(accountId));
        Assert.Equal(new DateOnly(2026, 7, 10), (await app.GetPaymentAsync(linked[0])).PaidDate);
        Assert.Equal(new DateOnly(2026, 7, 1), (await app.GetPaymentAsync(manual[0])).PaidDate);
        Assert.False((await app.GetPaymentAsync(unpaid[0])).IsPaid);
        Assert.Equal(1, await app.CountAsync(db => db.WithdrawalPayments));
        foreach (var remaining in new[] { linkedId, otherUnlinkedId })
            Assert.Equal(HttpStatusCode.OK, (await app.Client.GetAsync($"/api/withdrawals/{remaining}")).StatusCode);
    }

    /// <summary>
    /// 驗證 3,000 元未關聯匯款只增加網路匯款與總流出，摘要在分頁前計算；列表與單筆均載入已關聯明細，
    /// 消費不因匯款增加，後補刷卡只計該筆一次且不自動結清。
    /// </summary>
    [Fact]
    public async Task UnlinkedTransfer_ListAndConsumption_CountOutflowWithoutConsumption()
    {
        await using var app = await CreateAppAsync();
        var accountId = await app.SeedAccountAsync(50000m);
        var card = await app.SeedCardAsync();
        var otherCard = await app.SeedCardAsync();
        var linkedPayments = await app.SeedInstallmentAsync(card, [(1000m, "2026-07-15")]);
        await app.CreateAtmAsync(accountId, 400m);
        var linkedId = await app.CreateTransferAsync(accountId, card, "2026-07", linkedPayments, 1000m, 1000m);
        await app.CreateUnlinkedTransferAsync(accountId, otherCard, 50m);
        using var before = await app.GetJsonAsync("/api/withdrawals?page=1&pageSize=1");
        AssertOutflow(before, total: 1450m, atm: 400m, transfer: 1050m, transferCount: 2);
        Assert.Equal(1000m, await app.GetConsumptionAsync());

        var unlinkedId = await app.CreateUnlinkedTransferAsync(accountId, card, 3000m);

        using var after = await app.GetJsonAsync("/api/withdrawals?page=1&pageSize=1");
        AssertOutflow(after, total: 4450m, atm: 400m, transfer: 4050m, transferCount: 3);
        Assert.Equal(1, after.RootElement.GetProperty("items").GetArrayLength());
        Assert.Equal(1000m, await app.GetConsumptionAsync());

        using var byCard = await app.GetJsonAsync($"/api/withdrawals?cardId={card}");
        AssertOutflow(byCard, total: 4000m, atm: 0m, transfer: 4000m, transferCount: 2);
        var items = byCard.RootElement.GetProperty("items").EnumerateArray()
            .ToDictionary(item => item.GetProperty("id").GetInt32());
        using var unlinkedDetail = await app.GetJsonAsync($"/api/withdrawals/{unlinkedId}");
        using var linkedDetail = await app.GetJsonAsync($"/api/withdrawals/{linkedId}");
        foreach (var unlinked in new[] { items[unlinkedId], unlinkedDetail.RootElement })
        {
            Assert.Equal(0, unlinked.GetProperty("payments").GetArrayLength());
            Assert.Equal(JsonValueKind.Null, unlinked.GetProperty("selectedTotal").ValueKind);
            Assert.Equal(card, unlinked.GetProperty("card").GetProperty("id").GetInt32());
        }
        foreach (var linked in new[] { items[linkedId], linkedDetail.RootElement })
        {
            var payment = Assert.Single(linked.GetProperty("payments").EnumerateArray());
            Assert.Equal(linkedPayments[0], payment.GetProperty("installmentPaymentId").GetInt32());
        }

        var backfilled = await app.SeedInstallmentAsync(card, [(3000m, "2026-07-15")]);
        Assert.Equal(4000m, await app.GetConsumptionAsync());
        Assert.False((await app.GetPaymentAsync(backfilled[0])).IsPaid);
        using var final = await app.GetJsonAsync("/api/withdrawals?page=1&pageSize=1");
        AssertOutflow(final, total: 4450m, atm: 400m, transfer: 4050m, transferCount: 3);
    }

    // ---------- 更新匯款時拒絕期款清單 ----------

    /// <summary>驗證更新匯款只要出現期款清單欄位，不論 null、空、相同或不同內容都整筆拒絕，連同備註與帳務都不變。</summary>
    [Theory]
    [InlineData(true, "null")]
    [InlineData(true, "empty")]
    [InlineData(true, "same")]
    [InlineData(true, "different")]
    [InlineData(false, "null")]
    [InlineData(false, "empty")]
    [InlineData(false, "different")]
    public async Task PutTransfer_WithInstallmentPaymentIds_IsRejectedWithoutChanges(bool linked, string submitted)
    {
        await using var app = await CreateAppAsync();
        var accountId = await app.SeedAccountAsync(10000m);
        var card = await app.SeedCardAsync();
        var paid = await app.SeedInstallmentAsync(card, [(3000m, "2026-07-15")]);
        var unpaid = await app.SeedInstallmentAsync(card, [(500m, "2026-07-15")]);
        var id = linked
            ? await app.CreateTransferAsync(accountId, card, "2026-07", paid, 3000m, 3000m)
            : await app.CreateUnlinkedTransferAsync(accountId, card, 3000m);
        await AssertStatusAsync(
            HttpStatusCode.OK,
            await app.Client.PutAsJsonAsync($"/api/withdrawals/{id}", AtmUpdate(accountId, 3000m, description: "原備註")));

        var response = await app.Client.PutAsJsonAsync($"/api/withdrawals/{id}", new Dictionary<string, object?>
        {
            ["amount"] = 3000m,
            ["date"] = "2026-07-10",
            ["bankAccountId"] = accountId,
            ["description"] = "改備註",
            ["installmentPaymentIds"] = submitted switch
            {
                "null" => null,
                "empty" => Array.Empty<int>(),
                "same" => paid,
                _ => unpaid,
            },
        });

        await AssertProblemCodeAsync(response, HttpStatusCode.Conflict, "transfer_locked");
        using var stored = await app.GetJsonAsync($"/api/withdrawals/{id}");
        Assert.Equal("原備註", stored.RootElement.GetProperty("description").GetString());
        Assert.Equal(3000m, stored.RootElement.GetProperty("amount").GetDecimal());
        Assert.Equal(
            linked ? paid : [],
            stored.RootElement.GetProperty("payments").EnumerateArray()
                .Select(payment => payment.GetProperty("installmentPaymentId").GetInt32()).ToArray());
        Assert.Equal(7000m, await app.GetBalanceAsync(accountId));
        Assert.Equal(linked, (await app.GetPaymentAsync(paid[0])).IsPaid);
        Assert.False((await app.GetPaymentAsync(unpaid[0])).IsPaid);
    }

    /// <summary>驗證期款清單限制只適用網路匯款，ATM 更新維持忽略該欄位的既有行為。</summary>
    [Fact]
    public async Task PutAtm_WithInstallmentPaymentIds_KeepsExistingBehavior()
    {
        await using var app = await CreateAppAsync();
        var accountId = await app.SeedAccountAsync(10000m);
        var id = await app.CreateAtmAsync(accountId, 1000m);

        var response = await app.Client.PutAsJsonAsync($"/api/withdrawals/{id}", new
        {
            amount = 1500m,
            date = "2026-07-10",
            bankAccountId = accountId,
            installmentPaymentIds = Array.Empty<int>(),
        });

        await AssertStatusAsync(HttpStatusCode.OK, response);
        Assert.Equal(8500m, await app.GetBalanceAsync(accountId));
    }

    /// <summary>驗證首次入帳但回應遺失後，以原鍵原內容重試只回放原紀錄；已關聯期款已結清也不影響回放。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PostTransfer_RetryAfterLostResponse_KeepsSingleRecord(bool linked)
    {
        await using var app = await CreateAppAsync();
        var accountId = await app.SeedAccountAsync(10000m);
        var card = await app.SeedCardAsync();
        var ids = await app.SeedInstallmentAsync(card, [(3000m, "2026-07-15")]);
        var request = linked
            ? Transfer(accountId, card, "2026-07", ids, 3000m, 3000m)
            : UnlinkedTransfer(accountId, card, 3000m);
        app.UseNewKey();

        await AssertStatusAsync(HttpStatusCode.Created, await app.Client.PostAsJsonAsync("/api/withdrawals", request));
        var retry = await app.Client.PostAsJsonAsync("/api/withdrawals", request);

        await AssertStatusAsync(HttpStatusCode.Created, retry);
        Assert.Equal("true", retry.Headers.GetValues("X-Idempotent-Replay").Single());
        Assert.Equal(7000m, await app.GetBalanceAsync(accountId));
        Assert.Equal(1, await app.CountAsync(db => db.Withdrawals));
        Assert.Equal(linked, (await app.GetPaymentAsync(ids[0])).IsPaid);
    }

    // ---------- 測試輔助 ----------

    /// <summary>核對列表摘要的總流出、ATM 與網路匯款分型合計。</summary>
    private static void AssertOutflow(JsonDocument list, decimal total, decimal atm, decimal transfer, int transferCount)
    {
        var summary = list.RootElement.GetProperty("summary");
        Assert.Equal(total, summary.GetProperty("totalAmount").GetDecimal());
        Assert.Equal(atm, summary.GetProperty("atmAmount").GetDecimal());
        Assert.Equal(transfer, summary.GetProperty("cardTransferAmount").GetDecimal());
        Assert.Equal(transferCount, summary.GetProperty("cardTransferCount").GetInt32());
    }

    /// <summary>建立 ATM 建立 payload。</summary>
    private static object Atm(int accountId, decimal amount, decimal? confirmedResultingBalance = null)
        => new
        {
            kind = "Atm",
            amount,
            date = "2026-07-10",
            bankAccountId = accountId,
            confirmedResultingBalance,
        };

    /// <summary>建立 ATM 修改 payload。</summary>
    private static object AtmUpdate(
        int accountId,
        decimal amount,
        string date = "2026-07-10",
        string? description = null,
        decimal? confirmedResultingBalance = null)
        => new { amount, date, bankAccountId = accountId, description, confirmedResultingBalance };

    /// <summary>建立網路匯款 payload。</summary>
    private static object Transfer(
        int accountId,
        int cardId,
        string dueMonth,
        int[] ids,
        decimal amount,
        decimal expectedSelectedTotal,
        decimal? confirmedDifference = null,
        decimal? confirmedResultingBalance = null)
        => new
        {
            kind = "CardTransfer",
            amount,
            date = "2026-07-10",
            bankAccountId = accountId,
            cardId,
            dueMonth,
            installmentPaymentIds = ids,
            expectedSelectedTotal,
            confirmedDifference,
            confirmedResultingBalance,
        };

    /// <summary>建立明確不關聯期款的匯款 payload；刻意不帶勾選合計與差額確認。</summary>
    private static object UnlinkedTransfer(
        int accountId,
        int cardId,
        decimal amount,
        decimal? confirmedResultingBalance = null)
        => new
        {
            kind = "CardTransfer",
            amount,
            date = "2026-07-10",
            bankAccountId = accountId,
            cardId,
            dueMonth = "2026-07",
            installmentPaymentIds = Array.Empty<int>(),
            confirmedResultingBalance,
        };

    /// <summary>建立銀行帳戶編輯表單 payload。</summary>
    private static object AccountForm(decimal balance, DateTime updatedAt)
        => new
        {
            bankName = "測試銀行",
            accountNumber = "12345",
            currencyCode = "TWD",
            balance,
            accountType = "活期",
            updatedAt,
        };

    /// <summary>讀取回應 JSON。</summary>
    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response)
        => JsonDocument.Parse(await response.Content.ReadAsStringAsync());

    /// <summary>斷言狀態碼並在失敗時附上回應內容。</summary>
    private static async Task AssertStatusAsync(HttpStatusCode expected, HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"Expected {expected}, got {response.StatusCode}: {body}");
    }

    /// <summary>斷言 ProblemDetails 狀態碼與機器可讀 code，回傳內容供進一步檢查。</summary>
    private static async Task<JsonDocument> AssertProblemCodeAsync(
        HttpResponseMessage response,
        HttpStatusCode expected,
        string code)
    {
        await AssertStatusAsync(expected, response);
        var document = await ReadJsonAsync(response);
        Assert.Equal(code, document.RootElement.GetProperty("code").GetString());
        return document;
    }

    /// <summary>建立含提款、分期、交易、帳戶、卡片與消費查詢端點的隔離 SQLite 測試 host。</summary>
    private static async Task<TestApp> CreateAppAsync()
    {
        var connectionString = $"Data Source=withdrawal-test-{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Development,
        });
        builder.WebHost.UseTestServer();
        builder.Services.AddDbContext<AppDbContext>(options => options.UseSqlite(connectionString));
        builder.Services.Configure<TimeZoneOptions>(options => options.Default = "Asia/Taipei");
        builder.Services.AddSingleton<TimeZoneService>();
        builder.Services.AddScoped<TransactionCommandService>();
        builder.Services.AddScoped<InstallmentCommandService>();
        builder.Services.AddScoped<WithdrawalCommandService>();
        builder.Services.AddScoped<TransactionDefaultsService>();
        builder.Services.AddScoped<ConsumptionQueryService>();
        builder.Services.ConfigureHttpJsonOptions(options =>
        {
            options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
            options.SerializerOptions.ReferenceHandler = ReferenceHandler.IgnoreCycles;
        });
        var app = builder.Build();
        app.MapWithdrawalEndpoints();
        app.MapInstallmentEndpoints();
        app.MapTransactionEndpoints();
        app.MapBankAccountEndpoints();
        app.MapCreditCardEndpoints();
        app.MapConsumptionEndpoints();
        using (var scope = app.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreatedAsync();
        await app.StartAsync();
        return new TestApp(app, connection);
    }

    /// <summary>封裝測試 host、固定 HTTP client 與直接資料庫存取輔助。</summary>
    private sealed record TestApp(WebApplication App, SqliteConnection Connection) : IAsyncDisposable
    {
        public HttpClient Client { get; } = App.GetTestClient();

        /// <summary>以新的冪等鍵送出建立命令。</summary>
        public Task<HttpResponseMessage> PostAsync(object payload)
        {
            UseNewKey();
            return Client.PostAsJsonAsync("/api/withdrawals", payload);
        }

        /// <summary>替固定 client 換上新的 Idempotency-Key。</summary>
        public void UseNewKey()
        {
            Client.DefaultRequestHeaders.Remove("Idempotency-Key");
            Client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        }

        /// <summary>經 API 建立同步 ATM 並回傳識別碼。</summary>
        public async Task<int> CreateAtmAsync(int accountId, decimal amount)
        {
            var response = await PostAsync(Atm(accountId, amount));
            await AssertStatusAsync(HttpStatusCode.Created, response);
            using var body = await ReadJsonAsync(response);
            return body.RootElement.GetProperty("id").GetInt32();
        }

        /// <summary>經 API 建立網路匯款並回傳識別碼。</summary>
        public async Task<int> CreateTransferAsync(
            int accountId,
            int cardId,
            string dueMonth,
            int[] ids,
            decimal amount,
            decimal expected,
            decimal? confirmedDifference = null)
        {
            var response = await PostAsync(Transfer(accountId, cardId, dueMonth, ids, amount, expected, confirmedDifference));
            await AssertStatusAsync(HttpStatusCode.Created, response);
            using var body = await ReadJsonAsync(response);
            return body.RootElement.GetProperty("id").GetInt32();
        }

        /// <summary>經 API 建立未關聯期款的匯款並回傳識別碼。</summary>
        public async Task<int> CreateUnlinkedTransferAsync(int accountId, int cardId, decimal amount)
        {
            var response = await PostAsync(UnlinkedTransfer(accountId, cardId, amount));
            await AssertStatusAsync(HttpStatusCode.Created, response);
            using var body = await ReadJsonAsync(response);
            return body.RootElement.GetProperty("id").GetInt32();
        }

        /// <summary>讀取成功的 GET 回應 JSON。</summary>
        public async Task<JsonDocument> GetJsonAsync(string path)
        {
            var response = await Client.GetAsync(path);
            await AssertStatusAsync(HttpStatusCode.OK, response);
            return await ReadJsonAsync(response);
        }

        /// <summary>讀取涵蓋刷卡日與匯款日的消費總額。</summary>
        public async Task<decimal> GetConsumptionAsync()
        {
            using var body = await GetJsonAsync("/api/consumption?startDate=2026-06-01&endDate=2026-07-31");
            return body.RootElement.GetProperty("summary").GetProperty("totalAmount").GetDecimal();
        }

        /// <summary>直接建立銀行帳戶。</summary>
        public Task<int> SeedAccountAsync(decimal balance, string currency = "TWD")
            => WithDbAsync(async db =>
            {
                var account = new BankAccount
                {
                    BankName = "測試銀行",
                    AccountNumber = "12345",
                    AccountType = "活期",
                    CurrencyCode = currency,
                    Balance = balance,
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow,
                };
                db.BankAccounts.Add(account);
                await db.SaveChangesAsync();
                return account.Id;
            });

        /// <summary>直接建立信用卡。</summary>
        public Task<int> SeedCardAsync()
            => WithDbAsync(async db =>
            {
                var card = new CreditCard { BankName = "測試卡", LastFourDigits = "1234", StatementDay = 1, DueDay = 15 };
                db.CreditCards.Add(card);
                await db.SaveChangesAsync();
                return card.Id;
            });

        /// <summary>直接建立分期與其期款，回傳依期別排序的期款識別。</summary>
        public Task<int[]> SeedInstallmentAsync(
            int cardId,
            (decimal Amount, string DueDate)[] payments,
            bool paid = false,
            int? transactionId = null)
            => WithDbAsync(async db =>
            {
                var installment = new Installment
                {
                    CardId = cardId,
                    TransactionId = transactionId,
                    TotalAmount = payments.Sum(item => item.Amount),
                    Periods = payments.Length,
                    PerPeriod = payments[0].Amount,
                    PurchaseDate = new DateOnly(2026, 6, 20),
                    Description = "測試分期",
                };
                for (var index = 0; index < payments.Length; index++)
                {
                    installment.Payments.Add(new InstallmentPayment
                    {
                        Period = index + 1,
                        Amount = payments[index].Amount,
                        DueDate = DateOnly.Parse(payments[index].DueDate),
                        IsPaid = paid,
                        PaidDate = paid ? new DateOnly(2026, 7, 1) : null,
                    });
                }
                db.Installments.Add(installment);
                await db.SaveChangesAsync();
                return installment.Payments.OrderBy(payment => payment.Period).Select(payment => payment.Id).ToArray();
            });

        /// <summary>直接建立分期來源交易。</summary>
        public Task<int> SeedTransactionAsync(decimal amount)
            => WithDbAsync(async db =>
            {
                var category = new Category { Name = "購物", Type = CategoryType.Expense };
                db.Categories.Add(category);
                await db.SaveChangesAsync();
                var transaction = new Transaction
                {
                    Type = TransactionType.Expense,
                    Amount = amount,
                    Date = new DateOnly(2026, 6, 20),
                    Description = "分期來源",
                    CategoryId = category.Id,
                };
                db.Transactions.Add(transaction);
                await db.SaveChangesAsync();
                return transaction.Id;
            });

        /// <summary>直接建立升級前的未同步歷史提款。</summary>
        public Task<int> SeedLegacyWithdrawalAsync(int accountId, decimal amount)
            => WithDbAsync(async db =>
            {
                var withdrawal = new Withdrawal { BankAccountId = accountId, Amount = amount, Date = new DateOnly(2026, 1, 5) };
                db.Withdrawals.Add(withdrawal);
                await db.SaveChangesAsync();
                return withdrawal.Id;
            });

        /// <summary>直接修改帳戶餘額，模擬其後的其他異動。</summary>
        public Task SetBalanceAsync(int accountId, decimal balance)
            => WithDbAsync(async db =>
            {
                (await db.BankAccounts.SingleAsync(item => item.Id == accountId)).Balance = balance;
                return await db.SaveChangesAsync();
            });

        /// <summary>直接修改帳戶幣別，模擬扣帳後幣別變更。</summary>
        public Task ChangeAccountCurrencyAsync(int accountId, string currency)
            => WithDbAsync(async db =>
            {
                (await db.BankAccounts.SingleAsync(item => item.Id == accountId)).CurrencyCode = currency;
                return await db.SaveChangesAsync();
            });

        /// <summary>讀取帳戶目前餘額。</summary>
        public Task<decimal> GetBalanceAsync(int accountId)
            => WithDbAsync(db => db.BankAccounts.Where(item => item.Id == accountId).Select(item => item.Balance).SingleAsync());

        /// <summary>讀取期款目前狀態。</summary>
        public Task<InstallmentPayment> GetPaymentAsync(int paymentId)
            => WithDbAsync(db => db.InstallmentPayments.AsNoTracking().SingleAsync(item => item.Id == paymentId));

        /// <summary>計算指定資料表筆數。</summary>
        public Task<int> CountAsync<T>(Func<AppDbContext, IQueryable<T>> table)
            => WithDbAsync(db => table(db).CountAsync());

        /// <summary>以獨立 scope 存取資料庫。</summary>
        private async Task<T> WithDbAsync<T>(Func<AppDbContext, Task<T>> action)
        {
            await using var scope = App.Services.CreateAsyncScope();
            return await action(scope.ServiceProvider.GetRequiredService<AppDbContext>());
        }

        /// <summary>釋放 host 與 SQLite 連線。</summary>
        public async ValueTask DisposeAsync()
        {
            await App.StopAsync();
            await App.DisposeAsync();
            await Connection.DisposeAsync();
        }
    }
}
