namespace MyExpenses.Api.Models.Requests;

/// <summary>
/// 建立提款或網路匯款的命令；刻意不含同步旗標與導覽物件，避免用戶端偽造扣款狀態。
/// </summary>
public sealed class CreateWithdrawalRequest
{
    public WithdrawalKind? Kind { get; set; }
    /// <summary>實際自帳戶流出的原幣金額。</summary>
    public decimal Amount { get; set; }
    public DateOnly? Date { get; set; }
    public int? BankAccountId { get; set; }
    public string? Description { get; set; }
    public int? CardId { get; set; }
    /// <summary>網路匯款結清的截止年月（yyyy-MM）。</summary>
    public string? DueMonth { get; set; }
    public List<int>? InstallmentPaymentIds { get; set; }
    /// <summary>用戶端核對時看到的勾選合計；與伺服器重讀結果不符時拒絕。</summary>
    public decimal? ExpectedSelectedTotal { get; set; }
    /// <summary>使用者已確認的有號差額。</summary>
    public decimal? ConfirmedDifference { get; set; }
    /// <summary>使用者已確認的扣款後負餘額。</summary>
    public decimal? ConfirmedResultingBalance { get; set; }
}

/// <summary>修改提款或網路匯款；網路匯款只接受變更說明，其餘欄位若與原值不同即拒絕。</summary>
public sealed class UpdateWithdrawalRequest
{
    public WithdrawalKind? Kind { get; set; }
    public decimal Amount { get; set; }
    public DateOnly? Date { get; set; }
    public int? BankAccountId { get; set; }
    public string? Description { get; set; }
    public int? CardId { get; set; }
    public string? DueMonth { get; set; }
    /// <summary>使用者已確認的扣款後負餘額。</summary>
    public decimal? ConfirmedResultingBalance { get; set; }
}
