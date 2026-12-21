using Microsoft.EntityFrameworkCore;
using MyExpenses.Api.Data;
using MyExpenses.Api.Models;
using MyExpenses.Api.Models.Responses;

namespace MyExpenses.Api.Services;

/// <summary>
/// 範本與週期規則共用的參照判斷：保存裸 ID、不設外鍵，讀取時依目前資料判定有效或失效。
/// 三張參照表皆為 AUTOINCREMENT 且新增時忽略請求 ID，刪除後的 ID 不會重新指向新資料。
/// 信用卡支付方式不適用一般收支。
/// </summary>
public sealed record ReferenceLookup(
    IReadOnlyDictionary<int, CategoryType> Categories,
    IReadOnlyDictionary<int, string?> PaymentMethods,
    IReadOnlySet<int> Cards)
{
    /// <summary>一次讀入三種參照的精簡資料；數量很小，讀全部比逐筆查詢簡單且一致。</summary>
    public static async Task<ReferenceLookup> LoadAsync(AppDbContext db, CancellationToken cancellationToken)
    {
        var categories = await db.Categories.AsNoTracking().ToDictionaryAsync(item => item.Id, item => item.Type, cancellationToken);
        var paymentMethods = await db.PaymentMethods.AsNoTracking().ToDictionaryAsync(item => item.Id, item => item.SystemCode, cancellationToken);
        var cards = await db.CreditCards.AsNoTracking().Select(item => item.Id).ToListAsync(cancellationToken);
        return new ReferenceLookup(categories, paymentMethods, cards.ToHashSet());
    }

    public TemplateReferenceState CategoryState(int id, CategoryType expected)
        => Categories.TryGetValue(id, out var type) && type == expected ? TemplateReferenceState.Valid : TemplateReferenceState.Invalid;

    public TemplateReferenceState PaymentMethodState(int id)
        => PaymentMethods.TryGetValue(id, out var code) && code != "credit-card" ? TemplateReferenceState.Valid : TemplateReferenceState.Invalid;

    public TemplateReferenceState CardState(int id)
        => Cards.Contains(id) ? TemplateReferenceState.Valid : TemplateReferenceState.Invalid;
}
