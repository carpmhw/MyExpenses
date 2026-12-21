using System.Data.Common;
using System.Net;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using MyExpenses.Api.Data;
using MyExpenses.Api.Models;
using MyExpenses.Api.Models.Requests;
using MyExpenses.Api.Models.Responses;

namespace MyExpenses.Api.Services;

/// <summary>
/// 逐期確認與略過。確認在單一 SQLite 交易中寫入一般交易或單期刷卡、冪等收據與期別處理紀錄，
/// 共用 <see cref="TransactionCommandService"/>／<see cref="InstallmentCommandService"/> 的驗證與寫入核心；
/// 略過只寫處理紀錄，不建立任何財務命令。每期以規則 ID 加原到期日識別，唯一限制保證只有一個終態。
/// </summary>
public sealed class RecurringOccurrenceService(
    AppDbContext db,
    TransactionCommandService transactions,
    InstallmentCommandService installments,
    TimeZoneService timeZone,
    TimeProvider timeProvider)
{
    private const string ConfirmOperation = "recurring-occurrence.confirm";
    private static readonly ConditionalWeakTable<DbConnection, SemaphoreSlim> CommandGates = new();

    /// <summary>
    /// 以使用者確認的草稿入帳。先核對收據（同鍵同內容回放、同鍵異內容 409），再重新驗證期別資格與內容；
    /// 結果不明時呼叫端以原鍵與原內容重送即可取得同一結果。
    /// </summary>
    public async Task<RecurringOccurrenceResult> ConfirmAsync(
        int ruleId,
        DateOnly dueDate,
        RecurringConfirmRequest request,
        string? idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        if (!Guid.TryParse(idempotencyKey, out var parsedKey))
            throw Error(HttpStatusCode.BadRequest, "確認需要有效的 Idempotency-Key", "idempotency_key_required");
        var key = parsedKey.ToString("D");
        var rule = await LoadRuleAsync(ruleId, cancellationToken);
        var hash = IdempotencyRequestHasher.Compute(new
        {
            ruleId,
            dueDate = dueDate.ToString("yyyy-MM-dd"),
            amount = request.Amount,
            date = request.Date?.ToString("yyyy-MM-dd"),
            description = request.Description?.Trim(),
            notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim(),
            categoryId = request.CategoryId,
            paymentMethodId = request.PaymentMethodId,
            cardId = request.CardId,
        });

        var gate = CommandGates.GetValue(db.Database.GetDbConnection(), static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (await FindReceiptAsync(key, hash, cancellationToken) is { } replay)
                return replay;
            await EnsurePendingAsync(rule, dueDate, cancellationToken);
            var write = await PrepareWriteAsync(rule, request, cancellationToken);

            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                if (await FindReceiptAsync(key, hash, cancellationToken) is { } committed)
                {
                    await transaction.CommitAsync(cancellationToken);
                    return committed;
                }
                await EnsurePendingAsync(rule, dueDate, cancellationToken);
                var (transactionId, installmentId) = await write(cancellationToken);
                var now = timeProvider.GetUtcNow().UtcDateTime;
                db.IdempotencyRecords.Add(new IdempotencyRecord
                {
                    Key = key, Operation = ConfirmOperation, RequestHash = hash,
                    TransactionId = transactionId, InstallmentId = installmentId, CreatedAt = now,
                });
                db.RecurringOccurrences.Add(new RecurringOccurrence
                {
                    RuleId = ruleId, DueDate = dueDate, Status = RecurringOccurrenceStatus.Confirmed, ProcessedAtUtc = now,
                    IdempotencyKey = key, TransactionId = transactionId, InstallmentId = installmentId,
                });
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return new RecurringOccurrenceResult(ruleId, dueDate, RecurringOccurrenceStatus.Confirmed, transactionId, installmentId, false);
            }
            catch (DbUpdateException)
            {
                // 另一條連線先處理了同一期或同一把鍵：回復後依已提交的狀態回放或回報衝突。
                await transaction.RollbackAsync(cancellationToken);
                db.ChangeTracker.Clear();
                if (await FindReceiptAsync(key, hash, cancellationToken) is { } raced)
                    return raced;
                await EnsurePendingAsync(rule, dueDate, cancellationToken);
                throw Error(HttpStatusCode.Conflict, "確認無法完成，請稍後重試", "occurrence_conflict");
            }
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>略過一期：不建立財務資料；重複略過回傳同一終態，已確認的期別不可略過。</summary>
    public async Task<RecurringOccurrenceResult> SkipAsync(int ruleId, DateOnly dueDate, CancellationToken cancellationToken = default)
    {
        var rule = await LoadRuleAsync(ruleId, cancellationToken);
        if (await FindSkippedAsync(ruleId, dueDate, cancellationToken) is { } skipped)
            return skipped;
        await EnsurePendingAsync(rule, dueDate, cancellationToken);
        db.RecurringOccurrences.Add(new RecurringOccurrence
        {
            RuleId = ruleId, DueDate = dueDate, Status = RecurringOccurrenceStatus.Skipped,
            ProcessedAtUtc = timeProvider.GetUtcNow().UtcDateTime,
        });
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // 與另一個確認或略過競爭時，以唯一限制擋下後依已提交的終態回應。
            db.ChangeTracker.Clear();
            if (await FindSkippedAsync(ruleId, dueDate, cancellationToken) is { } raced)
                return raced;
            throw Error(HttpStatusCode.Conflict, "此期已確認入帳", "occurrence_processed");
        }
        return new RecurringOccurrenceResult(ruleId, dueDate, RecurringOccurrenceStatus.Skipped, null, null, false);
    }

    /// <summary>
    /// 依規則類型把草稿轉成一般交易或單期刷卡，並以原命令的規則驗證參照；回傳在呼叫端交易內執行的寫入。
    /// 類型由規則決定，草稿不能改成另一種；失效參照在此拒絕，不會落帳。
    /// </summary>
    private async Task<Func<CancellationToken, Task<(int? TransactionId, int? InstallmentId)>>> PrepareWriteAsync(
        RecurringRule rule,
        RecurringConfirmRequest request,
        CancellationToken cancellationToken)
    {
        if (request.Date is null)
            throw Error(HttpStatusCode.BadRequest, "請選擇入帳日期", "invalid_draft");
        if (rule.Kind == RecurringRuleKind.CreditCard)
        {
            if (request.PaymentMethodId is not null || !string.IsNullOrWhiteSpace(request.Notes))
                throw Error(HttpStatusCode.BadRequest, "刷卡不可指定支付方式或備註", "invalid_draft");
            var plan = await installments.ResolveStandaloneAsync(new CreateStandaloneInstallmentRequest
            {
                CardId = request.CardId,
                TotalAmount = request.Amount ?? 0m,
                Periods = 1,
                PurchaseDate = request.Date.Value,
                Description = request.Description?.Trim(),
                CategoryId = request.CategoryId,
            }, cancellationToken);
            return async token => (null, (await installments.WriteStandaloneAsync(plan, token)).Id);
        }

        if (request.CardId is not null)
            throw Error(HttpStatusCode.BadRequest, "一般收支不可指定信用卡", "invalid_draft");
        var ordinary = new CreateTransactionRequest
        {
            Type = rule.Kind == RecurringRuleKind.Income ? TransactionType.Income : TransactionType.Expense,
            Amount = request.Amount ?? 0m,
            Date = request.Date,
            Description = request.Description ?? string.Empty,
            Notes = request.Notes,
            CategoryId = request.CategoryId,
            PaymentMethodId = request.PaymentMethodId,
        };
        TransactionCommandService.ValidateKeyedEnvelope(ordinary);
        var ordinaryPlan = await transactions.ResolveKeyedAsync(ordinary, cancellationToken);
        return async token => ((await transactions.WriteKeyedAsync(ordinaryPlan, token)).Id, null);
    }

    /// <summary>
    /// 確認期別仍可處理：已處理回 409；不是規則的有效日期（起日前、非週期日、截止或終止後、暫停期間）回 404；
    /// 有效但尚未到期回 409。
    /// </summary>
    private async Task EnsurePendingAsync(RecurringRule rule, DateOnly dueDate, CancellationToken cancellationToken)
    {
        if (await db.RecurringOccurrences.AnyAsync(item => item.RuleId == rule.Id && item.DueDate == dueDate, cancellationToken))
            throw Error(HttpStatusCode.Conflict, "此期已處理", "occurrence_processed");
        var cadence = new RecurringCadence(rule.StartDate, rule.IntervalUnit, rule.IntervalCount, rule.EndDate);
        var pauses = rule.Pauses.Select(pause => new RecurringPause(pause.PausedOn, pause.ResumedOn)).ToList();
        if (!RecurringScheduleCalculator.DueDates(cadence, pauses, rule.TerminatedOn, dueDate, dueDate).Any())
            throw Error(HttpStatusCode.NotFound, "沒有這一期待辦", "occurrence_not_found");
        if (dueDate > timeZone.GetLocalDate())
            throw Error(HttpStatusCode.Conflict, "此期尚未到期", "occurrence_not_due");
    }

    /// <summary>依鍵核對確認收據；鍵已用於其他操作或內容時回 409，相符時回放當時的處理結果。</summary>
    private async Task<RecurringOccurrenceResult?> FindReceiptAsync(string key, string hash, CancellationToken cancellationToken)
    {
        var receipt = await db.IdempotencyRecords.AsNoTracking().FirstOrDefaultAsync(item => item.Key == key, cancellationToken);
        if (receipt is null)
            return null;
        if (receipt.Operation != ConfirmOperation || receipt.RequestHash != hash)
            throw Error(HttpStatusCode.Conflict, "Idempotency-Key 已用於不同的請求", "idempotency_conflict");
        var occurrence = await db.RecurringOccurrences.AsNoTracking().SingleAsync(item => item.IdempotencyKey == key, cancellationToken);
        return new RecurringOccurrenceResult(occurrence.RuleId, occurrence.DueDate, occurrence.Status, occurrence.TransactionId, occurrence.InstallmentId, true);
    }

    /// <summary>讀取既有的略過紀錄；該期已確認時回 409。</summary>
    private async Task<RecurringOccurrenceResult?> FindSkippedAsync(int ruleId, DateOnly dueDate, CancellationToken cancellationToken)
    {
        var existing = await db.RecurringOccurrences.AsNoTracking()
            .SingleOrDefaultAsync(item => item.RuleId == ruleId && item.DueDate == dueDate, cancellationToken);
        return existing switch
        {
            null => null,
            { Status: RecurringOccurrenceStatus.Skipped } => new RecurringOccurrenceResult(ruleId, dueDate, existing.Status, null, null, true),
            _ => throw Error(HttpStatusCode.Conflict, "此期已確認入帳", "occurrence_processed"),
        };
    }

    /// <summary>讀取規則與暫停區間；不存在時回 404。</summary>
    private async Task<RecurringRule> LoadRuleAsync(int ruleId, CancellationToken cancellationToken)
        => await db.RecurringRules.AsNoTracking().Include(item => item.Pauses)
               .SingleOrDefaultAsync(item => item.Id == ruleId, cancellationToken)
           ?? throw Error(HttpStatusCode.NotFound, "規則不存在", "rule_not_found");

    /// <summary>建立帶機器可讀代碼的命令錯誤。</summary>
    private static FinancialCommandException Error(HttpStatusCode status, string detail, string code)
        => new((int)status, "Recurring occurrence command failed", detail, code);
}
