using Microsoft.EntityFrameworkCore;
using MyExpenses.Api.Data;
using MyExpenses.Api.Models;

namespace MyExpenses.Api.Services;

/// <summary>
/// 每分鐘以「缺少的報告」驅動月結報告：正常月結、中斷重跑與停機補產生走同一條路徑，
/// 報告是否存在是期間完成與否的唯一依據。
/// </summary>
public sealed class PeriodSummaryBackgroundService : BackgroundService
{
    private const int AttemptRetentionDays = 90;
    private const int CleanupBatchSize = 200;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<PeriodSummaryBackgroundService> _logger;
    private readonly TimeZoneService _timeZoneService;
    private readonly TimeProvider _timeProvider;
    private bool _startupCheckPending = true;

    /// <summary>月底與起點判斷使用系統時區，目前時間取自可注入的 <see cref="TimeProvider"/>。</summary>
    public PeriodSummaryBackgroundService(
        IServiceScopeFactory scopeFactory,
        ILogger<PeriodSummaryBackgroundService> logger,
        TimeZoneService timeZoneService,
        TimeProvider? timeProvider = null)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _timeZoneService = timeZoneService;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>啟動後立即檢查一次，之後每分鐘輪詢直到 host 停止；單次檢查失敗不終止服務。</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Period summary background service started");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Error checking period summary schedule");
            }

            await Task.Delay(TimeSpan.FromMinutes(1), _timeProvider, stoppingToken);
        }
    }

    /// <summary>
    /// 執行一次檢查：必要時寫入起點，找出已到期、沒有報告且不在失敗等待中的期間，
    /// 以單一 execution 依期間順序產生。啟動後第一次檢查不套用等待間隔。
    /// </summary>
    public async Task RunOnceAsync(CancellationToken cancellationToken = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var nowUtc = DateTime.SpecifyKind(_timeProvider.GetUtcNow().UtcDateTime, DateTimeKind.Utc);
        var timeZone = _timeZoneService.GetTimeZoneInfo();
        var localNow = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, timeZone);

        var settings = await db.PeriodSummarySettings
            .SingleOrDefaultAsync(item => item.Id == PeriodSummarySettings.SingletonId, cancellationToken);
        if (settings is null)
        {
            settings = new PeriodSummarySettings { StartYear = localNow.Year, StartMonth = localNow.Month };
            db.PeriodSummarySettings.Add(settings);
            await db.SaveChangesAsync(cancellationToken);
        }

        try
        {
            var cutoffUtc = nowUtc.AddDays(-AttemptRetentionDays);
            await db.PeriodSummaryGenerationAttempts
                .Where(attempt => attempt.AttemptedAtUtc < cutoffUtc)
                .OrderBy(attempt => attempt.AttemptedAtUtc)
                .ThenBy(attempt => attempt.Id)
                .Take(CleanupBatchSize)
                .ExecuteDeleteAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 清理僅為保留期限維護，失敗不得擋住報告產生。
            _logger.LogWarning(ex, "Period summary attempt retention cleanup failed");
        }

        var startYear = settings.StartYear;
        var existing = (await db.PeriodSummaryReports
                .Where(report => report.Year >= startYear)
                .Select(report => new { report.Year, report.Month })
                .ToListAsync(cancellationToken))
            .Select(report => new PeriodSummaryPeriod(report.Year, report.Month))
            .ToHashSet();
        var attempts = (await db.PeriodSummaryGenerationAttempts
                .AsNoTracking()
                .Where(attempt => attempt.Year >= startYear)
                .OrderBy(attempt => attempt.AttemptedAtUtc)
                .ThenBy(attempt => attempt.Id)
                .ToListAsync(cancellationToken))
            .ToLookup(attempt => new PeriodSummaryPeriod(attempt.Year, attempt.Month));

        // 依年、月排列，年報緊接在同年 12 月月報之後。
        var pending = new List<PeriodSummaryPeriod>();
        for (var monthStart = new DateOnly(startYear, settings.StartMonth, 1);
             BusinessScheduleCalculator.CalculatePeriodSummarySlotUtc(monthStart.Year, monthStart.Month, timeZone) <= nowUtc;
             monthStart = monthStart.AddMonths(1))
        {
            List<PeriodSummaryPeriod> due = [new(monthStart.Year, monthStart.Month)];
            if (monthStart.Month == 12)
                due.Add(new(monthStart.Year, null));

            foreach (var period in due.Where(period => !existing.Contains(period)))
            {
                var failures = attempts[period]
                    .Reverse()
                    .TakeWhile(attempt => attempt.ResultCode != PeriodSummaryGenerationAttempt.CompletedResultCode)
                    .ToList();
                // 連續失敗 1–5 次依序等 1、2、4、8、16 小時，之後固定 24 小時且不設總次數上限。
                if (_startupCheckPending
                    || failures.Count == 0
                    || nowUtc >= failures[0].AttemptedAtUtc.AddHours(failures.Count <= 5 ? 1 << (failures.Count - 1) : 24))
                    pending.Add(period);
            }
        }

        if (pending.Count == 0)
        {
            _startupCheckPending = false;
            return;
        }

        // 最晚到期月份的月底時槽尚未用過代表正常執行；否則以偵測時間建立新時槽，
        // 因為終態的原時槽受唯一索引限制無法重跑。
        var scheduledForUtc = BusinessScheduleCalculator.CalculatePeriodSummarySlotUtc(
            pending[^1].Year, pending[^1].ClosingMonth, timeZone);
        if (await IsSlotUsedAsync(scheduledForUtc))
        {
            scheduledForUtc = nowUtc.AddTicks(-(nowUtc.Ticks % TimeSpan.TicksPerMinute));
            // 同一分鐘已有 execution 時留待下次檢查，保留啟動後的立即重試。
            if (await IsSlotUsedAsync(scheduledForUtc))
                return;
        }

        var runner = scope.ServiceProvider.GetRequiredService<ScheduledJobRunner>();
        var workflow = scope.ServiceProvider.GetRequiredService<PeriodSummaryWorkflow>();
        var periodAttempts = new Dictionary<PeriodSummaryPeriod, PeriodSummaryGenerationAttempt>();
        await runner.RunAsync(
            ScheduledJobKey.PeriodSummary,
            scheduledForUtc,
            _timeZoneService.TimeZoneId,
            DateOnly.FromDateTime(_timeZoneService.ConvertUtcToLocal(scheduledForUtc)),
            (_, token) => workflow.RunPeriodsAsync(pending, periodAttempts, token),
            cancellationToken);
        _startupCheckPending = false;

        // 查詢該時槽是否已有月結報告 execution。
        Task<bool> IsSlotUsedAsync(DateTime slotUtc)
            => db.ScheduledJobExecutions.AnyAsync(
                execution => execution.JobKey == ScheduledJobKey.PeriodSummary
                    && execution.ScheduledForUtc == slotUtc,
                cancellationToken);
    }
}
