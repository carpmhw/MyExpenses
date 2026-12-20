using MyExpenses.Api.Models;

namespace MyExpenses.Api.Models.Responses;

/// <summary>
/// 範本參照的目前狀態：Unset 代表範本未指定（套用時可用預設值），
/// Invalid 代表曾指定但已刪除或不再相容（套用時須使用者重選，不可改用預設值）。
/// </summary>
public enum TemplateReferenceState
{
    Unset,
    Valid,
    Invalid,
}

/// <summary>範本三種參照各自的狀態；不適用於該類型的參照固定為 Unset。</summary>
public sealed record TransactionTemplateReferences(
    TemplateReferenceState Category,
    TemplateReferenceState PaymentMethod,
    TemplateReferenceState Card);

/// <summary>範本內容與讀取當下解析出的參照狀態。</summary>
public sealed record TransactionTemplateResponse(
    int Id,
    string Name,
    TransactionTemplateKind Kind,
    decimal? Amount,
    int? CategoryId,
    int? PaymentMethodId,
    int? CardId,
    string? Description,
    string? Notes,
    int? Periods,
    TransactionTemplateReferences References,
    DateTime CreatedAt,
    DateTime UpdatedAt);
