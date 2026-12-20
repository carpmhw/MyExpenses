using System.Data;
using Microsoft.EntityFrameworkCore;
using MyExpenses.Api.Data;
using MyExpenses.Api.Models;
using MyExpenses.Api.Services;

namespace MyExpenses.Api.Benchmarks;

/// <summary>
/// 凍結優化前 <see cref="ConsumptionQueryService.QueryAsync"/> 的查詢與合併邏輯，作為交錯量測的基準與逐欄比對來源。
/// 刻意不共用正式服務的任何查詢程式碼，正式服務之後如何調整都不影響基準；量測場景皆為合法參數，因此省略驗證分支。
/// </summary>
public sealed class BaselineConsumptionQuery(AppDbContext db, string timeZoneId)
{
    private const string RepaymentCategoryCode = "living";
    private const string RepaymentDescriptionMarker = "信用卡帳單";

    /// <summary>以原版演算法查詢：載入全部分期關聯與區間實體，在記憶體篩選、排序、加總後分頁。</summary>
    public async Task<ConsumptionQueryResponse> QueryAsync(ConsumptionScenario scenario, CancellationToken cancellationToken = default)
    {
        var source = scenario.Source;
        var categoryId = scenario.CategoryId;
        await using var snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);

        var normalizedSearch = string.IsNullOrWhiteSpace(scenario.Search) ? null : scenario.Search.Trim();
        var linkedInstallments = await db.Installments
            .AsNoTracking()
            .Select(item => new { item.Id, item.TransactionId })
            .ToListAsync(cancellationToken);
        var linkedTransactionIds = linkedInstallments
            .Where(item => item.TransactionId.HasValue)
            .Select(item => item.TransactionId!.Value)
            .ToHashSet();
        var warnings = linkedInstallments
            .Where(item => item.TransactionId.HasValue)
            .GroupBy(item => item.TransactionId!.Value)
            .Where(group => group.Count() > 1)
            .Select(group => $"Transaction {group.Key} is referenced by multiple installment records")
            .ToList();

        var ordinary = await db.Transactions
            .AsNoTracking()
            .Include(item => item.Category)
            .Include(item => item.PaymentMethod)
            .Where(item => item.Type == TransactionType.Expense)
            .Where(item => !linkedTransactionIds.Contains(item.Id))
            .Where(item => item.Date >= scenario.StartDate && item.Date <= scenario.EndDate)
            .ToListAsync(cancellationToken);
        ordinary = ordinary.Where(item => !(item.Category.SystemCode == RepaymentCategoryCode
            && item.Description?.Contains(RepaymentDescriptionMarker, StringComparison.Ordinal) == true)).ToList();

        var installments = await db.Installments
            .AsNoTracking()
            .Include(item => item.Card)
            .Where(item => item.PurchaseDate >= scenario.StartDate && item.PurchaseDate <= scenario.EndDate)
            .ToListAsync(cancellationToken);
        var credit = installments.Select(ToCreditCardItem).ToList();

        IEnumerable<ConsumptionItem> items = ordinary.Select(ToOrdinaryItem);
        if (categoryId.HasValue)
            items = items.Where(item => item.CategoryId == categoryId.Value);
        if (normalizedSearch is not null)
            items = items.Where(item => ContainsText(item.Description, normalizedSearch)
                || ContainsText(item.Notes, normalizedSearch));
        if (source == ConsumptionSource.CreditCard)
            items = Enumerable.Empty<ConsumptionItem>();

        IEnumerable<ConsumptionItem> creditItems = credit;
        if (normalizedSearch is not null)
            creditItems = creditItems.Where(item => ContainsText(item.Description, normalizedSearch));
        if (source == ConsumptionSource.Ordinary || categoryId.HasValue)
            creditItems = Enumerable.Empty<ConsumptionItem>();

        var allItems = items
            .Concat(creditItems)
            .OrderByDescending(item => item.Date)
            .ThenBy(item => item.SourceType, StringComparer.Ordinal)
            .ThenByDescending(item => item.SourceId)
            .ToList();
        var summary = new ConsumptionSummary(
            allItems.Sum(item => item.Amount),
            allItems.Where(item => item.SourceType == "ordinary").Sum(item => item.Amount),
            allItems.Where(item => item.SourceType == "credit_card").Sum(item => item.Amount),
            allItems.Count);
        var offset = (long)(scenario.Page - 1) * scenario.PageSize;
        var pagedItems = allItems
            .Skip((int)Math.Min(offset, allItems.Count))
            .Take(scenario.PageSize)
            .ToList();

        await snapshot.CommitAsync(cancellationToken);

        return new ConsumptionQueryResponse(
            pagedItems,
            allItems.Count,
            scenario.Page,
            scenario.PageSize,
            "consumption",
            new ConsumptionPeriod(scenario.StartDate, scenario.EndDate),
            timeZoneId,
            new ConsumptionFilters(
                source switch
                {
                    ConsumptionSource.Ordinary => "ordinary",
                    ConsumptionSource.CreditCard => "credit_card",
                    _ => "all",
                },
                categoryId,
                normalizedSearch),
            summary,
            new ConsumptionCoverage(
                false,
                "信用卡消費目前沒有分類；分類篩選只涵蓋普通交易",
                "依消費日期認列信用卡消費總額，並排除生活分類且描述含信用卡帳單的繳款",
                "只涵蓋資料庫中已記錄且符合條件的消費",
                // 原版沒有未分類涵蓋；比對時排除整個 coverage，這裡只為滿足目前的回應型別。
                0,
                0m),
            warnings);
    }

    /// <summary>原版普通交易轉換。</summary>
    private static ConsumptionItem ToOrdinaryItem(Transaction transaction)
        => new(
            "ordinary",
            transaction.Id,
            transaction.Date,
            transaction.Amount,
            transaction.Description,
            transaction.Notes,
            transaction.CategoryId,
            transaction.Category.Name,
            transaction.Category.SystemCode,
            transaction.PaymentMethod?.Id,
            transaction.PaymentMethod?.Name,
            null,
            transaction.Id);

    /// <summary>原版信用卡分期轉換。</summary>
    private static ConsumptionItem ToCreditCardItem(Installment installment)
        => new(
            "credit_card",
            installment.Id,
            installment.PurchaseDate,
            installment.TotalAmount,
            installment.Description,
            null,
            null,
            null,
            null,
            null,
            null,
            installment.Card is null
                ? null
                : new CreditCardConsumptionCard(installment.Card.Id, installment.Card.BankName, installment.Card.LastFourDigits),
            installment.TransactionId);

    /// <summary>原版不分大小寫的包含比對。</summary>
    private static bool ContainsText(string? value, string search)
        => value?.Contains(search, StringComparison.OrdinalIgnoreCase) == true;
}

/// <summary>
/// 單一量測場景的查詢參數；頁長固定由場景決定。<see cref="SemanticChange"/> 代表刷卡分類上線後結果本來就應與原版不同，
/// 只量測耗時並列出兩者總筆數，不做逐欄比對。
/// </summary>
public sealed record ConsumptionScenario(
    string Name,
    DateOnly StartDate,
    DateOnly EndDate,
    ConsumptionSource Source,
    int? CategoryId,
    string? Search,
    int Page,
    int PageSize = 20,
    bool SemanticChange = false)
{
    /// <summary>轉為正式服務的 source 參數字串。</summary>
    public string SourceParameter => Source switch
    {
        ConsumptionSource.Ordinary => "ordinary",
        ConsumptionSource.CreditCard => "credit_card",
        _ => "all",
    };
}
