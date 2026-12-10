using System.Text.Json;
using System.Text.Json.Serialization;
using MyExpenses.Api.Services;

namespace MyExpenses.Api.Models;

/// <summary>淨值端點或差額無法取值的原因。</summary>
public enum PeriodSummaryUnavailableReason
{
    MissingStartSnapshot,
    MissingEndSnapshot,
    IncompatibleNetWorthBasis,
}

/// <summary>
/// 版本化的報告 JSON 文件，金額皆為 TWD。月報與年報共用區塊；
/// 取不到的值以 null 表示，不以 0 代替。
/// </summary>
public sealed record PeriodSummaryContent
{
    public const int CurrentSchemaVersion = 1;

    /// <summary>寫入與讀取 <c>ContentJson</c> 必須共用的序列化設定，enum 以名稱保存以免重排後誤讀。</summary>
    public static JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
    public required PeriodSummaryIncomeExpense IncomeExpense { get; init; }

    /// <summary>本期減上月；年報不比較，為 null。</summary>
    public PeriodSummaryIncomeExpense? DifferenceFromPreviousMonth { get; init; }
    public required IReadOnlyList<PeriodSummaryCategory> TopCategories { get; init; }
    public required PeriodSummaryCreditCard CreditCard { get; init; }
    public required PeriodSummaryInstallments Installments { get; init; }
    public required PeriodSummaryNetWorth NetWorth { get; init; }
    public required PeriodSummaryInvestment Investment { get; init; }

    /// <summary>僅年報有值。</summary>
    public PeriodSummaryAnnual? Annual { get; init; }
}

/// <summary>收入、支出與結餘；也用於表示兩期之間的差額。</summary>
public sealed record PeriodSummaryIncomeExpense(decimal Income, decimal Expense, decimal Balance);

/// <summary>支出前幾名分類；年報沒有上月比較，<c>PreviousMonthAmount</c> 為 null。</summary>
public sealed record PeriodSummaryCategory(
    int CategoryId,
    string Name,
    decimal Amount,
    decimal Percentage,
    decimal? PreviousMonthAmount);

/// <summary>依購買日認列的刷卡總額與各卡金額。</summary>
public sealed record PeriodSummaryCreditCard(
    decimal Total,
    IReadOnlyList<PeriodSummaryCardAmount> Cards);

/// <summary>單卡刷卡金額；卡片已刪除的消費沒有識別資訊。</summary>
public sealed record PeriodSummaryCardAmount(
    int? CardId,
    string? BankName,
    string? LastFourDigits,
    decimal Amount);

/// <summary>期間分期應繳狀況與產生當下的下月預計應繳。</summary>
public sealed record PeriodSummaryInstallments(
    decimal Due,
    decimal Paid,
    decimal Unpaid,
    decimal? NextMonthDue);

/// <summary>
/// 引用快照當時保存的數值，之後快照被刪除仍可呈現。<c>NetWorthBasis</c> 決定
/// <c>NetWorth</c> 是淨資產或僅資產總額，快照刪除後無法回推，必須一併保存。
/// </summary>
public sealed record PeriodSummarySnapshotValue(
    int SnapshotId,
    DateOnly SnapshotDate,
    decimal NetWorth,
    NetWorthBasis NetWorthBasis,
    decimal BankBalance,
    decimal StockValue);

/// <summary>期初或期末淨值；沒有可用快照時 <c>Snapshot</c> 為 null 並附原因。</summary>
public sealed record PeriodSummaryNetWorthPoint(
    PeriodSummarySnapshotValue? Snapshot,
    PeriodSummaryUnavailableReason? UnavailableReason = null);

/// <summary>期末減期初的淨值與拆解差額。</summary>
public sealed record PeriodSummaryNetWorthAmounts(
    decimal NetWorth,
    decimal BankBalance,
    decimal StockValue);

/// <summary>
/// 淨值變化；任一端點不可用或兩端基準不同時差額為 null。端點缺快照的原因記在端點上，
/// <c>DifferenceUnavailableReason</c> 用於兩端都有值卻不可比較的情況。
/// </summary>
public sealed record PeriodSummaryNetWorth(
    PeriodSummaryNetWorthPoint Start,
    PeriodSummaryNetWorthPoint End,
    PeriodSummaryNetWorthAmounts? Difference,
    PeriodSummaryUnavailableReason? DifferenceUnavailableReason = null);

/// <summary>期間內依股票台帳計算的已實現損益與股息。</summary>
public sealed record PeriodSummaryInvestment(decimal RealizedGainLoss, decimal DividendIncome);

/// <summary>年報中單一月份的收支。</summary>
public sealed record PeriodSummaryMonthTotals(int Month, decimal Income, decimal Expense);

/// <summary>年度總額減月報加總。</summary>
public sealed record PeriodSummaryMonthlyReportDifference(decimal Income, decimal Expense);

/// <summary>年報專屬內容。</summary>
public sealed record PeriodSummaryAnnual(
    IReadOnlyList<PeriodSummaryMonthTotals> Months,
    StockPerformanceMetric Twr,
    StockPerformanceMetric Xirr,
    PeriodSummaryMonthlyReportDifference? MonthlyReportDifference);
