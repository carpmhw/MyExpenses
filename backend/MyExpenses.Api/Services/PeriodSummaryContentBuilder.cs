using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MyExpenses.Api.Data;
using MyExpenses.Api.Endpoints;
using MyExpenses.Api.Models;

namespace MyExpenses.Api.Services;

/// <summary>
/// 以既有報表查詢組出月報與年報內容。只負責計算：快照由呼叫端挑選、結果由呼叫端保存。
/// 期間須已結束或為最後一天（股票績效不接受未來日期）。
/// </summary>
public sealed class PeriodSummaryContentBuilder
{
    private const int TopCategoryCount = 5;

    private readonly AppDbContext _db;
    private readonly TimeZoneService _timeZoneService;
    private readonly ConsumptionQueryService _consumptionQueryService;

    /// <summary>目前時間與系統時區皆由 <see cref="TimeZoneService"/> 提供，不另外注入時鐘。</summary>
    public PeriodSummaryContentBuilder(
        AppDbContext db,
        TimeZoneService timeZoneService,
        ConsumptionQueryService consumptionQueryService)
    {
        _db = db;
        _timeZoneService = timeZoneService;
        _consumptionQueryService = consumptionQueryService;
    }

    /// <summary>
    /// 建立月報。下月預計應繳指報告月份的下一個月，金額依產生當下的未繳狀態。
    /// </summary>
    public async Task<PeriodSummaryContent> BuildMonthAsync(
        int year,
        int month,
        SnapshotBatch? startSnapshot,
        SnapshotBatch? endSnapshot,
        CancellationToken cancellationToken = default)
    {
        var start = new DateOnly(year, month, 1);
        var end = start.AddMonths(1).AddDays(-1);
        var previousStart = start.AddMonths(-1);

        // 沒有帳目的月份不在趨勢資料中，此時收支確實為零。
        var trend = await ReportEndpoints.GetIncomeExpenseTrendAsync(_db, previousStart, end, cancellationToken);
        var current = trend.SingleOrDefault(point => point.Month == $"{start.Year:D4}/{start.Month:D2}");
        var previous = trend.SingleOrDefault(point => point.Month == $"{previousStart.Year:D4}/{previousStart.Month:D2}");
        var income = current?.Income ?? 0m;
        var expense = current?.Expense ?? 0m;
        var incomeDifference = income - (previous?.Income ?? 0m);
        var expenseDifference = expense - (previous?.Expense ?? 0m);

        var previousCategories = (await ReportEndpoints.GetCategoryDistributionAsync(
                _db, previousStart, start.AddDays(-1), cancellationToken))
            .ToDictionary(item => item.CategoryId, item => item.Total);
        var topCategories = (await GetTopCategoriesAsync(start, end, cancellationToken))
            .Select(item => item with
            {
                PreviousMonthAmount = previousCategories.GetValueOrDefault(item.CategoryId),
            })
            .ToList();

        var nextMonth = await ReportEndpoints.GetInstallmentForecastAsync(
            _db, start.AddMonths(1), 1, cancellationToken);

        return new PeriodSummaryContent
        {
            IncomeExpense = new PeriodSummaryIncomeExpense(income, expense, income - expense),
            DifferenceFromPreviousMonth = new PeriodSummaryIncomeExpense(
                incomeDifference,
                expenseDifference,
                incomeDifference - expenseDifference),
            TopCategories = topCategories,
            CreditCard = await GetCreditCardAsync(start, end, cancellationToken),
            Installments = await GetInstallmentsAsync(start, end, nextMonth[0].TotalAmount, cancellationToken),
            NetWorth = BuildNetWorth(startSnapshot, endSnapshot),
            Investment = ToInvestment(
                await ReportEndpoints.GetStockPerformanceAsync(start, end, _db, _timeZoneService)),
        };
    }

    /// <summary>
    /// 建立年報。全部重新查詢全年資料而不加總月報，使補登帳目得以計入；
    /// 僅在 12 份月報齊備時才標示與月報加總的差額。年報不含下月預計應繳。
    /// </summary>
    public async Task<PeriodSummaryContent> BuildYearAsync(
        int year,
        SnapshotBatch? startSnapshot,
        SnapshotBatch? endSnapshot,
        CancellationToken cancellationToken = default)
    {
        var start = new DateOnly(year, 1, 1);
        var end = new DateOnly(year, 12, 31);

        var trend = (await ReportEndpoints.GetIncomeExpenseTrendAsync(_db, start, end, cancellationToken))
            .ToDictionary(point => point.Month);
        var months = Enumerable.Range(1, 12)
            .Select(month =>
            {
                var point = trend.GetValueOrDefault($"{year:D4}/{month:D2}");
                return new PeriodSummaryMonthTotals(month, point?.Income ?? 0m, point?.Expense ?? 0m);
            })
            .ToList();
        var income = months.Sum(month => month.Income);
        var expense = months.Sum(month => month.Expense);

        var monthlyReports = await _db.PeriodSummaryReports
            .AsNoTracking()
            .Where(report => report.PeriodType == PeriodSummaryPeriodType.Month && report.Year == year)
            .Select(report => report.ContentJson)
            .ToListAsync(cancellationToken);
        PeriodSummaryMonthlyReportDifference? monthlyReportDifference = null;
        // (PeriodType, Year, Month) 唯一，筆數為 12 即代表每個月都有。
        if (monthlyReports.Count == 12)
        {
            var totals = monthlyReports
                .Select(json => JsonSerializer.Deserialize<PeriodSummaryContent>(
                    json, PeriodSummaryContent.JsonOptions)!.IncomeExpense)
                .ToList();
            var difference = new PeriodSummaryMonthlyReportDifference(
                income - totals.Sum(item => item.Income),
                expense - totals.Sum(item => item.Expense));
            if (difference.Income != 0m || difference.Expense != 0m)
                monthlyReportDifference = difference;
        }

        var performance = await ReportEndpoints.GetStockPerformanceAsync(start, end, _db, _timeZoneService);

        return new PeriodSummaryContent
        {
            IncomeExpense = new PeriodSummaryIncomeExpense(income, expense, income - expense),
            TopCategories = await GetTopCategoriesAsync(start, end, cancellationToken),
            CreditCard = await GetCreditCardAsync(start, end, cancellationToken),
            Installments = await GetInstallmentsAsync(start, end, null, cancellationToken),
            NetWorth = BuildNetWorth(startSnapshot, endSnapshot),
            Investment = ToInvestment(performance),
            Annual = new PeriodSummaryAnnual(months, performance.Twr, performance.Xirr, monthlyReportDifference),
        };
    }

    /// <summary>期初淨值來源：期間第一天（系統時區）之前最近的快照，不限回溯多久。</summary>
    public async Task<SnapshotBatch?> FindOpeningSnapshotAsync(
        DateOnly periodStart,
        CancellationToken cancellationToken = default)
    {
        var startUtc = _timeZoneService.ConvertLocalDateRangeToUtc(periodStart, periodStart).StartUtc;
        return await _db.SnapshotBatches
            .AsNoTracking()
            .Where(snapshot => snapshot.SnapshotDate < startUtc)
            .OrderByDescending(snapshot => snapshot.SnapshotDate)
            .ThenByDescending(snapshot => snapshot.Id)
            .FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>
    /// 沒有月結快照時的期末淨值來源：期末當天或之前最近的快照，但不早於期間第一天，
    /// 以免把上一期的淨值當成本期期末。
    /// </summary>
    public async Task<SnapshotBatch?> FindClosingSnapshotAsync(
        DateOnly periodStart,
        DateOnly periodEnd,
        CancellationToken cancellationToken = default)
    {
        var range = _timeZoneService.ConvertLocalDateRangeToUtc(periodStart, periodEnd);
        return await _db.SnapshotBatches
            .AsNoTracking()
            .Where(snapshot => snapshot.SnapshotDate >= range.StartUtc
                && snapshot.SnapshotDate < range.EndExclusiveUtc)
            .OrderByDescending(snapshot => snapshot.SnapshotDate)
            .ThenByDescending(snapshot => snapshot.Id)
            .FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>取支出前五名分類；同額時以分類 ID 決定順序，讓名次可重現。</summary>
    private async Task<IReadOnlyList<PeriodSummaryCategory>> GetTopCategoriesAsync(
        DateOnly start,
        DateOnly end,
        CancellationToken cancellationToken)
        => (await ReportEndpoints.GetCategoryDistributionAsync(_db, start, end, cancellationToken))
            .OrderByDescending(item => item.Total)
            .ThenBy(item => item.CategoryId)
            .Take(TopCategoryCount)
            .Select(item => new PeriodSummaryCategory(
                item.CategoryId, item.CategoryName, item.Total, item.Percentage, null))
            .ToList();

    /// <summary>依 consumption 查詢的認列口徑彙總刷卡總額與各卡金額。</summary>
    private async Task<PeriodSummaryCreditCard> GetCreditCardAsync(
        DateOnly start,
        DateOnly end,
        CancellationToken cancellationToken)
    {
        var items = await _consumptionQueryService.GetCreditCardItemsAsync(start, end, cancellationToken);
        var cards = items
            .GroupBy(item => item.Card)
            .Select(group => new PeriodSummaryCardAmount(
                group.Key?.Id,
                group.Key?.BankName,
                group.Key?.LastFourDigits,
                group.Sum(item => item.Amount)))
            .OrderByDescending(card => card.Amount)
            .ThenBy(card => card.CardId)
            .ToList();
        return new PeriodSummaryCreditCard(items.Sum(item => item.Amount), cards);
    }

    /// <summary>依繳款截止日認列期間應繳；未繳口徑與分期頁的本月應繳相同。</summary>
    private async Task<PeriodSummaryInstallments> GetInstallmentsAsync(
        DateOnly start,
        DateOnly end,
        decimal? nextMonthDue,
        CancellationToken cancellationToken)
    {
        var payments = await _db.InstallmentPayments
            .AsNoTracking()
            .Where(payment => payment.DueDate.HasValue
                && payment.DueDate.Value >= start
                && payment.DueDate.Value <= end)
            .ToListAsync(cancellationToken);
        var due = payments.Sum(payment => payment.Amount);
        var paid = payments.Where(payment => payment.IsPaid).Sum(payment => payment.Amount);
        return new PeriodSummaryInstallments(due, paid, due - paid, nextMonthDue);
    }

    /// <summary>
    /// 只取快照保存值組出淨值區塊。缺任一端或兩端淨資產基準不同時不計算差額，避免以 0 或不同口徑相減。
    /// </summary>
    private PeriodSummaryNetWorth BuildNetWorth(SnapshotBatch? startSnapshot, SnapshotBatch? endSnapshot)
    {
        var start = ToNetWorthPoint(startSnapshot, PeriodSummaryUnavailableReason.MissingStartSnapshot);
        var end = ToNetWorthPoint(endSnapshot, PeriodSummaryUnavailableReason.MissingEndSnapshot);
        if (start.Snapshot is null || end.Snapshot is null)
            return new PeriodSummaryNetWorth(start, end, null);
        if (start.Snapshot.NetWorthBasis != end.Snapshot.NetWorthBasis)
        {
            return new PeriodSummaryNetWorth(
                start, end, null, PeriodSummaryUnavailableReason.IncompatibleNetWorthBasis);
        }

        return new PeriodSummaryNetWorth(start, end, new PeriodSummaryNetWorthAmounts(
            end.Snapshot.NetWorth - start.Snapshot.NetWorth,
            end.Snapshot.BankBalance - start.Snapshot.BankBalance,
            end.Snapshot.StockValue - start.Snapshot.StockValue));
    }

    /// <summary>將快照複製成定格值，日期以系統時區本地日期表示。</summary>
    private PeriodSummaryNetWorthPoint ToNetWorthPoint(
        SnapshotBatch? snapshot,
        PeriodSummaryUnavailableReason missingReason)
        => snapshot is null
            ? new PeriodSummaryNetWorthPoint(null, missingReason)
            : new PeriodSummaryNetWorthPoint(new PeriodSummarySnapshotValue(
                snapshot.Id,
                DateOnly.FromDateTime(_timeZoneService.ConvertUtcToLocal(snapshot.SnapshotDate)),
                snapshot.TotalNetWorth,
                snapshot.NetWorthBasis,
                snapshot.TotalBankBalance,
                snapshot.TotalStockValue));

    /// <summary>
    /// 加總期間內的月度點；績效報表的 Summary 是全部台帳的累計值，不能代表單一期間。
    /// </summary>
    private static PeriodSummaryInvestment ToInvestment(StockPerformanceReport report)
        => new(
            report.MonthlyPoints.Sum(point => point.RealizedGainLoss),
            report.MonthlyPoints.Sum(point => point.DividendIncome));
}
