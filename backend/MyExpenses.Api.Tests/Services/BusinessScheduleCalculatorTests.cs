using MyExpenses.Api.Models;
using MyExpenses.Api.Services;
using Xunit;

namespace MyExpenses.Api.Tests.Services;

public sealed class BusinessScheduleCalculatorTests
{
    /// <summary>驗證月結 slot 取系統時區該月最後一天 23:50，含閏年二月與大小月。</summary>
    [Theory]
    [InlineData(2026, 2, 28)]
    [InlineData(2028, 2, 29)]
    [InlineData(2026, 4, 30)]
    [InlineData(2026, 12, 31)]
    public void PeriodSummarySlot_IsLastDayAt2350InSystemTimeZone(int year, int month, int day)
    {
        var slot = BusinessScheduleCalculator.CalculatePeriodSummarySlotUtc(
            year, month, TimeZoneInfo.FindSystemTimeZoneById("Asia/Taipei"));

        Assert.Equal(new DateTime(year, month, day, 15, 50, 0, DateTimeKind.Utc), slot);
        Assert.Equal(DateTimeKind.Utc, slot.Kind);
    }

    [Theory]
    [InlineData("UTC", "2026-11-30T23:50:00Z")]
    [InlineData("America/New_York", "2026-12-01T04:50:00Z")]
    public void PeriodSummarySlot_FollowsTimeZoneChange(string timeZoneId, string expectedUtc)
    {
        var slot = BusinessScheduleCalculator.CalculatePeriodSummarySlotUtc(
            2026, 11, TimeZoneInfo.FindSystemTimeZoneById(timeZoneId));

        Assert.Equal(DateTimeOffset.Parse(expectedUtc).UtcDateTime, slot);
    }

    [Theory]
    [InlineData("Asia/Taipei", "2026-11-01T00:00:00Z", "2026-11-30T15:50:00Z")]
    [InlineData("Asia/Taipei", "2026-11-30T15:50:00Z", "2026-12-31T15:50:00Z")]
    [InlineData("Asia/Taipei", "2026-12-31T16:00:00Z", "2027-01-31T15:50:00Z")]
    [InlineData("UTC", "2026-11-30T15:50:00Z", "2026-11-30T23:50:00Z")]
    public void PeriodSummaryNextRun_IsNextFutureMonthEnd(string timeZoneId, string nowUtc, string expectedUtc)
    {
        var next = BusinessScheduleCalculator.CalculatePeriodSummaryNextRunUtc(
            DateTimeOffset.Parse(nowUtc).UtcDateTime,
            TimeZoneInfo.FindSystemTimeZoneById(timeZoneId));

        Assert.Equal(DateTimeOffset.Parse(expectedUtc).UtcDateTime, next);
    }

    /// <summary>驗證固定市場排程使用台灣時間並在 23:00 前保留當日 slot。</summary>
    [Fact]
    public void CalculateFixedNextRunUtc_UsesTaiwanCutoff()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Taipei");
        var next = BusinessScheduleCalculator.CalculateFixedNextRunUtc(
            new DateTime(2026, 7, 15, 8, 0, 0, DateTimeKind.Utc),
            new TimeOnly(23, 0),
            zone);

        Assert.Equal(new DateTime(2026, 7, 15, 15, 0, 0, DateTimeKind.Utc), next);
    }

    /// <summary>驗證停用快照沒有 next run 且啟用每月 31 日會 clamp 至月底。</summary>
    [Fact]
    public void CalculateAutomaticNextRunUtc_HandlesDisabledAndShortMonth()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Taipei");
        var disabled = new AutoSnapshotConfig { IsEnabled = false, Frequency = "Daily", TimeOfDay = "08:00" };
        Assert.Null(BusinessScheduleCalculator.CalculateAutomaticNextRunUtc(
            disabled,
            new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc),
            zone));

        var monthly = new AutoSnapshotConfig
        {
            IsEnabled = true,
            Frequency = "Monthly",
            DayOfMonth = 31,
            TimeOfDay = "08:00",
        };
        var next = BusinessScheduleCalculator.CalculateAutomaticNextRunUtc(
            monthly,
            new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc),
            zone);

        Assert.Equal(new DateTime(2026, 2, 28, 0, 0, 0, DateTimeKind.Utc), next);
    }

    /// <summary>驗證 DST 不存在時間順延至同一本地日期第一個有效 instant。</summary>
    [Fact]
    public void ResolveLocalDateTimeUtc_ShiftsDstGapForward()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var utc = BusinessScheduleCalculator.ResolveLocalDateTimeUtc(
            new DateTime(2026, 3, 8, 2, 30, 0, DateTimeKind.Unspecified),
            zone);

        Assert.Equal(new DateTime(2026, 3, 8, 7, 0, 0, DateTimeKind.Utc), utc);
    }

    /// <summary>驗證 DST 重複時間採較早的 UTC instant。</summary>
    [Fact]
    public void ResolveLocalDateTimeUtc_UsesEarlierAmbiguousInstant()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var utc = BusinessScheduleCalculator.ResolveLocalDateTimeUtc(
            new DateTime(2026, 11, 1, 1, 30, 0, DateTimeKind.Unspecified),
            zone);

        Assert.Equal(new DateTime(2026, 11, 1, 5, 30, 0, DateTimeKind.Utc), utc);
    }

    /// <summary>驗證 descriptor 同時描述四個排程並使用後端計算的 next run。</summary>
    [Fact]
    public void CreateDescriptors_ReturnsAllBusinessSchedules()
    {
        var config = new AutoSnapshotConfig { IsEnabled = false, Frequency = "Daily", TimeOfDay = "08:00" };
        var descriptors = BusinessScheduleDescriptorFactory.Create(
            config,
            new DateTime(2026, 7, 15, 8, 0, 0, DateTimeKind.Utc),
            TimeZoneInfo.FindSystemTimeZoneById("Asia/Taipei"));

        Assert.Equal(4, descriptors.Count);
        Assert.Contains(descriptors, descriptor => descriptor.JobKey == ScheduledJobKey.PeriodSummary
            && descriptor.DisplayName == "月結報告"
            && descriptor.ConfigurationSource == "固定排程"
            && descriptor.IsEnabled
            && descriptor.FrequencyDescription == "每月最後一天 23:50"
            && descriptor.ScheduleTimeZoneId == "Asia/Taipei"
            && descriptor.NextRunAtUtc == new DateTime(2026, 7, 31, 15, 50, 0, DateTimeKind.Utc));
        Assert.Contains(descriptors, descriptor => descriptor.JobKey == ScheduledJobKey.AutomaticSnapshot
            && descriptor.NextRunAtUtc is null
            && !descriptor.IsEnabled);
        Assert.Contains(descriptors, descriptor => descriptor.JobKey == ScheduledJobKey.StockPriceUpdate
            && descriptor.NextRunAtUtc == new DateTime(2026, 7, 15, 15, 0, 0, DateTimeKind.Utc));
        Assert.Contains(descriptors, descriptor => descriptor.JobKey == ScheduledJobKey.HistoricalMarketDataSync
            && descriptor.NextRunAtUtc == new DateTime(2026, 7, 15, 15, 30, 0, DateTimeKind.Utc));
    }
}
