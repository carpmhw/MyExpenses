using System.Net;
using System.Data;
using Microsoft.EntityFrameworkCore;
using MyExpenses.Api.Data;
using MyExpenses.Api.Models;

namespace MyExpenses.Api.Services;

/// <summary>Builds the read-only cross-source consumption view used by agents.</summary>
public sealed class ConsumptionQueryService
{
    private const string RepaymentCategoryCode = "living";
    private const string RepaymentDescriptionMarker = "信用卡帳單";

    private readonly AppDbContext _db;
    private readonly TimeZoneService _timeZoneService;

    /// <summary>建立 consumption 查詢服務。</summary>
    public ConsumptionQueryService(AppDbContext db, TimeZoneService timeZoneService)
    {
        _db = db;
        _timeZoneService = timeZoneService;
    }

    /// <summary>
    /// 查詢指定期間的完整消費集合、摘要與資料涵蓋範圍。
    /// 全部 SQL 在同一個 Serializable 交易內執行，項目、總數、摘要與警告來自同一快照。
    /// 歷史關聯排除與多重關聯警告都以全域分期資料判斷，不受期間或篩選影響；搜尋刻意留在記憶體以
    /// <see cref="StringComparison.OrdinalIgnoreCase"/> 比對，不改用只對 ASCII 不分大小寫的 SQLite LIKE。
    /// </summary>
    public async Task<ConsumptionQueryResponse> QueryAsync(
        DateOnly? startDate,
        DateOnly? endDate,
        string? source,
        int? categoryId,
        string? search,
        int? page,
        int? pageSize,
        CancellationToken cancellationToken = default)
    {
        var (validatedStartDate, validatedEndDate) = ValidateDateRange(startDate, endDate);
        var validatedSource = ValidateSource(source);
        var validatedPage = ValidatePage(page);
        var validatedPageSize = ValidatePageSize(pageSize);
        if (categoryId is <= 0)
            throw ValidationError("categoryId 必須是正整數");

        await using var snapshot = await _db.Database.BeginTransactionAsync(
            IsolationLevel.Serializable,
            cancellationToken);

        var normalizedSearch = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        // 依交易 ID 遞增排序，與原本經 IX_Installments_TransactionId 掃描後分組的警告順序一致。
        var warnings = (await _db.Installments
                .AsNoTracking()
                .Where(item => item.TransactionId != null)
                .GroupBy(item => item.TransactionId!.Value)
                .Where(group => group.Count() > 1)
                .Select(group => group.Key)
                .OrderBy(transactionId => transactionId)
                .ToListAsync(cancellationToken))
            .Select(transactionId => $"Transaction {transactionId} is referenced by multiple installment records")
            .ToList();

        // 全量只讀排序、加總與搜尋需要的欄位；分類、付款方式與卡片等顯示欄位只為當頁補讀。
        var hasSearch = normalizedSearch is not null;
        var rows = new List<ConsumptionRow>();
        if (validatedSource != ConsumptionSource.CreditCard)
        {
            var ordinaryQuery = _db.Transactions
                .AsNoTracking()
                .Where(item => item.Type == TransactionType.Expense)
                .Where(item => item.Date >= validatedStartDate && item.Date <= validatedEndDate)
                .Where(item => !_db.Installments.Any(link => link.TransactionId == item.Id))
                // SQLite instr 為區分大小寫的子字串比對，與卡費判斷原本的 StringComparison.Ordinal 一致。
                .Where(item => !(item.Category.SystemCode == RepaymentCategoryCode
                    && item.Description != null
                    && item.Description.Contains(RepaymentDescriptionMarker)));
            if (categoryId.HasValue)
                ordinaryQuery = ordinaryQuery.Where(item => item.CategoryId == categoryId.Value);
            var ordinaryRows = await ordinaryQuery
                .Select(item => new ConsumptionRow(
                    false,
                    item.Id,
                    item.Date,
                    item.Amount,
                    hasSearch ? item.Description : null,
                    hasSearch ? item.Notes : null,
                    item.CategoryId))
                .ToListAsync(cancellationToken);
            rows.AddRange(hasSearch
                ? ordinaryRows.Where(row => ContainsText(row.Description, normalizedSearch!) || ContainsText(row.Notes, normalizedSearch!))
                : ordinaryRows);
        }

        // 未分類涵蓋在分類篩選與分頁前統計；一般支出必有類別，因此只來自刷卡。
        var uncategorizedCount = 0;
        var uncategorizedAmount = 0m;
        if (validatedSource != ConsumptionSource.Ordinary)
        {
            var creditQuery = _db.Installments
                .AsNoTracking()
                .Where(item => item.PurchaseDate >= validatedStartDate && item.PurchaseDate <= validatedEndDate);
            // 指定分類時另讀未分類刷卡，只用於揭露涵蓋，不納入結果。
            if (categoryId.HasValue)
                creditQuery = creditQuery.Where(item => item.CategoryId == categoryId.Value || item.CategoryId == null);
            var creditRows = await creditQuery
                .Select(item => new ConsumptionRow(
                    true,
                    item.Id,
                    item.PurchaseDate,
                    item.TotalAmount,
                    hasSearch ? item.Description : null,
                    null,
                    item.CategoryId))
                .ToListAsync(cancellationToken);
            foreach (var row in creditRows)
            {
                if (hasSearch && !ContainsText(row.Description, normalizedSearch!))
                    continue;
                if (row.CategoryId is null)
                {
                    uncategorizedCount++;
                    uncategorizedAmount += row.Amount;
                }
                if (!categoryId.HasValue || row.CategoryId == categoryId.Value)
                    rows.Add(row);
            }
        }

        // 排序鍵與公開契約相同：日期新到舊、來源名稱 ordinal 遞增（credit_card 先於 ordinary）、來源 ID 新到舊。
        rows.Sort((left, right) =>
        {
            var byDate = right.Date.CompareTo(left.Date);
            if (byDate != 0)
                return byDate;
            var bySource = right.IsCreditCard.CompareTo(left.IsCreditCard);
            return bySource != 0 ? bySource : right.Id.CompareTo(left.Id);
        });
        var ordinaryAmount = 0m;
        var creditCardAmount = 0m;
        foreach (var row in rows)
        {
            if (row.IsCreditCard)
                creditCardAmount += row.Amount;
            else
                ordinaryAmount += row.Amount;
        }
        var summary = new ConsumptionSummary(ordinaryAmount + creditCardAmount, ordinaryAmount, creditCardAmount, rows.Count);
        var offset = (long)(validatedPage - 1) * validatedPageSize;
        var pageRows = rows
            .Skip((int)Math.Min(offset, rows.Count))
            .Take(validatedPageSize)
            .ToList();

        var pageOrdinaryIds = pageRows.Where(row => !row.IsCreditCard).Select(row => row.Id).ToList();
        var pageCreditIds = pageRows.Where(row => row.IsCreditCard).Select(row => row.Id).ToList();
        var ordinarySource = SourceName(ConsumptionSource.Ordinary);
        var creditSource = SourceName(ConsumptionSource.CreditCard);
        var ordinaryDetails = pageOrdinaryIds.Count == 0
            ? new Dictionary<int, ConsumptionItem>()
            : await _db.Transactions
                .AsNoTracking()
                .Where(item => pageOrdinaryIds.Contains(item.Id))
                .Select(item => new ConsumptionItem(
                    ordinarySource,
                    item.Id,
                    item.Date,
                    item.Amount,
                    item.Description,
                    item.Notes,
                    item.CategoryId,
                    item.Category.Name,
                    item.Category.SystemCode,
                    item.PaymentMethod == null ? null : item.PaymentMethod.Id,
                    item.PaymentMethod == null ? null : item.PaymentMethod.Name,
                    null,
                    item.Id))
                .ToDictionaryAsync(item => item.SourceId, cancellationToken);
        var creditDetails = pageCreditIds.Count == 0
            ? new Dictionary<int, ConsumptionItem>()
            : await _db.Installments
                .AsNoTracking()
                .Where(item => pageCreditIds.Contains(item.Id))
                .Select(item => new ConsumptionItem(
                    creditSource,
                    item.Id,
                    item.PurchaseDate,
                    item.TotalAmount,
                    item.Description,
                    null,
                    item.CategoryId,
                    item.Category == null ? null : item.Category.Name,
                    item.Category == null ? null : item.Category.SystemCode,
                    null,
                    null,
                    item.Card == null
                        ? null
                        : new CreditCardConsumptionCard(item.Card.Id, item.Card.BankName, item.Card.LastFourDigits),
                    item.TransactionId))
                .ToDictionaryAsync(item => item.SourceId, cancellationToken);
        var pagedItems = pageRows
            .Select(row => row.IsCreditCard ? creditDetails[row.Id] : ordinaryDetails[row.Id])
            .ToList();

        await snapshot.CommitAsync(cancellationToken);

        return new ConsumptionQueryResponse(
            pagedItems,
            rows.Count,
            validatedPage,
            validatedPageSize,
            "consumption",
            new ConsumptionPeriod(validatedStartDate, validatedEndDate),
            _timeZoneService.TimeZoneId,
            new ConsumptionFilters(
                SourceName(validatedSource),
                categoryId,
                normalizedSearch),
            summary,
            new ConsumptionCoverage(
                true,
                "刷卡消費依使用者指定的支出類別歸類；未分類刷卡不依描述推測，也不在任何分類篩選結果內",
                "依消費日期認列信用卡消費總額，並排除生活分類且描述含信用卡帳單的繳款",
                "只涵蓋資料庫中已記錄且符合條件的消費",
                uncategorizedCount,
                uncategorizedAmount),
            warnings);
    }

    /// <summary>
    /// 回傳依購買日落在期間內的全部信用卡消費（不分頁），供查詢與期間總結共用認列口徑。
    /// 卡費繳款是普通帳目而非刷卡紀錄，因此不會出現在這裡。
    /// </summary>
    public async Task<IReadOnlyList<ConsumptionItem>> GetCreditCardItemsAsync(
        DateOnly startDate,
        DateOnly endDate,
        CancellationToken cancellationToken = default)
    {
        var installments = await _db.Installments
            .AsNoTracking()
            .Include(item => item.Card)
            .Where(item => item.PurchaseDate >= startDate && item.PurchaseDate <= endDate)
            .ToListAsync(cancellationToken);

        return installments.Select(ToCreditCardItem).ToList();
    }

    /// <summary>將信用卡分期轉為以購買日及總額認列的 consumption item。</summary>
    private static ConsumptionItem ToCreditCardItem(Installment installment)
        => new(
            SourceName(ConsumptionSource.CreditCard),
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
                : new CreditCardConsumptionCard(
                    installment.Card.Id,
                    installment.Card.BankName,
                    installment.Card.LastFourDigits),
            installment.TransactionId);

    /// <summary>判斷字串是否包含查詢文字。</summary>
    private static bool ContainsText(string? value, string search)
        => value?.Contains(search, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>驗證並正規化消費查詢日期範圍。</summary>
    private static (DateOnly StartDate, DateOnly EndDate) ValidateDateRange(DateOnly? startDate, DateOnly? endDate)
    {
        if (!startDate.HasValue || !endDate.HasValue)
            throw ValidationError("startDate 與 endDate 為必填欄位");
        if (endDate.Value < startDate.Value)
            throw ValidationError("endDate 不可早於 startDate");
        return (startDate.Value, endDate.Value);
    }

    /// <summary>驗證 consumption 查詢來源參數。</summary>
    private static ConsumptionSource ValidateSource(string? source)
    {
        if (string.IsNullOrWhiteSpace(source))
            return ConsumptionSource.All;

        return source.Trim().ToLowerInvariant() switch
        {
            "all" => ConsumptionSource.All,
            "ordinary" => ConsumptionSource.Ordinary,
            "credit_card" => ConsumptionSource.CreditCard,
            _ => throw ValidationError("source 必須是 all、ordinary 或 credit_card"),
        };
    }

    /// <summary>將來源列舉轉為公開 API 契約使用的 snake_case 名稱。</summary>
    private static string SourceName(ConsumptionSource source)
        => source switch
        {
            ConsumptionSource.All => "all",
            ConsumptionSource.Ordinary => "ordinary",
            ConsumptionSource.CreditCard => "credit_card",
            _ => throw new ArgumentOutOfRangeException(nameof(source)),
        };

    /// <summary>驗證 consumption 查詢頁碼。</summary>
    private static int ValidatePage(int? page)
    {
        if (page is <= 0)
            throw ValidationError("page 必須是正整數");
        return page ?? 1;
    }

    /// <summary>驗證 consumption 查詢頁面大小。</summary>
    private static int ValidatePageSize(int? pageSize)
    {
        if (pageSize is <= 0 or > 100)
            throw ValidationError("pageSize 必須介於 1 與 100 之間");
        return pageSize ?? 20;
    }

    /// <summary>建立 consumption 查詢參數錯誤。</summary>
    private static FinancialCommandException ValidationError(string detail)
        => new((int)HttpStatusCode.BadRequest, "Invalid consumption query", detail);

    /// <summary>
    /// 全量排序與加總用的精簡列；描述與備註只在有搜尋時讀取，類別供刷卡分類篩選與未分類涵蓋，其他顯示欄位由當頁補讀。
    /// </summary>
    private readonly record struct ConsumptionRow(
        bool IsCreditCard,
        int Id,
        DateOnly Date,
        decimal Amount,
        string? Description,
        string? Notes,
        int? CategoryId);
}

/// <summary>Consumption 查詢可用的資料來源。</summary>
public enum ConsumptionSource
{
    All,
    Ordinary,
    CreditCard,
}

/// <summary>跨來源 consumption 查詢回應。</summary>
public sealed record ConsumptionQueryResponse(
    IReadOnlyList<ConsumptionItem> Items,
    int Total,
    int Page,
    int PageSize,
    string Basis,
    ConsumptionPeriod Period,
    string TimeZoneId,
    ConsumptionFilters Filters,
    ConsumptionSummary Summary,
    ConsumptionCoverage Coverage,
    IReadOnlyList<string> Warnings);

/// <summary>Consumption 查詢中的單筆來源資料。</summary>
public sealed record ConsumptionItem(
    string SourceType,
    int SourceId,
    DateOnly Date,
    decimal Amount,
    string? Description,
    string? Notes,
    int? CategoryId,
    string? CategoryName,
    string? CategorySystemCode,
    int? PaymentMethodId,
    string? PaymentMethodName,
    CreditCardConsumptionCard? Card,
    int? TransactionId);

/// <summary>Consumption 查詢的日期區間。</summary>
public sealed record ConsumptionPeriod(DateOnly StartDate, DateOnly EndDate);

/// <summary>Consumption 查詢實際套用的篩選條件。</summary>
public sealed record ConsumptionFilters(string Source, int? CategoryId, string? Search);

/// <summary>Consumption 查詢完整結果集合的摘要。</summary>
public sealed record ConsumptionSummary(
    decimal TotalAmount,
    decimal OrdinaryAmount,
    decimal CreditCardAmount,
    int Count);

/// <summary>Consumption 查詢的資料涵蓋與會計口徑說明。</summary>
public sealed record ConsumptionCoverage(
    bool CreditCardCategoriesAvailable,
    string CategoryNote,
    string RecognitionNote,
    string CompletenessNote,
    int UncategorizedCount,
    decimal UncategorizedAmount);

/// <summary>Consumption 查詢中的信用卡識別資訊。</summary>
public sealed record CreditCardConsumptionCard(int Id, string BankName, string LastFourDigits);
