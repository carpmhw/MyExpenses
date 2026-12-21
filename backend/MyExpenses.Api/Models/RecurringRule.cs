namespace MyExpenses.Api.Models;

/// <summary>週期規則的記帳類型；刷卡規則每期確認時建立一筆單期刷卡。</summary>
public enum RecurringRuleKind
{
    Income,
    Expense,
    CreditCard,
}

/// <summary>間隔單位；季、半年、年以 3、6、12 個月表示。</summary>
public enum RecurringIntervalUnit
{
    Week,
    Month,
}

/// <summary>已處理期別的終態；未處理的期別不寫入資料庫，由規則按需推導。</summary>
public enum RecurringOccurrenceStatus
{
    Confirmed,
    Skipped,
}

/// <summary>
/// 固定收支或訂閱規則。節奏、類型與參照建立後不可修改（需終止後重建）；
/// 金額與描述放在版本中，修改隔天生效。參照不設外鍵，與範本相同由讀取時判定失效。
/// </summary>
public class RecurringRule
{
    public int Id { get; set; }
    public RecurringRuleKind Kind { get; set; }
    /// <summary>一般收支必填且須同型；刷卡為選填支出類別。</summary>
    public int? CategoryId { get; set; }
    /// <summary>只用於一般收支，選填且不可為信用卡支付方式。</summary>
    public int? PaymentMethodId { get; set; }
    /// <summary>只用於刷卡，必填。</summary>
    public int? CardId { get; set; }
    /// <summary>只用於一般收支。</summary>
    public string? Notes { get; set; }
    /// <summary>只有支出與刷卡可標記為訂閱。</summary>
    public bool IsSubscription { get; set; }
    public DateOnly StartDate { get; set; }
    public RecurringIntervalUnit IntervalUnit { get; set; }
    public int IntervalCount { get; set; }
    /// <summary>含當日的截止日。</summary>
    public DateOnly? EndDate { get; set; }
    /// <summary>終止當日仍到期，之後不再產生；終止不可恢復。</summary>
    public DateOnly? TerminatedOn { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public List<RecurringRuleVersion> Versions { get; set; } = [];
    public List<RecurringRulePause> Pauses { get; set; } = [];
}

/// <summary>規則某日起生效的金額與描述；到期日套用生效日不晚於該日的最新版本。</summary>
public class RecurringRuleVersion
{
    public int Id { get; set; }
    public int RuleId { get; set; }
    public DateOnly EffectiveFrom { get; set; }
    public decimal Amount { get; set; }
    public string Description { get; set; } = string.Empty;
}

/// <summary>暫停區間；暫停當日仍到期，恢復日（含）之前不列。</summary>
public class RecurringRulePause
{
    public int Id { get; set; }
    public int RuleId { get; set; }
    public DateOnly PausedOn { get; set; }
    public DateOnly? ResumedOn { get; set; }
}

/// <summary>
/// 已處理的期別。規則 ID 加原到期日唯一，確保每期只有一個終態；調整入帳日期不改期別。
/// 來源交易或刷卡刪除後紀錄仍保留，該期不會重新出現在待辦。
/// </summary>
public class RecurringOccurrence
{
    public int Id { get; set; }
    public int RuleId { get; set; }
    public DateOnly DueDate { get; set; }
    public RecurringOccurrenceStatus Status { get; set; }
    public DateTime ProcessedAtUtc { get; set; }
    /// <summary>確認命令的冪等鍵；略過沒有財務命令，因此為 null。</summary>
    public string? IdempotencyKey { get; set; }
    public int? TransactionId { get; set; }
    public int? InstallmentId { get; set; }
}
