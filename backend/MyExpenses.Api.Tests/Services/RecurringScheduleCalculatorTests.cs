using MyExpenses.Api.Models;
using MyExpenses.Api.Options;
using MyExpenses.Api.Services;
using Xunit;

namespace MyExpenses.Api.Tests.Services;

public sealed class RecurringScheduleCalculatorTests
{
    private static DateOnly D(string value) => DateOnly.Parse(value);

    private static List<DateOnly> Due(RecurringCadence cadence, string from, string to, IReadOnlyList<RecurringPause>? pauses = null, string? terminatedOn = null)
        => RecurringScheduleCalculator.DueDates(cadence, pauses ?? [], terminatedOn is null ? null : D(terminatedOn), D(from), D(to)).ToList();

    /// <summary>每 N 週以起日加 7×N×k 天推導，不受中間查詢區間影響。</summary>
    [Fact]
    public void Weekly_UsesMultiplesOfIntervalFromAnchor()
    {
        var cadence = new RecurringCadence(D("2026-01-05"), RecurringIntervalUnit.Week, 2, null);

        Assert.Equal([D("2026-01-19"), D("2026-02-02"), D("2026-02-16")], Due(cadence, "2026-01-10", "2026-02-16"));
    }

    /// <summary>31 日起算的每月規則在短月採月底，之後恢復 31 日，而非沿用前一期的月底。</summary>
    [Fact]
    public void Monthly_ClampsShortMonthsAndRecoversAnchor()
    {
        var cadence = new RecurringCadence(D("2026-01-31"), RecurringIntervalUnit.Month, 1, null);

        Assert.Equal(
            [D("2026-01-31"), D("2026-02-28"), D("2026-03-31"), D("2026-04-30"), D("2026-05-31")],
            Due(cadence, "2026-01-01", "2026-05-31"));
    }

    /// <summary>季、半年以 3、6 個月倍數從原錨點推導，每次獨立截到月底。</summary>
    [Theory]
    [InlineData(3, new[] { "2025-11-30", "2026-02-28", "2026-05-30", "2026-08-30", "2026-11-30" })]
    [InlineData(6, new[] { "2025-11-30", "2026-05-30", "2026-11-30" })]
    public void QuarterAndHalfYear_AreMonthMultiples(int months, string[] expected)
    {
        var cadence = new RecurringCadence(D("2025-11-30"), RecurringIntervalUnit.Month, months, null);

        Assert.Equal(expected.Select(D), Due(cadence, "2025-11-01", "2026-11-30"));
    }

    /// <summary>2 月 29 日的年度規則在平年採 2 月 28 日，閏年恢復 2 月 29 日。</summary>
    [Fact]
    public void Yearly_FromLeapDayUsesFebruaryEndAndRecovers()
    {
        var cadence = new RecurringCadence(D("2024-02-29"), RecurringIntervalUnit.Month, 12, null);

        Assert.Equal(
            [D("2024-02-29"), D("2025-02-28"), D("2026-02-28"), D("2027-02-28"), D("2028-02-29")],
            Due(cadence, "2024-01-01", "2028-12-31"));
    }

    /// <summary>截止日含當日；截止日之後與起日之前都不產生項目。</summary>
    [Fact]
    public void EndDate_IsInclusive()
    {
        var cadence = new RecurringCadence(D("2026-03-10"), RecurringIntervalUnit.Month, 1, D("2026-05-10"));

        Assert.Equal([D("2026-03-10"), D("2026-04-10"), D("2026-05-10")], Due(cadence, "2025-01-01", "2026-12-31"));
        Assert.Empty(Due(cadence with { EndDate = D("2026-05-09") }, "2026-05-10", "2026-12-31"));
    }

    /// <summary>暫停當日到期保留，暫停期間不補列，恢復當日不列、從隔天起依原錨點繼續；終止當日保留。</summary>
    [Fact]
    public void PauseAndTermination_KeepTheirOwnDayAndSkipTheGap()
    {
        var cadence = new RecurringCadence(D("2026-01-01"), RecurringIntervalUnit.Week, 1, null);
        RecurringPause[] pauses = [new(D("2026-01-08"), D("2026-01-22")), new(D("2026-02-05"), null)];

        Assert.Equal(
            [D("2026-01-01"), D("2026-01-08"), D("2026-01-29"), D("2026-02-05")],
            Due(cadence, "2026-01-01", "2026-03-31", pauses));
        Assert.Equal([D("2026-01-01"), D("2026-01-08")], Due(cadence, "2026-01-01", "2026-03-31", terminatedOn: "2026-01-08"));
    }

    [Theory]
    [InlineData(RecurringIntervalUnit.Week, 1, "2026-03-17")]
    [InlineData(RecurringIntervalUnit.Week, 120, "2028-06-27")]
    [InlineData(RecurringIntervalUnit.Month, 1, "2026-04-10")]
    [InlineData(RecurringIntervalUnit.Month, 120, "2036-03-10")]
    public void IntervalBounds_IncludeNextDateAtCutoff(RecurringIntervalUnit unit, int every, string next)
    {
        var cadence = new RecurringCadence(D("2026-03-10"), unit, every, D(next));
        Assert.Equal([D(next)], Due(cadence, "2026-03-11", "2040-01-01"));
    }

    [Theory]
    [InlineData(RecurringIntervalUnit.Week, "9999-12-24")]
    [InlineData(RecurringIntervalUnit.Month, "9999-10-31")]
    public void LastRepresentableDate_IsIncludedWithoutOverflow(RecurringIntervalUnit unit, string start)
    {
        var cadence = new RecurringCadence(D(start), unit, 1, null);
        Assert.Equal([DateOnly.MaxValue], Due(cadence, "9999-12-25", "9999-12-31"));
        Assert.Empty(Due(cadence with { Every = 120 }, "9999-12-25", "9999-12-31"));
    }

    /// <summary>不合法的節奏在計算端即拒絕，避免無限列舉。</summary>
    [Theory]
    [InlineData(RecurringIntervalUnit.Month, 0)]
    [InlineData(RecurringIntervalUnit.Month, -1)]
    [InlineData(RecurringIntervalUnit.Month, 121)]
    [InlineData(RecurringIntervalUnit.Week, 0)]
    [InlineData(RecurringIntervalUnit.Week, 121)]
    public void InvalidInterval_Throws(RecurringIntervalUnit unit, int every)
    {
        var cadence = new RecurringCadence(D("2026-01-01"), unit, every, null);

        Assert.Throws<ArgumentOutOfRangeException>(() => Due(cadence, "2026-01-01", "2026-12-31"));
    }

    /// <summary>業務今日依系統時區判定：台北午夜前一分鐘尚未到期，午夜即列入。</summary>
    [Theory]
    [InlineData("2026-01-30T15:59:59Z", 0)]
    [InlineData("2026-01-30T16:00:00Z", 1)]
    public void BusinessToday_FollowsSystemTimeZoneMidnight(string utcNow, int expected)
    {
        var timeZone = new TimeZoneService(Microsoft.Extensions.Options.Options.Create(new TimeZoneOptions { Default = "Asia/Taipei" }), new FixedTimeProvider(DateTimeOffset.Parse(utcNow)));
        var cadence = new RecurringCadence(D("2026-01-31"), RecurringIntervalUnit.Month, 1, null);

        var today = timeZone.GetLocalDate();

        Assert.Equal(expected, Due(cadence, "2026-01-01", today.ToString("yyyy-MM-dd")).Count);
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        /// <summary>回傳固定時間，讓時區午夜判定可重現。</summary>
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
