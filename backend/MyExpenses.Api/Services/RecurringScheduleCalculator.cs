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
    /// <summary>列出 [from, to] 內的有效到期日，已排除截止日之後、終止日之後與暫停區間。</summary>
    public static IEnumerable<DateOnly> DueDates(
        RecurringCadence cadence,
        IReadOnlyList<RecurringPause> pauses,
        DateOnly? terminatedOn,
        DateOnly from,
        DateOnly to)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(cadence.Every, 1);
        var last = Min(to, Min(cadence.EndDate, terminatedOn));
        for (var index = 0; ; index++)
        {
            var date = NthDate(cadence, index);
            if (date > last) yield break;
            if (date >= from && !pauses.Any(pause => date > pause.PausedOn && (pause.ResumedOn is null || date <= pause.ResumedOn)))
                yield return date;
        }
    }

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
