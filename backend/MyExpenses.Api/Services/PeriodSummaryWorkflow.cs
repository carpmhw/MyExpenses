using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MyExpenses.Api.Data;
using MyExpenses.Api.Models;

namespace MyExpenses.Api.Services;

/// <summary>
/// 產生並保存月報與年報。月結快照（若新建）與報告在同一交易內保存，
/// 因此中斷或失敗不會留下沒有報告引用的半套結果。
/// </summary>
public sealed class PeriodSummaryWorkflow
{
    private readonly AppDbContext _db;
    private readonly PeriodSummaryContentBuilder _contentBuilder;
    private readonly TimeZoneService _timeZoneService;
    private readonly TimeProvider _timeProvider;
    private readonly IExchangeRateService? _exchangeRateService;

    /// <summary>月底判斷使用 <see cref="TimeZoneService"/> 的系統時區，保存的時間點取自 <see cref="TimeProvider"/>。</summary>
    public PeriodSummaryWorkflow(
        AppDbContext db,
        PeriodSummaryContentBuilder contentBuilder,
        TimeZoneService timeZoneService,
        TimeProvider? timeProvider = null,
        IExchangeRateService? exchangeRateService = null)
    {
        _db = db;
        _contentBuilder = contentBuilder;
        _timeZoneService = timeZoneService;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _exchangeRateService = exchangeRateService;
    }

    /// <summary>
    /// 產生單一月份月報；期間尚未到最後一天時拋出 <see cref="InvalidOperationException"/>，
    /// 其他失敗亦直接拋出由呼叫端分類。已有報告時不重複產生並回傳 null。
    /// </summary>
    public Task<PeriodSummaryReport?> GenerateMonthAsync(
        int year,
        int month,
        CancellationToken cancellationToken = default)
        => GenerateAsync(year, month, cancellationToken);

    /// <summary>
    /// 產生單一年度年報，契約同 <see cref="GenerateMonthAsync"/>。
    /// 同次要產生 12 月月報時須先完成月報，年報才能與 12 個月的月報加總比對。
    /// </summary>
    public Task<PeriodSummaryReport?> GenerateYearAsync(int year, CancellationToken cancellationToken = default)
        => GenerateAsync(year, null, cancellationToken);

    /// <summary>
    /// 月底時槽的 workflow：先月報，12 月再年報。兩者各自成敗，月報失敗不阻擋年報；
    /// 以時槽的本地日期決定期間，使跨過午夜的重試仍產生原本的月份。
    /// </summary>
    public async Task<ScheduledJobWorkflowResult> RunMonthEndAsync(
        DateOnly scheduledLocalDate,
        CancellationToken cancellationToken = default)
    {
        var year = scheduledLocalDate.Year;
        var month = scheduledLocalDate.Month;
        var periods = new List<(string Key, int? Month)> { ($"month-{year:D4}-{month:D2}", month) };
        if (month == 12)
            periods.Add(($"year-{year:D4}", null));

        var succeeded = new List<string>();
        var failed = new Dictionary<string, string>(StringComparer.Ordinal);
        var affected = new List<string>();
        var retryable = false;
        foreach (var period in periods)
        {
            try
            {
                var report = await GenerateAsync(year, period.Month, cancellationToken);
                succeeded.Add(period.Key);
                if (report is not null)
                    affected.Add($"period-summary-{report.Id}");
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                // 清掉回滾後仍被追蹤的實體，避免下一個期間把它們一併寫入。
                _db.ChangeTracker.Clear();
                if (exception is ExchangeRateUnavailableException unavailable)
                {
                    failed[period.Key] = "ExchangeRateUnavailable";
                    retryable |= unavailable.IsRetryable;
                }
                else if (RetryClassification.IsRetryable(exception))
                {
                    failed[period.Key] = "DatabaseBusy";
                    retryable = true;
                }
                else
                {
                    failed[period.Key] = "PeriodSummaryFailure";
                }
            }
        }

        return new ScheduledJobWorkflowResult
        {
            Outcome = failed.Count == 0
                ? ScheduledJobWorkflowOutcome.Succeeded
                : succeeded.Count > 0
                    ? ScheduledJobWorkflowOutcome.PartiallySucceeded
                    : ScheduledJobWorkflowOutcome.Failed,
            Retryability = failed.Count == 0
                ? ScheduledJobRetryClassification.None
                : retryable
                    ? ScheduledJobRetryClassification.Retryable
                    : ScheduledJobRetryClassification.Permanent,
            TargetsEnumerated = true,
            TargetCount = periods.Count,
            SucceededCount = succeeded.Count,
            FailedCount = failed.Count,
            TargetKeys = periods.Select(period => period.Key).ToList(),
            SucceededTargetKeys = succeeded,
            FailedTargetCodes = failed,
            AffectedRowKeys = affected,
            ResultCode = failed.Count == 0 ? "Completed" : failed.Values.First(),
        };
    }

    /// <summary>在單一交易內檢查重複、決定期末快照、計算內容並保存；<paramref name="month"/> 為 null 代表年報。</summary>
    private async Task<PeriodSummaryReport?> GenerateAsync(
        int year,
        int? month,
        CancellationToken cancellationToken)
    {
        var periodType = month is null ? PeriodSummaryPeriodType.Year : PeriodSummaryPeriodType.Month;
        var closingMonth = month ?? 12;
        var closingStart = new DateOnly(year, closingMonth, 1);
        var periodEnd = closingStart.AddMonths(1).AddDays(-1);
        var today = _timeZoneService.GetLocalDate();
        if (today < periodEnd)
            throw new InvalidOperationException("期間尚未到最後一天，不可產生總結報告。");

        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);
        if (await _db.PeriodSummaryReports.AnyAsync(
                report => report.PeriodType == periodType && report.Year == year && report.Month == month,
                cancellationToken))
            return null;

        SnapshotBatch? monthEndSnapshot = null;
        if (closingMonth == 12)
        {
            // 12 月月報與年報的期末相同，沿用先完成那份引用的月結快照，避免建立第二張。
            var siblingSnapshotId = await _db.PeriodSummaryReports
                .Where(report => report.Year == year
                    && (report.Month == 12 || report.Month == null)
                    && report.MonthEndSnapshotId != null)
                .OrderBy(report => report.Id)
                .Select(report => report.MonthEndSnapshotId)
                .FirstOrDefaultAsync(cancellationToken);
            if (siblingSnapshotId is not null)
            {
                monthEndSnapshot = await _db.SnapshotBatches
                    .AsNoTracking()
                    .SingleAsync(snapshot => snapshot.Id == siblingSnapshotId, cancellationToken);
            }
        }

        // 只有仍在月底當天才可引用或建立月結快照，避免用次月的行情充當月底淨值。
        if (monthEndSnapshot is null && today == periodEnd)
            monthEndSnapshot = await GetOrCreateMonthEndSnapshotAsync(periodEnd, cancellationToken);

        var endSnapshot = monthEndSnapshot
            ?? await _contentBuilder.FindClosingSnapshotAsync(closingStart, periodEnd, cancellationToken);
        var startSnapshot = await _contentBuilder.FindOpeningSnapshotAsync(
            month is null ? new DateOnly(year, 1, 1) : closingStart,
            cancellationToken);
        var content = month is null
            ? await _contentBuilder.BuildYearAsync(year, startSnapshot, endSnapshot, cancellationToken)
            : await _contentBuilder.BuildMonthAsync(year, month.Value, startSnapshot, endSnapshot, cancellationToken);

        var report = new PeriodSummaryReport
        {
            PeriodType = periodType,
            Year = year,
            Month = month,
            GeneratedAtUtc = DateTime.SpecifyKind(_timeProvider.GetUtcNow().UtcDateTime, DateTimeKind.Utc),
            IsBackfilled = _timeZoneService.GetLocalDate() > periodEnd,
            MonthEndSnapshotId = monthEndSnapshot?.Id,
            SchemaVersion = content.SchemaVersion,
            ContentJson = JsonSerializer.Serialize(content, PeriodSummaryContent.JsonOptions),
        };
        _db.PeriodSummaryReports.Add(report);
        await _db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return report;
    }

    /// <summary>
    /// 在呼叫端的交易內取得月結快照：股價更新完成後（週末不設門檻）當天已有快照則引用最晚者，
    /// 否則建立並先保存以取得 ID。平日股價更新失敗或尚未執行時一律建立新快照。
    /// </summary>
    private async Task<SnapshotBatch> GetOrCreateMonthEndSnapshotAsync(
        DateOnly periodEnd,
        CancellationToken cancellationToken)
    {
        var isWeekend = periodEnd.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
        var stockUpdatedAtUtc = isWeekend
            ? null
            : await _db.ScheduledJobExecutions
                .Where(execution => execution.JobKey == ScheduledJobKey.StockPriceUpdate
                    && execution.ScheduledLocalDate == periodEnd
                    && (execution.Status == ScheduledJobExecutionStatus.Succeeded
                        || execution.Status == ScheduledJobExecutionStatus.PartiallySucceeded))
                .OrderByDescending(execution => execution.CompletedAtUtc)
                .Select(execution => execution.CompletedAtUtc)
                .FirstOrDefaultAsync(cancellationToken);
        if (isWeekend || stockUpdatedAtUtc is not null)
        {
            var latest = await _contentBuilder.FindClosingSnapshotAsync(periodEnd, periodEnd, cancellationToken);
            if (latest is not null && (stockUpdatedAtUtc is null || latest.SnapshotDate > stockUpdatedAtUtc))
                return latest;
        }

        var bankAccounts = await _db.BankAccounts.ToListAsync(cancellationToken);
        var stocks = await _db.Stocks.ToListAsync(cancellationToken);
        var totalLiabilities = await _db.InstallmentPayments
            .Where(payment => !payment.IsPaid)
            .SumAsync(payment => (decimal?)payment.Amount, cancellationToken) ?? 0m;
        var exchangeRateSnapshot = await ExchangeRateSnapshotResolver.ResolveForAccountsAsync(
            bankAccounts,
            _exchangeRateService,
            cancellationToken);
        var nowUtc = DateTime.SpecifyKind(_timeProvider.GetUtcNow().UtcDateTime, DateTimeKind.Utc);
        var snapshot = FinancialSnapshotBuilder.Build(
            $"月結快照 {_timeZoneService.ConvertUtcToLocal(nowUtc):yyyy-MM-dd HH:mm}",
            "系統自動建立",
            nowUtc,
            bankAccounts,
            stocks,
            exchangeRateSnapshot,
            totalLiabilities);
        _db.SnapshotBatches.Add(snapshot);
        await _db.SaveChangesAsync(cancellationToken);
        return snapshot;
    }
}
