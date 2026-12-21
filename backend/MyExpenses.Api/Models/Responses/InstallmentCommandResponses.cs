using MyExpenses.Api.Models;
using System.Text.Json.Serialization;

namespace MyExpenses.Api.Models.Responses;

/// <summary>Returns the canonical aggregate created by an installment purchase command.</summary>
public sealed record InstallmentPurchaseResponse(
    TransactionCommandResponse Transaction,
    InstallmentCommandResponse Installment)
{
    [JsonIgnore]
    public bool Replayed { get; init; }
}

/// <summary>Returns the canonical installment aggregate after a command completes.</summary>
public sealed record InstallmentCommandResponse(
    int Id,
    int? TransactionId,
    int? CardId,
    decimal TotalAmount,
    int Periods,
    decimal PerPeriod,
    int RemainingPeriods,
    DateOnly PurchaseDate,
    DateTime CreatedAt,
    InstallmentStatus Status,
    string? Description,
    int? CategoryId,
    string? CategoryName,
    TransactionCommandResponse? Transaction,
    CreditCardCommandResponse? Card,
    IReadOnlyList<InstallmentPaymentCommandResponse> Payments)
{
    [JsonIgnore]
    public bool Replayed { get; init; }
}

/// <summary>Returns only non-cyclic transaction fields needed by an installment command response.</summary>
public sealed record TransactionCommandResponse(
    int Id,
    TransactionType Type,
    decimal Amount,
    DateOnly Date,
    string? Description,
    string? Notes,
    int CategoryId,
    int? PaymentMethodId,
    DateTime CreatedAt);

/// <summary>Returns only non-cyclic credit-card fields needed by an installment command response.</summary>
public sealed record CreditCardCommandResponse(
    int Id,
    string BankName,
    string LastFourDigits,
    string? CardNetwork,
    int StatementDay,
    int DueDay,
    decimal CreditLimit);

/// <summary>Returns one payment schedule row without its parent navigation property.</summary>
public sealed record InstallmentPaymentCommandResponse(
    int Id,
    int InstallmentId,
    int Period,
    decimal Amount,
    DateOnly? PaidDate,
    bool IsPaid,
    DateOnly? DueDate,
    int? LinkedWithdrawalId = null);

/// <summary>以卡片與截止年月彙總的未繳期款群組；DueMonth 為 null 表示未定期限。</summary>
public sealed record UnpaidPaymentGroup(
    int? CardId,
    string? CardBankName,
    string? CardLastFourDigits,
    string? DueMonth,
    DateOnly? EarliestDueDate,
    int Count,
    decimal Amount);

/// <summary>
/// 完整未繳期款彙總，不受交易或分期列表分頁影響。RecentThrough 為系統業務日的下月末，
/// RecentAmount 為截止日不晚於該日（含逾期）的未繳合計，不含未定期限。
/// </summary>
public sealed record UnpaidPaymentGroupsResponse(
    IReadOnlyList<UnpaidPaymentGroup> Items,
    int GroupCount,
    int PaymentCount,
    decimal TotalAmount,
    DateOnly RecentThrough,
    decimal RecentAmount);

/// <summary>單一未繳期款與其原交易資訊。</summary>
public sealed record UnpaidPaymentItem(
    int PaymentId,
    int InstallmentId,
    int Period,
    int Periods,
    decimal Amount,
    DateOnly? DueDate,
    string? Description,
    DateOnly PurchaseDate,
    int? TransactionId,
    int? CardId);

/// <summary>指定卡片與截止月份的全部未繳期款。</summary>
public sealed record UnpaidPaymentItemsResponse(
    int? CardId,
    string? DueMonth,
    IReadOnlyList<UnpaidPaymentItem> Items,
    int Count,
    decimal TotalAmount);
