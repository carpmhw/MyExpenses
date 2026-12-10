namespace MyExpenses.Api.Models;

/// <summary>區分月報與年報。</summary>
public enum PeriodSummaryPeriodType
{
    Month,
    Year,
}

/// <summary>保存單一期間定格後的總結報告。</summary>
public sealed class PeriodSummaryReport
{
    public int Id { get; set; }
    public PeriodSummaryPeriodType PeriodType { get; set; }
    public int Year { get; set; }

    /// <summary>月報為 1–12；年報為 null。</summary>
    public int? Month { get; set; }
    public DateTime GeneratedAtUtc { get; set; }
    public bool IsBackfilled { get; set; }
    public DateTime? ReadAtUtc { get; set; }

    /// <summary>月結快照引用；快照刪除後為 null，報告內容仍保有當時數值。</summary>
    public int? MonthEndSnapshotId { get; set; }
    public int SchemaVersion { get; set; } = PeriodSummaryContent.CurrentSchemaVersion;
    public string ContentJson { get; set; } = string.Empty;
}

/// <summary>保存自動產生與補產生的起點年月。</summary>
public sealed class PeriodSummarySettings
{
    /// <summary>單列設定固定使用的主鍵。</summary>
    public const int SingletonId = 1;

    public int Id { get; set; } = SingletonId;
    public int StartYear { get; set; }
    public int StartMonth { get; set; }
}

/// <summary>保存單一期間的一次產生嘗試，供重試間隔判斷與保留期限清理。</summary>
public sealed class PeriodSummaryGenerationAttempt
{
    /// <summary>成功嘗試的結果代碼；連續失敗次數由最近一次成功之後起算。</summary>
    public const string CompletedResultCode = "Completed";

    public long Id { get; set; }
    public PeriodSummaryPeriodType PeriodType { get; set; }
    public int Year { get; set; }

    /// <summary>月報為 1–12；年報為 null。</summary>
    public int? Month { get; set; }
    public DateTime AttemptedAtUtc { get; set; }
    public string ResultCode { get; set; } = string.Empty;
}
