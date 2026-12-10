using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MyExpenses.Api.Data;
using MyExpenses.Api.Models;
using MyExpenses.Api.Services;

namespace MyExpenses.Api.Endpoints;

/// <summary>提供定格總結報告的查詢與已讀標記 API。</summary>
public static class PeriodSummaryEndpoints
{
    /// <summary>
    /// 註冊總結報告端點。讀取開放給 reports:read token；標記已讀刻意不宣告 scope，
    /// 讓 API token 依 default-deny 回 403，只有 browser owner 能改變已讀狀態。
    /// </summary>
    public static void MapPeriodSummaryEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/period-summaries");

        group.MapGet("", async (
            int? page,
            int? pageSize,
            AppDbContext db,
            TimeZoneService timeZoneService,
            TimeProvider timeProvider,
            CancellationToken cancellationToken) =>
        {
            var safePage = PaginationPolicy.NormalizePage(page);
            var safePageSize = PaginationPolicy.NormalizePageSize(pageSize);
            var total = await db.PeriodSummaryReports.CountAsync(cancellationToken);
            var reports = await OrderByPeriodDescending(db.PeriodSummaryReports.AsNoTracking())
                .Skip((safePage - 1) * safePageSize)
                .Take(safePageSize)
                .ToListAsync(cancellationToken);
            var items = reports.Select(report =>
            {
                var content = ReadContent(report);
                return new PeriodSummaryListItem(
                    report.Id,
                    report.PeriodType,
                    report.Year,
                    report.Month,
                    report.GeneratedAtUtc,
                    report.IsBackfilled,
                    report.ReadAtUtc is not null,
                    content.IncomeExpense.Income,
                    content.IncomeExpense.Expense);
            }).ToList();
            return Results.Ok(new PeriodSummaryListResponse(
                items,
                total,
                safePage,
                safePageSize,
                BusinessScheduleCalculator.CalculatePeriodSummaryNextRunUtc(
                    timeProvider.GetUtcNow().UtcDateTime,
                    timeZoneService.GetTimeZoneInfo())));
        })
        .RequireApiTokenScope(ApiTokenScopes.ReportsRead);

        group.MapGet("/unread", async (AppDbContext db, CancellationToken cancellationToken) =>
        {
            var unread = db.PeriodSummaryReports.AsNoTracking().Where(report => report.ReadAtUtc == null);
            var count = await unread.CountAsync(cancellationToken);
            var latest = await OrderByPeriodDescending(unread).FirstOrDefaultAsync(cancellationToken);
            if (latest is null)
                return Results.Ok(new PeriodSummaryUnreadResponse(count, null));

            var content = ReadContent(latest);
            var netWorth = content.NetWorth;
            // 端點缺快照的原因記在端點上；兩端都缺時以期末為主，因為期末淨值才是本期的結果。
            var unavailableReason = netWorth.Difference is null
                ? netWorth.DifferenceUnavailableReason
                    ?? netWorth.End.UnavailableReason
                    ?? netWorth.Start.UnavailableReason
                : null;
            // 內容中的分類已依支出金額由大到小排列。
            var top = content.TopCategories.Count > 0 ? content.TopCategories[0] : null;
            return Results.Ok(new PeriodSummaryUnreadResponse(count, new PeriodSummaryUnreadItem(
                latest.Id,
                latest.PeriodType,
                latest.Year,
                latest.Month,
                content.IncomeExpense.Income,
                content.IncomeExpense.Expense,
                netWorth.Difference?.NetWorth,
                unavailableReason,
                top is null ? null : new PeriodSummaryTopCategory(top.Name, top.Amount),
                latest.IsBackfilled)));
        })
        .RequireApiTokenScope(ApiTokenScopes.ReportsRead);

        group.MapGet("/{id:int}", async (int id, AppDbContext db, CancellationToken cancellationToken) =>
        {
            var report = await db.PeriodSummaryReports
                .AsNoTracking()
                .SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
            return report is null
                ? Results.Problem(detail: "找不到總結報告", statusCode: StatusCodes.Status404NotFound)
                : Results.Ok(new PeriodSummaryDetailResponse(
                    report.Id,
                    report.PeriodType,
                    report.Year,
                    report.Month,
                    report.GeneratedAtUtc,
                    report.IsBackfilled,
                    report.ReadAtUtc,
                    report.SchemaVersion,
                    ReadContent(report)));
        })
        .RequireApiTokenScope(ApiTokenScopes.ReportsRead);

        group.MapPost("/{id:int}/read", async (
            int id,
            AppDbContext db,
            TimeProvider timeProvider,
            CancellationToken cancellationToken) =>
        {
            var report = await db.PeriodSummaryReports
                .SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
            if (report is null)
                return Results.Problem(detail: "找不到總結報告", statusCode: StatusCodes.Status404NotFound);

            if (report.ReadAtUtc is null)
            {
                report.ReadAtUtc = timeProvider.GetUtcNow().UtcDateTime;
                await db.SaveChangesAsync(cancellationToken);
            }

            return Results.NoContent();
        });
    }

    /// <summary>期間新到舊；年報的期末涵蓋整年，固定排在同年 12 月月報之前。</summary>
    private static IOrderedQueryable<PeriodSummaryReport> OrderByPeriodDescending(
        IQueryable<PeriodSummaryReport> reports)
        => reports
            .OrderByDescending(report => report.Year)
            .ThenByDescending(report => report.Month ?? 13);

    /// <summary>以寫入端相同的序列化設定讀回定格內容；內容只由本系統寫入，不另做防禦性驗證。</summary>
    private static PeriodSummaryContent ReadContent(PeriodSummaryReport report)
        => JsonSerializer.Deserialize<PeriodSummaryContent>(report.ContentJson, PeriodSummaryContent.JsonOptions)!;
}

/// <summary>列表單筆摘要。</summary>
public sealed record PeriodSummaryListItem(
    int Id,
    PeriodSummaryPeriodType PeriodType,
    int Year,
    int? Month,
    DateTime GeneratedAtUtc,
    bool IsBackfilled,
    bool IsRead,
    decimal Income,
    decimal Expense);

/// <summary>分頁列表；<c>NextScheduledAtUtc</c> 供空狀態說明下一份月報的預計時間。</summary>
public sealed record PeriodSummaryListResponse(
    IReadOnlyList<PeriodSummaryListItem> Items,
    int Total,
    int Page,
    int PageSize,
    DateTime NextScheduledAtUtc);

/// <summary>單份報告的 metadata 與完整內容。</summary>
public sealed record PeriodSummaryDetailResponse(
    int Id,
    PeriodSummaryPeriodType PeriodType,
    int Year,
    int? Month,
    DateTime GeneratedAtUtc,
    bool IsBackfilled,
    DateTime? ReadAtUtc,
    int SchemaVersion,
    PeriodSummaryContent Content);

/// <summary>支出金額最高的分類。</summary>
public sealed record PeriodSummaryTopCategory(string Name, decimal Amount);

/// <summary>Dashboard 摘要卡片所需欄位；差額不可用時為 null 並附原因。</summary>
public sealed record PeriodSummaryUnreadItem(
    int Id,
    PeriodSummaryPeriodType PeriodType,
    int Year,
    int? Month,
    decimal Income,
    decimal Expense,
    decimal? NetWorthDifference,
    PeriodSummaryUnavailableReason? NetWorthDifferenceUnavailableReason,
    PeriodSummaryTopCategory? TopExpenseCategory,
    bool IsBackfilled);

/// <summary>未讀數量與期間最新的未讀報告摘要。</summary>
public sealed record PeriodSummaryUnreadResponse(int UnreadCount, PeriodSummaryUnreadItem? Latest);
