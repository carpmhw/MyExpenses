using MyExpenses.Api.Models;

namespace MyExpenses.Api.Models.Requests;

/// <summary>
/// 新增或整筆取代範本的內容。欄位白名單即此 record；跨類型欄位由服務以欄位錯誤拒絕，
/// 不靜默丟棄，避免使用者以為已保存。
/// </summary>
public sealed record TransactionTemplateRequest(
    string? Name,
    TransactionTemplateKind? Kind,
    decimal? Amount,
    int? CategoryId,
    int? PaymentMethodId,
    int? CardId,
    string? Description,
    string? Notes,
    int? Periods);
