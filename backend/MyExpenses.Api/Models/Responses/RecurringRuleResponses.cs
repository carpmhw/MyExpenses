using MyExpenses.Api.Models;

namespace MyExpenses.Api.Models.Responses;

/// <summary>規則目前狀態；Ended 代表已過截止日，Terminated 代表使用者終止。</summary>
public enum RecurringRuleStatus
{
    Active,
    Paused,
    Ended,
    Terminated,
}

/// <summary>規則某日起生效的金額與描述。</summary>
public sealed record RecurringRuleVersionResponse(DateOnly EffectiveFrom, decimal Amount, string Description);

/// <summary>同一金額的期數，供說明年度估算依據。</summary>
public sealed record RecurringEstimateBasis(decimal Amount, int Count);

/// <summary>
/// 本曆年費用：計畫值依目前規則與狀態延續推估、排除已略過；實際值為已確認且來源仍存在的入帳金額，兩者分列。
/// </summary>
public sealed record RecurringAnnualEstimate(
    int Year,
    decimal PlannedAmount,
    int PlannedCount,
    IReadOnlyList<RecurringEstimateBasis> Basis,
    decimal ActualAmount,
    int ActualCount);

/// <summary>規則內容、目前生效版本與按需計算的待辦、續訂及年度資訊。</summary>
public sealed record RecurringRuleResponse(
    int Id,
    RecurringRuleKind Kind,
    int? CategoryId,
    int? PaymentMethodId,
    int? CardId,
    string? Notes,
    bool IsSubscription,
    DateOnly StartDate,
    RecurringIntervalUnit IntervalUnit,
    int IntervalCount,
    DateOnly? EndDate,
    DateOnly? TerminatedOn,
    RecurringRuleStatus Status,
    decimal Amount,
    string Description,
    RecurringRuleVersionResponse? ScheduledChange,
    TransactionTemplateReferences References,
    int PendingCount,
    DateOnly? NextDueDate,
    RecurringAnnualEstimate AnnualEstimate,
    DateTime CreatedAt,
    DateTime UpdatedAt);

/// <summary>儲存前預覽：回溯起日會產生幾筆待辦，以及今天之後的下一次日期。</summary>
public sealed record RecurringRulePreview(int PendingCount, DateOnly? FirstPendingDate, DateOnly? NextDueDate);

/// <summary>一期待確認項目；內容取自該到期日生效的規則版本。</summary>
public sealed record RecurringPendingItem(
    int RuleId,
    DateOnly DueDate,
    RecurringRuleKind Kind,
    bool IsSubscription,
    decimal Amount,
    string Description,
    int? CategoryId,
    int? PaymentMethodId,
    int? CardId,
    string? Notes,
    TransactionTemplateReferences References);

/// <summary>待辦分頁；Total 為完整筆數，不受分頁影響。</summary>
public sealed record RecurringPendingPage(IReadOnlyList<RecurringPendingItem> Items, int Total, int Page, int PageSize);

/// <summary>已處理期別；SourceAvailable 為 false 代表來源交易或刷卡已刪除，該期仍不會重新出現。</summary>
public sealed record RecurringHistoryItem(
    int RuleId,
    DateOnly DueDate,
    RecurringOccurrenceStatus Status,
    DateTime ProcessedAtUtc,
    string Description,
    int? TransactionId,
    int? InstallmentId,
    bool SourceAvailable);

/// <summary>處理紀錄分頁。</summary>
public sealed record RecurringHistoryPage(IReadOnlyList<RecurringHistoryItem> Items, int Total, int Page, int PageSize);

/// <summary>確認或略過後的期別終態；Replayed 表示回傳的是先前已提交的結果。</summary>
public sealed record RecurringOccurrenceResult(
    int RuleId,
    DateOnly DueDate,
    RecurringOccurrenceStatus Status,
    int? TransactionId,
    int? InstallmentId,
    bool Replayed);
