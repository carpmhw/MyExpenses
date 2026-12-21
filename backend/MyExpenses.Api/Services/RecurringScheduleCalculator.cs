using MyExpenses.Api.Models;

namespace MyExpenses.Api.Services;

/// <summary>規則的節奏：原始錨點、間隔單位與倍數，以及含當日的選填截止日。</summary>
public sealed record RecurringCadence(DateOnly StartDate, RecurringIntervalUnit Unit, int Every, DateOnly? EndDate);

/// <summary>一段暫停：暫停當日仍到期；恢復日（含）之前的項目不列，ResumedOn 為 null 代表仍暫停中。</summary>
public sealed record RecurringPause(DateOnly PausedOn, DateOnly? ResumedOn);

/// <summary>
/// 純日期計算，不讀時鐘也不碰資料庫：依原始錨點推導每一期，每期由起日加 k×N 個月（或 7×N×k 天）
/// 獨立計算，短月截到月底後下一期仍回到原日。季、半年、年即 3、6、12 個月。
/// </summary>
public static class RecurringScheduleCalculator
{
    internal const int MaxIntervalCount = 120;

    /// <summary>先以區間兩端定位候選期，再比對實際到期日，避免從起日逐期掃描或加到日期上界之外。</summary>
    public static IEnumerable<DateOnly> DueDates(
        RecurringCadence cadence,
        IReadOnlyList<RecurringPause> pauses,
        DateOnly? terminatedOn,
        DateOnly from,
        DateOnly to)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(cadence.Every, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(cadence.Every, MaxIntervalCount);
        var last = Min(to, Min(cadence.EndDate, terminatedOn));
        if (last < cadence.StartDate || last < from) yield break;

        var lastIndex = PeriodIndex(cadence, last);
        for (var index = Math.Max(0, PeriodIndex(cadence, from)); index <= lastIndex; index++)
        {
            var date = NthDate(cadence, index);
            if (date > last) yield break;
            if (date >= from && !pauses.Any(pause => date > pause.PausedOn && (pause.ResumedOn is null || date <= pause.ResumedOn)))
                yield return date;
        }
    }

    /// <summary>以原錨點所在週期為零；月差僅定位月份，當月是否已到期仍由錨點日決定。</summary>
    private static int PeriodIndex(RecurringCadence cadence, DateOnly date)
        => cadence.Unit == RecurringIntervalUnit.Week
            ? (date.DayNumber - cadence.StartDate.DayNumber) / (7 * cadence.Every)
            : ((date.Year - cadence.StartDate.Year) * 12 + date.Month - cadence.StartDate.Month) / cadence.Every;

    /// <summary>第 index 期（從 0 起算）的原始到期日，未套用截止、暫停或終止。</summary>
    public static DateOnly NthDate(RecurringCadence cadence, int index)
        => cadence.Unit == RecurringIntervalUnit.Week
            ? cadence.StartDate.AddDays(7 * cadence.Every * index)
            : cadence.StartDate.AddMonths(cadence.Every * index);

    /// <summary>取兩個選填日期中較早者；皆為 null 時回傳 null。</summary>
    private static DateOnly? Min(DateOnly? left, DateOnly? right)
        => left is null ? right : right is null ? left : left < right ? left : right;

    /// <summary>以較早的選填上限截斷查詢終點。</summary>
    private static DateOnly Min(DateOnly to, DateOnly? limit)
        => limit is { } value && value < to ? value : to;
}
