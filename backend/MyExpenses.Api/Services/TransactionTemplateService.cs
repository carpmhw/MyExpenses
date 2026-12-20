using Microsoft.EntityFrameworkCore;
using MyExpenses.Api.Data;
using MyExpenses.Api.Models;
using MyExpenses.Api.Models.Requests;
using MyExpenses.Api.Models.Responses;

namespace MyExpenses.Api.Services;

/// <summary>範本內容不合法時帶出欄位錯誤；鍵值與 JSON 欄位同為 camelCase。</summary>
public sealed class TransactionTemplateValidationException(IDictionary<string, string[]> errors)
    : Exception("範本內容不正確")
{
    public IDictionary<string, string[]> Errors { get; } = errors;
}

/// <summary>
/// 範本的讀寫與驗證。範本只保存可重複使用的欄位，與交易、刷卡命令完全分開：
/// 這裡不建立交易，刪除或修改範本也不影響任何歷史紀錄。
/// </summary>
public sealed class TransactionTemplateService(AppDbContext db, TimeProvider timeProvider)
{
    private const int MaxNameLength = 100;
    private const int MaxDescriptionLength = 500;
    private const int MaxNotesLength = 1000;
    private const int MaxPeriods = 60;

    /// <summary>依名稱、再依 ID 排序列出全部範本；範本數量由 owner 手動維護，不分頁。</summary>
    public async Task<IReadOnlyList<TransactionTemplateResponse>> ListAsync(CancellationToken cancellationToken = default)
    {
        var templates = await db.TransactionTemplates.AsNoTracking()
            .OrderBy(item => item.Name).ThenBy(item => item.Id)
            .ToListAsync(cancellationToken);
        var lookup = await LoadReferencesAsync(cancellationToken);
        return templates.Select(item => ToResponse(item, lookup)).ToList();
    }

    /// <summary>讀取單一範本與參照狀態；不存在時回傳 null。</summary>
    public async Task<TransactionTemplateResponse?> GetAsync(int id, CancellationToken cancellationToken = default)
    {
        var template = await db.TransactionTemplates.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        return template is null ? null : ToResponse(template, await LoadReferencesAsync(cancellationToken));
    }

    /// <summary>驗證後新增範本；任何欄位錯誤都不寫入。</summary>
    public async Task<TransactionTemplateResponse> CreateAsync(TransactionTemplateRequest request, CancellationToken cancellationToken = default)
    {
        var lookup = await LoadReferencesAsync(cancellationToken);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var template = new TransactionTemplate { CreatedAt = now };
        Apply(template, Validate(request, lookup), now);
        db.TransactionTemplates.Add(template);
        await db.SaveChangesAsync(cancellationToken);
        return ToResponse(template, lookup);
    }

    /// <summary>以完整內容取代範本；驗證失敗時原範本不變，不存在時回傳 null。</summary>
    public async Task<TransactionTemplateResponse?> UpdateAsync(int id, TransactionTemplateRequest request, CancellationToken cancellationToken = default)
    {
        var template = await db.TransactionTemplates.SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (template is null) return null;
        var lookup = await LoadReferencesAsync(cancellationToken);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        Apply(template, Validate(request, lookup), now);
        await db.SaveChangesAsync(cancellationToken);
        return ToResponse(template, lookup);
    }

    /// <summary>刪除範本；只移除範本本身，不觸及交易或刷卡。</summary>
    public async Task<bool> DeleteAsync(int id, CancellationToken cancellationToken = default)
        => await db.TransactionTemplates.Where(item => item.Id == id).ExecuteDeleteAsync(cancellationToken) > 0;

    /// <summary>
    /// 以白名單驗證並正規化請求。一般收支與刷卡的欄位互斥，跨類型欄位以欄位錯誤拒絕而非忽略；
    /// 指定的參照必須存在且相容，未指定則保留為 null。
    /// </summary>
    private static TransactionTemplateRequest Validate(TransactionTemplateRequest request, ReferenceLookup lookup)
    {
        var errors = new Dictionary<string, string[]>();
        void Fail(string field, string message) => errors[field] = [message];

        var name = request.Name?.Trim() ?? string.Empty;
        if (name.Length == 0) Fail("name", "請填寫範本名稱");
        else if (name.Length > MaxNameLength) Fail("name", $"範本名稱最多 {MaxNameLength} 字");
        var description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        if (description?.Length > MaxDescriptionLength) Fail("description", $"描述最多 {MaxDescriptionLength} 字");
        var notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim();
        if (notes?.Length > MaxNotesLength) Fail("notes", $"備註最多 {MaxNotesLength} 字");
        if (request.Amount is <= 0) Fail("amount", "金額必須大於零，或留空");

        switch (request.Kind)
        {
            case TransactionTemplateKind.Income or TransactionTemplateKind.Expense:
                if (request.CardId is not null) Fail("cardId", "一般收支範本不可指定信用卡");
                if (request.Periods is not null) Fail("periods", "一般收支範本不可指定期數");
                var categoryType = request.Kind == TransactionTemplateKind.Income ? CategoryType.Income : CategoryType.Expense;
                if (request.CategoryId is int categoryId && lookup.CategoryState(categoryId, categoryType) != TemplateReferenceState.Valid)
                    Fail("categoryId", "類別不存在或與收支類型不符");
                if (request.PaymentMethodId is int paymentMethodId && lookup.PaymentMethodState(paymentMethodId) != TemplateReferenceState.Valid)
                    Fail("paymentMethodId", "支付方式不存在或不可用於一般收支");
                break;
            case TransactionTemplateKind.CreditCard:
                if (request.PaymentMethodId is not null) Fail("paymentMethodId", "刷卡範本不可指定支付方式");
                if (notes is not null) Fail("notes", "刷卡範本不可填寫備註");
                if (request.CategoryId is int creditCategoryId && lookup.CategoryState(creditCategoryId, CategoryType.Expense) != TemplateReferenceState.Valid)
                    Fail("categoryId", "刷卡只能使用存在的支出類別");
                if (request.CardId is int cardId && lookup.CardState(cardId) != TemplateReferenceState.Valid)
                    Fail("cardId", "信用卡不存在");
                if (request.Periods is not (>= 1 and <= MaxPeriods)) Fail("periods", $"期數必須為 1 至 {MaxPeriods} 期");
                break;
            default:
                Fail("kind", "請選擇一般收入、一般支出或刷卡");
                break;
        }

        if (errors.Count > 0) throw new TransactionTemplateValidationException(errors);
        return request with { Name = name, Description = description, Notes = notes };
    }

    /// <summary>把已驗證的內容寫入實體；CreatedAt 只在新增時設定。</summary>
    private static void Apply(TransactionTemplate template, TransactionTemplateRequest valid, DateTime now)
    {
        template.Name = valid.Name!;
        template.Kind = valid.Kind!.Value;
        template.Amount = valid.Amount;
        template.CategoryId = valid.CategoryId;
        template.PaymentMethodId = valid.PaymentMethodId;
        template.CardId = valid.CardId;
        template.Description = valid.Description;
        template.Notes = valid.Notes;
        template.Periods = valid.Periods;
        template.UpdatedAt = now;
    }

    /// <summary>以讀取當下的參照資料計算各參照狀態；不適用於該類型的參照一律為 Unset。</summary>
    private static TransactionTemplateResponse ToResponse(TransactionTemplate template, ReferenceLookup lookup)
    {
        var isCredit = template.Kind == TransactionTemplateKind.CreditCard;
        var categoryType = template.Kind == TransactionTemplateKind.Income ? CategoryType.Income : CategoryType.Expense;
        var references = new TransactionTemplateReferences(
            template.CategoryId is int categoryId ? lookup.CategoryState(categoryId, categoryType) : TemplateReferenceState.Unset,
            !isCredit && template.PaymentMethodId is int paymentMethodId ? lookup.PaymentMethodState(paymentMethodId) : TemplateReferenceState.Unset,
            isCredit && template.CardId is int cardId ? lookup.CardState(cardId) : TemplateReferenceState.Unset);
        return new TransactionTemplateResponse(
            template.Id, template.Name, template.Kind, template.Amount,
            template.CategoryId, template.PaymentMethodId, template.CardId,
            template.Description, template.Notes, template.Periods,
            references, template.CreatedAt, template.UpdatedAt);
    }

    /// <summary>一次讀入三種參照的精簡資料；數量很小，讀全部比逐筆查詢簡單且一致。</summary>
    private async Task<ReferenceLookup> LoadReferencesAsync(CancellationToken cancellationToken)
    {
        var categories = await db.Categories.AsNoTracking().ToDictionaryAsync(item => item.Id, item => item.Type, cancellationToken);
        var paymentMethods = await db.PaymentMethods.AsNoTracking().ToDictionaryAsync(item => item.Id, item => item.SystemCode, cancellationToken);
        var cards = await db.CreditCards.AsNoTracking().Select(item => item.Id).ToListAsync(cancellationToken);
        return new ReferenceLookup(categories, paymentMethods, cards.ToHashSet());
    }

    /// <summary>參照存在性與相容性判斷；信用卡支付方式不適用一般收支範本。</summary>
    private sealed record ReferenceLookup(
        IReadOnlyDictionary<int, CategoryType> Categories,
        IReadOnlyDictionary<int, string?> PaymentMethods,
        IReadOnlySet<int> Cards)
    {
        public TemplateReferenceState CategoryState(int id, CategoryType expected)
            => Categories.TryGetValue(id, out var type) && type == expected ? TemplateReferenceState.Valid : TemplateReferenceState.Invalid;

        public TemplateReferenceState PaymentMethodState(int id)
            => PaymentMethods.TryGetValue(id, out var code) && code != "credit-card" ? TemplateReferenceState.Valid : TemplateReferenceState.Invalid;

        public TemplateReferenceState CardState(int id)
            => Cards.Contains(id) ? TemplateReferenceState.Valid : TemplateReferenceState.Invalid;
    }
}
