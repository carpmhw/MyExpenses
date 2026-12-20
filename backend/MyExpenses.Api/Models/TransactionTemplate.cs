namespace MyExpenses.Api.Models;

/// <summary>範本對應的記帳類型；決定哪些欄位可填，三者互斥。</summary>
public enum TransactionTemplateKind
{
    Income,
    Expense,
    CreditCard,
}

/// <summary>
/// 使用者具名保存的常用交易欄位。只存可重複使用的內容，不存日期、交易身分、付款進度或重試資訊。
/// 參照欄位刻意不設外鍵：範本不得阻止類別、支付方式或卡片刪除；三張參照表皆為 AUTOINCREMENT，
/// 刪除後原 ID 不會被新資料重用，因此讀取時查不到即判定為失效。
/// </summary>
public class TransactionTemplate
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public TransactionTemplateKind Kind { get; set; }
    /// <summary>一般收支的金額或刷卡總額；可留空，留空時套用後由使用者填寫。</summary>
    public decimal? Amount { get; set; }
    public int? CategoryId { get; set; }
    /// <summary>只用於一般收支。</summary>
    public int? PaymentMethodId { get; set; }
    /// <summary>只用於刷卡。</summary>
    public int? CardId { get; set; }
    public string? Description { get; set; }
    /// <summary>只用於一般收支。</summary>
    public string? Notes { get; set; }
    /// <summary>只用於刷卡，必填 1–60 期。</summary>
    public int? Periods { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}
