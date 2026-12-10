using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MyExpenses.Api.Data;
using MyExpenses.Api.Models;
using Xunit;

namespace MyExpenses.Api.Tests.Data;

public sealed class PeriodSummaryPersistenceTests
{
    /// <summary>驗證同一月份或同一年度不能保存第二份報告，年報的空月份也不例外。</summary>
    [Theory]
    [InlineData(PeriodSummaryPeriodType.Month, 11)]
    [InlineData(PeriodSummaryPeriodType.Year, null)]
    public async Task Schema_RejectsDuplicatePeriod(PeriodSummaryPeriodType periodType, int? month)
    {
        await using var connection = await OpenMigratedAsync();
        await using var db = CreateDb(connection);
        db.PeriodSummaryReports.Add(CreateReport(periodType, 2026, month));
        await db.SaveChangesAsync();

        db.PeriodSummaryReports.Add(CreateReport(periodType, 2026, month));

        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    /// <summary>驗證唯一限制不會誤擋不同期間，且年報可與同年月報並存。</summary>
    [Fact]
    public async Task Schema_AcceptsDistinctPeriods()
    {
        await using var connection = await OpenMigratedAsync();
        await using var db = CreateDb(connection);

        db.PeriodSummaryReports.AddRange(
            CreateReport(PeriodSummaryPeriodType.Month, 2026, 11),
            CreateReport(PeriodSummaryPeriodType.Month, 2026, 12),
            CreateReport(PeriodSummaryPeriodType.Month, 2027, 12),
            CreateReport(PeriodSummaryPeriodType.Year, 2026, null),
            CreateReport(PeriodSummaryPeriodType.Year, 2027, null));
        await db.SaveChangesAsync();

        Assert.Equal(5, await db.PeriodSummaryReports.CountAsync());
    }

    /// <summary>驗證刪除月結快照只清除引用，保存的報告內容與時間維持原樣。</summary>
    [Fact]
    public async Task DeletingSnapshot_ClearsReferenceAndKeepsReport()
    {
        await using var connection = await OpenMigratedAsync();
        var generatedAt = new DateTime(2026, 11, 30, 15, 50, 0, DateTimeKind.Utc);
        await using (var db = CreateDb(connection))
        {
            var snapshot = new SnapshotBatch { Name = "月結", SnapshotDate = generatedAt };
            db.SnapshotBatches.Add(snapshot);
            await db.SaveChangesAsync();
            var report = CreateReport(PeriodSummaryPeriodType.Month, 2026, 11);
            report.MonthEndSnapshotId = snapshot.Id;
            report.GeneratedAtUtc = generatedAt;
            db.PeriodSummaryReports.Add(report);
            await db.SaveChangesAsync();
        }

        await using (var db = CreateDb(connection))
        {
            db.SnapshotBatches.Remove(await db.SnapshotBatches.SingleAsync());
            await db.SaveChangesAsync();
        }

        await using var verify = CreateDb(connection);
        var stored = await verify.PeriodSummaryReports.SingleAsync();
        Assert.Null(stored.MonthEndSnapshotId);
        Assert.Null(stored.ReadAtUtc);
        Assert.Equal("{}", stored.ContentJson);
        Assert.Equal(1, stored.SchemaVersion);
        Assert.Equal(generatedAt, stored.GeneratedAtUtc);
        Assert.Equal(DateTimeKind.Utc, stored.GeneratedAtUtc.Kind);
    }

    /// <summary>驗證起點設定與依期間查詢最近嘗試所需的資料可保存並讀回。</summary>
    [Fact]
    public async Task SettingsAndAttempts_RoundTripByPeriod()
    {
        await using var connection = await OpenMigratedAsync();
        var first = new DateTime(2026, 11, 30, 15, 50, 0, DateTimeKind.Utc);
        await using (var db = CreateDb(connection))
        {
            db.PeriodSummarySettings.Add(new PeriodSummarySettings { StartYear = 2026, StartMonth = 12 });
            db.PeriodSummaryGenerationAttempts.AddRange(
                CreateAttempt(PeriodSummaryPeriodType.Year, null, first, "Failed"),
                CreateAttempt(PeriodSummaryPeriodType.Year, null, first.AddHours(1), "Succeeded"),
                CreateAttempt(PeriodSummaryPeriodType.Month, 12, first.AddHours(2), "Failed"));
            await db.SaveChangesAsync();
        }

        await using var verify = CreateDb(connection);
        var settings = await verify.PeriodSummarySettings.SingleAsync();
        var latest = await verify.PeriodSummaryGenerationAttempts
            .Where(a => a.PeriodType == PeriodSummaryPeriodType.Year && a.Year == 2026 && a.Month == null)
            .OrderByDescending(a => a.AttemptedAtUtc)
            .FirstAsync();

        Assert.Equal(PeriodSummarySettings.SingletonId, settings.Id);
        Assert.Equal((2026, 12), (settings.StartYear, settings.StartMonth));
        Assert.Equal("Succeeded", latest.ResultCode);
        Assert.Equal(first.AddHours(1), latest.AttemptedAtUtc);
        Assert.Equal(DateTimeKind.Utc, latest.AttemptedAtUtc.Kind);
    }

    /// <summary>驗證既有資料庫升級後保留快照，且新資料表為空。</summary>
    [Fact]
    public async Task Migration_UpgradesExistingDatabaseWithoutTouchingSnapshots()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = CreateDb(connection);
        await db.Database.MigrateAsync("20261021162049_AddTransactionDefaults");
        db.SnapshotBatches.Add(new SnapshotBatch { Name = "既有快照", TotalNetWorth = 123.45m });
        await db.SaveChangesAsync();

        await db.Database.MigrateAsync();

        Assert.Equal(123.45m, (await db.SnapshotBatches.AsNoTracking().SingleAsync()).TotalNetWorth);
        Assert.Empty(await db.PeriodSummaryReports.ToListAsync());
        Assert.Empty(await db.PeriodSummarySettings.ToListAsync());
        Assert.Empty(await db.PeriodSummaryGenerationAttempts.ToListAsync());
    }

    /// <summary>建立已套用全部 migration 的隔離記憶體 SQLite 連線。</summary>
    private static async Task<SqliteConnection> OpenMigratedAsync()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = CreateDb(connection);
        await db.Database.MigrateAsync();
        return connection;
    }

    /// <summary>建立共用指定連線的 context，讓各階段以獨立 change tracker 驗證資料庫行為。</summary>
    private static AppDbContext CreateDb(SqliteConnection connection)
        => new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);

    /// <summary>建立只填期間與最小內容的報告。</summary>
    private static PeriodSummaryReport CreateReport(PeriodSummaryPeriodType periodType, int year, int? month)
        => new() { PeriodType = periodType, Year = year, Month = month, ContentJson = "{}" };

    /// <summary>建立 2026 年指定期間的一筆產生嘗試。</summary>
    private static PeriodSummaryGenerationAttempt CreateAttempt(
        PeriodSummaryPeriodType periodType, int? month, DateTime attemptedAtUtc, string resultCode)
        => new()
        {
            PeriodType = periodType,
            Year = 2026,
            Month = month,
            AttemptedAtUtc = attemptedAtUtc,
            ResultCode = resultCode,
        };
}
