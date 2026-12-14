namespace MyExpenses.Api.Models.Responses;

/// <summary>提款與轉帳的無循環回應，含扣款帳戶現況與匯款結清明細。</summary>
public sealed record WithdrawalResponse(
    int Id,
    WithdrawalKind Kind,
    decimal Amount,
    DateOnly Date,
    string? Description,
    int BankAccountId,
    WithdrawalBankAccountResponse BankAccount,
    bool BalanceApplied,
    string? AppliedCurrencyCode,
    int? CardId,
    WithdrawalCardResponse? Card,
    string? DueMonth,
    decimal? SelectedTotal,
    decimal? Difference,
    IReadOnlyList<WithdrawalPaymentResponse> Payments);

/// <summary>扣款帳戶摘要；UpdatedAt 供帳戶編輯表單偵測過期資料。</summary>
public sealed record WithdrawalBankAccountResponse(
    int Id,
    string BankName,
    string AccountNumber,
    string CurrencyCode,
    decimal Balance,
    DateTime UpdatedAt);

/// <summary>匯款繳納的信用卡摘要。</summary>
public sealed record WithdrawalCardResponse(int Id, string BankName, string LastFourDigits);

/// <summary>匯款結清的單一期款。</summary>
public sealed record WithdrawalPaymentResponse(
    int InstallmentPaymentId,
    int InstallmentId,
    int Period,
    int Periods,
    decimal Amount,
    DateOnly? DueDate,
    string? Description);
