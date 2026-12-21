using MyExpenses.Api.Models;

namespace MyExpenses.Api.Models.Requests;

/// <summary>
/// 新增週期規則或預覽回溯待辦。節奏、類型與參照建立後不可修改；跨類型欄位以欄位錯誤拒絕，不靜默丟棄。
/// </summary>
public sealed record RecurringRuleRequest(
    RecurringRuleKind? Kind,
    decimal? Amount,
    string? Description,
    int? CategoryId,
    int? PaymentMethodId,
    int? CardId,
    string? Notes,
    bool IsSubscription,
    DateOnly? StartDate,
    RecurringIntervalUnit? IntervalUnit,
    int? IntervalCount,
    DateOnly? EndDate);

/// <summary>修改規則；只有金額與描述可改，隔天生效。</summary>
public sealed record RecurringRuleChangeRequest(decimal? Amount, string? Description);

/// <summary>確認一期的入帳草稿；預填該期規則內容，使用者可修改當次金額、日期或修正失效參照，不回寫規則。</summary>
public sealed record RecurringConfirmRequest(
    decimal? Amount,
    DateOnly? Date,
    string? Description,
    int? CategoryId,
    int? PaymentMethodId,
    int? CardId,
    string? Notes);
