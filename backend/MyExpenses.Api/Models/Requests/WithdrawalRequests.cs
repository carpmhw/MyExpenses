using System.Text.Json;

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
    /// <summary>網路匯款繳納的截止年月（yyyy-MM）。</summary>
    public string? DueMonth { get; set; }
    /// <summary>要結清的期款；網路匯款必填，明確的空陣列代表只記錄扣款、不關聯期款，漏傳或 null 會被拒絕。</summary>
    public List<int>? InstallmentPaymentIds { get; set; }
    /// <summary>用戶端核對時看到的勾選合計；與伺服器重讀結果不符時拒絕，未關聯期款時不可指定。</summary>
    public decimal? ExpectedSelectedTotal { get; set; }
    /// <summary>使用者已確認的有號差額。</summary>
    public decimal? ConfirmedDifference { get; set; }
    /// <summary>使用者已確認的扣款後負餘額。</summary>
    public decimal? ConfirmedResultingBalance { get; set; }
}

/// <summary>修改提款或網路匯款；網路匯款只接受變更說明，其餘欄位若與原值不同、或帶有期款清單即拒絕。</summary>
public sealed class UpdateWithdrawalRequest
{
    public WithdrawalKind? Kind { get; set; }
    public decimal Amount { get; set; }
    public DateOnly? Date { get; set; }
    public int? BankAccountId { get; set; }
    public string? Description { get; set; }
    public int? CardId { get; set; }
    public string? DueMonth { get; set; }
    /// <summary>僅用來辨識用戶端是否送出期款清單（省略為 Undefined，明確 null 為 Null）；不解析也不套用內容。</summary>
    public JsonElement InstallmentPaymentIds { get; set; }
    /// <summary>使用者已確認的扣款後負餘額。</summary>
    public decimal? ConfirmedResultingBalance { get; set; }
}
