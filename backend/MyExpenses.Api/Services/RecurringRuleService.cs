using System.Net;
using Microsoft.EntityFrameworkCore;
using MyExpenses.Api.Data;
using MyExpenses.Api.Models;
using MyExpenses.Api.Models.Requests;
using MyExpenses.Api.Models.Responses;

namespace MyExpenses.Api.Services;

/// <summary>規則內容不合法時帶出欄位錯誤；鍵值與 JSON 欄位同為 camelCase。</summary>
public sealed class RecurringRuleValidationException(IDictionary<string, string[]> errors) : Exception("週期規則內容不正確")
{
    public IDictionary<string, string[]> Errors { get; } = errors;
}

/// <summary>
/// 週期規則管理與按需計算。所有讀取（待辦、續訂、年度估算）都由規則版本、暫停區間與已處理紀錄推導，
/// GET 不寫入任何資料，也不新增背景工作；停機期間的到期項目在下次讀取時自然出現。
/// </summary>
public sealed class RecurringRuleService(AppDbContext db, TimeZoneService timeZone, TimeProvider timeProvider)
{
    private const int MaxIntervalCount = RecurringScheduleCalculator.MaxIntervalCount;
    private const int MaxDescriptionLength = 500;
    private const int MaxNotesLength = 1000;

    /// <summary>列出全部規則：訂閱在前，再依描述與 ID 穩定排序。</summary>
    public async Task<IReadOnlyList<RecurringRuleResponse>> ListAsync(CancellationToken cancellationToken = default)
    {
        var rules = await LoadRulesAsync(null, cancellationToken);
        var context = await LoadContextAsync(cancellationToken);
        return rules.Select(rule => ToResponse(rule, context))
            .OrderByDescending(rule => rule.IsSubscription).ThenBy(rule => rule.Description, StringComparer.Ordinal).ThenBy(rule => rule.Id)
            .ToList();
    }

    /// <summary>讀取單一規則；不存在時回傳 null。</summary>
    public async Task<RecurringRuleResponse?> GetAsync(int id, CancellationToken cancellationToken = default)
    {
        var rule = (await LoadRulesAsync(id, cancellationToken)).SingleOrDefault();
        return rule is null ? null : ToResponse(rule, await LoadContextAsync(cancellationToken));
    }

    /// <summary>驗證並預覽新規則會立即產生的回溯待辦數量；不寫入。</summary>
    public async Task<RecurringRulePreview> PreviewAsync(RecurringRuleRequest request, CancellationToken cancellationToken = default)
    {
        var valid = Validate(request, await ReferenceLookup.LoadAsync(db, cancellationToken));
        var today = timeZone.GetLocalDate();
        var cadence = new RecurringCadence(valid.StartDate!.Value, valid.IntervalUnit!.Value, valid.IntervalCount!.Value, valid.EndDate);
        var due = RecurringScheduleCalculator.DueDates(cadence, [], null, cadence.StartDate, today).ToList();
        return new RecurringRulePreview(due.Count, due.Count > 0 ? due[0] : null, NextDueDate(cadence, [], null, today));
    }

    /// <summary>新增規則；初始版本自起日生效，回溯起日的已到期項目立即成為待辦。</summary>
    public async Task<RecurringRuleResponse> CreateAsync(RecurringRuleRequest request, CancellationToken cancellationToken = default)
    {
        var valid = Validate(request, await ReferenceLookup.LoadAsync(db, cancellationToken));
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var rule = new RecurringRule
        {
            Kind = valid.Kind!.Value,
            CategoryId = valid.CategoryId,
            PaymentMethodId = valid.PaymentMethodId,
            CardId = valid.CardId,
            Notes = valid.Notes,
            IsSubscription = valid.IsSubscription,
            StartDate = valid.StartDate!.Value,
            IntervalUnit = valid.IntervalUnit!.Value,
            IntervalCount = valid.IntervalCount!.Value,
            EndDate = valid.EndDate,
            CreatedAt = now,
            UpdatedAt = now,
            Versions = [new RecurringRuleVersion { EffectiveFrom = valid.StartDate.Value, Amount = valid.Amount!.Value, Description = valid.Description! }],
        };
        db.RecurringRules.Add(rule);
        await db.SaveChangesAsync(cancellationToken);
        return (await GetAsync(rule.Id, cancellationToken))!;
    }

    /// <summary>
    /// 修改金額與描述，隔天生效：今天及以前的到期項目沿用舊版本。同日多次修改只取代尚未生效的版本，
    /// 同一交易內先刪後增以避開生效日唯一限制，取消或失敗時連同更新時間一起回復。
    /// 已終止或已過截止日的規則不可修改。
    /// </summary>
    public async Task<RecurringRuleResponse?> ChangeAsync(int id, RecurringRuleChangeRequest request, CancellationToken cancellationToken = default)
    {
        var errors = new Dictionary<string, string[]>();
        if (request.Amount is not > 0) errors["amount"] = ["金額必須大於零"];
        var description = request.Description?.Trim() ?? string.Empty;
        if (description.Length == 0) errors["description"] = ["請填寫描述"];
        else if (description.Length > MaxDescriptionLength) errors["description"] = [$"描述最多 {MaxDescriptionLength} 字"];
        if (errors.Count > 0) throw new RecurringRuleValidationException(errors);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var rule = await db.RecurringRules.Include(item => item.Versions).SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (rule is null) return null;
        var today = timeZone.GetLocalDate();
        EnsureNotFinished(rule, today);
        db.RecurringRuleVersions.RemoveRange(rule.Versions.Where(version => version.EffectiveFrom > today));
        await db.SaveChangesAsync(cancellationToken);
        db.RecurringRuleVersions.Add(new RecurringRuleVersion { RuleId = rule.Id, EffectiveFrom = today.AddDays(1), Amount = request.Amount!.Value, Description = description });
        rule.UpdatedAt = timeProvider.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return await GetAsync(id, cancellationToken);
    }

    /// <summary>暫停：今天及以前的到期仍保留，之後不列，直到恢復。</summary>
    public async Task<RecurringRuleResponse?> PauseAsync(int id, CancellationToken cancellationToken = default)
        => await ChangeStatusAsync(id, (rule, today) =>
        {
            EnsureNotFinished(rule, today);
            if (rule.Pauses.Any(pause => pause.ResumedOn is null))
                throw Conflict("規則已暫停", "rule_paused");
            rule.Pauses.Add(new RecurringRulePause { RuleId = rule.Id, PausedOn = today });
        }, cancellationToken);

    /// <summary>恢復：從隔天起依原錨點繼續，暫停期間的日期不補列。</summary>
    public async Task<RecurringRuleResponse?> ResumeAsync(int id, CancellationToken cancellationToken = default)
        => await ChangeStatusAsync(id, (rule, today) =>
        {
            EnsureNotFinished(rule, today);
            var open = rule.Pauses.SingleOrDefault(pause => pause.ResumedOn is null)
                ?? throw Conflict("規則未暫停", "rule_not_paused");
            open.ResumedOn = today;
        }, cancellationToken);

    /// <summary>終止：今天仍到期，之後不再產生；終止不可恢復，需要時另建新規則。</summary>
    public async Task<RecurringRuleResponse?> TerminateAsync(int id, CancellationToken cancellationToken = default)
        => await ChangeStatusAsync(id, (rule, today) =>
        {
            if (rule.TerminatedOn is not null) throw Conflict("規則已終止", "rule_terminated");
            rule.TerminatedOn = today;
        }, cancellationToken);

    /// <summary>列出所有規則截至今天仍未處理的期別，依到期日與規則 ID 穩定分頁；Total 為完整筆數。</summary>
    public async Task<RecurringPendingPage> ListPendingAsync(int? page, int? pageSize, CancellationToken cancellationToken = default)
    {
        var context = await LoadContextAsync(cancellationToken);
        var all = (await LoadRulesAsync(null, cancellationToken))
            .SelectMany(rule => PendingDates(rule, context).Select(date => (rule, date)))
            .OrderBy(item => item.date).ThenBy(item => item.rule.Id)
            .ToList();
        var p = PaginationPolicy.NormalizePage(page);
        var size = PaginationPolicy.NormalizePageSize(pageSize);
        var items = all.Skip((p - 1) * size).Take(size).Select(item => ToPendingItem(item.rule, item.date, context.References)).ToList();
        return new RecurringPendingPage(items, all.Count, p, size);
    }

    /// <summary>讀取單一待辦；不是有效到期日、尚未到期或已處理時回傳 null。</summary>
    public async Task<RecurringPendingItem?> GetPendingAsync(int ruleId, DateOnly dueDate, CancellationToken cancellationToken = default)
    {
        var rule = (await LoadRulesAsync(ruleId, cancellationToken)).SingleOrDefault();
        if (rule is null) return null;
        var context = await LoadContextAsync(cancellationToken);
        return PendingDates(rule, context).Contains(dueDate) ? ToPendingItem(rule, dueDate, context.References) : null;
    }

    /// <summary>處理紀錄分頁，最新到期日在前；來源已刪除者標示不可用，但該期不會重新成為待辦。</summary>
    public async Task<RecurringHistoryPage> ListHistoryAsync(int? page, int? pageSize, CancellationToken cancellationToken = default)
    {
        var p = PaginationPolicy.NormalizePage(page);
        var size = PaginationPolicy.NormalizePageSize(pageSize);
        var query = db.RecurringOccurrences.AsNoTracking();
        var total = await query.CountAsync(cancellationToken);
        var occurrences = await query.OrderByDescending(item => item.DueDate).ThenByDescending(item => item.RuleId)
            .Skip((p - 1) * size).Take(size).ToListAsync(cancellationToken);
        var ruleIds = occurrences.Select(item => item.RuleId).Distinct().ToList();
        var versions = await db.RecurringRuleVersions.AsNoTracking().Where(item => ruleIds.Contains(item.RuleId)).ToListAsync(cancellationToken);
        var transactionIds = occurrences.Where(item => item.TransactionId is not null).Select(item => item.TransactionId!.Value).ToList();
        var installmentIds = occurrences.Where(item => item.InstallmentId is not null).Select(item => item.InstallmentId!.Value).ToList();
        var liveTransactions = (await db.Transactions.Where(item => transactionIds.Contains(item.Id)).Select(item => item.Id).ToListAsync(cancellationToken)).ToHashSet();
        var liveInstallments = (await db.Installments.Where(item => installmentIds.Contains(item.Id)).Select(item => item.Id).ToListAsync(cancellationToken)).ToHashSet();
        var items = occurrences.Select(item => new RecurringHistoryItem(
            item.RuleId, item.DueDate, item.Status, item.ProcessedAtUtc,
            VersionFor(versions.Where(version => version.RuleId == item.RuleId), item.DueDate).Description,
            item.TransactionId, item.InstallmentId,
            item.TransactionId is int transactionId ? liveTransactions.Contains(transactionId)
                : item.InstallmentId is int installmentId && liveInstallments.Contains(installmentId))).ToList();
        return new RecurringHistoryPage(items, total, p, size);
    }

    /// <summary>以規則截至今天的有效到期日扣除已處理期別。</summary>
    private static IEnumerable<DateOnly> PendingDates(RecurringRule rule, RuleContext context)
        => RecurringScheduleCalculator.DueDates(Cadence(rule), Pauses(rule), rule.TerminatedOn, rule.StartDate, context.Today)
            .Where(date => !context.Processed.Contains((rule.Id, date)));

    /// <summary>以到期日生效的版本組成待辦內容；參照狀態依目前資料判定。</summary>
    private static RecurringPendingItem ToPendingItem(RecurringRule rule, DateOnly dueDate, ReferenceLookup references)
    {
        var version = VersionFor(rule.Versions, dueDate);
        return new RecurringPendingItem(rule.Id, dueDate, rule.Kind, rule.IsSubscription, version.Amount, version.Description,
            rule.CategoryId, rule.PaymentMethodId, rule.CardId, rule.Notes, References(rule, references));
    }

    /// <summary>組出規則回應，含目前版本、待生效版本、待辦筆數、下一次日期與本曆年估算。</summary>
    private RecurringRuleResponse ToResponse(RecurringRule rule, RuleContext context)
    {
        var today = context.Today;
        var current = VersionFor(rule.Versions, today < rule.StartDate ? rule.StartDate : today);
        var scheduled = rule.Versions.Where(version => version.EffectiveFrom > today && version.EffectiveFrom > rule.StartDate)
            .OrderBy(version => version.EffectiveFrom).FirstOrDefault();
        var status = rule.TerminatedOn is not null ? RecurringRuleStatus.Terminated
            : rule.EndDate < today ? RecurringRuleStatus.Ended
            : rule.Pauses.Any(pause => pause.ResumedOn is null) ? RecurringRuleStatus.Paused
            : RecurringRuleStatus.Active;
        return new RecurringRuleResponse(
            rule.Id, rule.Kind, rule.CategoryId, rule.PaymentMethodId, rule.CardId, rule.Notes, rule.IsSubscription,
            rule.StartDate, rule.IntervalUnit, rule.IntervalCount, rule.EndDate, rule.TerminatedOn, status,
            current.Amount, current.Description,
            scheduled is null ? null : new RecurringRuleVersionResponse(scheduled.EffectiveFrom, scheduled.Amount, scheduled.Description),
            References(rule, context.References),
            PendingDates(rule, context).Count(),
            NextDueDate(Cadence(rule), Pauses(rule), rule.TerminatedOn, today),
            AnnualEstimate(rule, context),
            rule.CreatedAt, rule.UpdatedAt);
    }

    /// <summary>
    /// 本曆年計畫值：假設目前狀態延續（暫停中則之後不再列），逐期以該日生效版本的金額加總，排除已略過；
    /// 實際值另計已確認且來源仍存在的入帳金額，依實際入帳日期歸年，當期實付差額不回寫規則。
    /// </summary>
    private static RecurringAnnualEstimate AnnualEstimate(RecurringRule rule, RuleContext context)
    {
        var year = context.Today.Year;
        var planned = RecurringScheduleCalculator.DueDates(Cadence(rule), Pauses(rule), rule.TerminatedOn, new DateOnly(year, 1, 1), new DateOnly(year, 12, 31))
            .Where(date => !context.Skipped.Contains((rule.Id, date)))
            .Select(date => VersionFor(rule.Versions, date).Amount)
            .ToList();
        var basis = planned.GroupBy(amount => amount).Select(group => new RecurringEstimateBasis(group.Key, group.Count())).ToList();
        var actual = context.Actuals.Where(item => item.RuleId == rule.Id && item.Date.Year == year).ToList();
        return new RecurringAnnualEstimate(year, planned.Sum(), planned.Count, basis, actual.Sum(item => item.Amount), actual.Count);
    }

    /// <summary>今天之後第一個有效日期；暫停中、已終止或已過截止日則為 null。</summary>
    private static DateOnly? NextDueDate(RecurringCadence cadence, IReadOnlyList<RecurringPause> pauses, DateOnly? terminatedOn, DateOnly today)
    {
        if (today == DateOnly.MaxValue || terminatedOn is not null || pauses.Any(pause => pause.ResumedOn is null))
            return null;
        foreach (var date in RecurringScheduleCalculator.DueDates(cadence, pauses, terminatedOn, today.AddDays(1), DateOnly.MaxValue))
            return date;
        return null;
    }

    /// <summary>到期日生效的版本：生效日不晚於該日者取最新；起日前一律用最早版本。</summary>
    private static RecurringRuleVersion VersionFor(IEnumerable<RecurringRuleVersion> versions, DateOnly date)
    {
        var ordered = versions.OrderBy(version => version.EffectiveFrom).ToList();
        return ordered.LastOrDefault(version => version.EffectiveFrom <= date) ?? ordered[0];
    }

    private static RecurringCadence Cadence(RecurringRule rule) => new(rule.StartDate, rule.IntervalUnit, rule.IntervalCount, rule.EndDate);

    private static List<RecurringPause> Pauses(RecurringRule rule) => rule.Pauses.Select(pause => new RecurringPause(pause.PausedOn, pause.ResumedOn)).ToList();

    /// <summary>規則參照的目前狀態；不適用於該類型的參照固定為 Unset。</summary>
    private static TransactionTemplateReferences References(RecurringRule rule, ReferenceLookup lookup)
    {
        var isCard = rule.Kind == RecurringRuleKind.CreditCard;
        var categoryType = rule.Kind == RecurringRuleKind.Income ? CategoryType.Income : CategoryType.Expense;
        return new TransactionTemplateReferences(
            rule.CategoryId is int categoryId ? lookup.CategoryState(categoryId, categoryType) : TemplateReferenceState.Unset,
            !isCard && rule.PaymentMethodId is int paymentMethodId ? lookup.PaymentMethodState(paymentMethodId) : TemplateReferenceState.Unset,
            isCard && rule.CardId is int cardId ? lookup.CardState(cardId) : TemplateReferenceState.Unset);
    }

    /// <summary>以白名單驗證新規則；一般收支與刷卡欄位互斥，指定的參照必須存在且相容。</summary>
    private static RecurringRuleRequest Validate(RecurringRuleRequest request, ReferenceLookup lookup)
    {
        var errors = new Dictionary<string, string[]>();
        void Fail(string field, string message) => errors[field] = [message];

        if (request.Amount is not > 0) Fail("amount", "金額必須大於零");
        var description = request.Description?.Trim() ?? string.Empty;
        if (description.Length == 0) Fail("description", "請填寫描述");
        else if (description.Length > MaxDescriptionLength) Fail("description", $"描述最多 {MaxDescriptionLength} 字");
        var notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim();
        if (notes?.Length > MaxNotesLength) Fail("notes", $"備註最多 {MaxNotesLength} 字");
        if (request.StartDate is null) Fail("startDate", "請選擇起始日");
        if (request.IntervalUnit is null || !Enum.IsDefined(request.IntervalUnit.Value)) Fail("intervalUnit", "請選擇以週或以月計算");
        if (request.IntervalCount is not (>= 1 and <= MaxIntervalCount)) Fail("intervalCount", $"間隔必須為 1 至 {MaxIntervalCount}");
        if (request.EndDate is not null && request.StartDate is not null && request.EndDate < request.StartDate) Fail("endDate", "截止日不可早於起始日");

        switch (request.Kind)
        {
            case RecurringRuleKind.Income or RecurringRuleKind.Expense:
                if (request.CardId is not null) Fail("cardId", "一般收支不可指定信用卡");
                if (request.IsSubscription && request.Kind == RecurringRuleKind.Income) Fail("isSubscription", "收入不可標記為訂閱");
                var categoryType = request.Kind == RecurringRuleKind.Income ? CategoryType.Income : CategoryType.Expense;
                if (request.CategoryId is not int categoryId) Fail("categoryId", "請選擇類別");
                else if (lookup.CategoryState(categoryId, categoryType) != TemplateReferenceState.Valid) Fail("categoryId", "類別不存在或與收支類型不符");
                if (request.PaymentMethodId is int paymentMethodId && lookup.PaymentMethodState(paymentMethodId) != TemplateReferenceState.Valid)
                    Fail("paymentMethodId", "支付方式不存在或不可用於一般收支");
                break;
            case RecurringRuleKind.CreditCard:
                if (request.PaymentMethodId is not null) Fail("paymentMethodId", "刷卡不可指定支付方式");
                if (notes is not null) Fail("notes", "刷卡不可填寫備註");
                if (request.CategoryId is int creditCategoryId && lookup.CategoryState(creditCategoryId, CategoryType.Expense) != TemplateReferenceState.Valid)
                    Fail("categoryId", "刷卡只能使用存在的支出類別");
                if (request.CardId is not int cardId) Fail("cardId", "請選擇信用卡");
                else if (lookup.CardState(cardId) != TemplateReferenceState.Valid) Fail("cardId", "信用卡不存在");
                break;
            default:
                Fail("kind", "請選擇一般收入、一般支出或刷卡");
                break;
        }

        if (errors.Count > 0) throw new RecurringRuleValidationException(errors);
        return request with { Description = description, Notes = notes };
    }

    /// <summary>已終止或已過截止日的規則不再接受修改、暫停或恢復。</summary>
    private static void EnsureNotFinished(RecurringRule rule, DateOnly today)
    {
        if (rule.TerminatedOn is not null) throw Conflict("規則已終止，請另建新規則", "rule_terminated");
        if (rule.EndDate < today) throw Conflict("規則已過截止日", "rule_ended");
    }

    /// <summary>以今天為準套用狀態變更並保存；不存在時回傳 null。</summary>
    private async Task<RecurringRuleResponse?> ChangeStatusAsync(int id, Action<RecurringRule, DateOnly> change, CancellationToken cancellationToken)
    {
        var rule = await db.RecurringRules.Include(item => item.Pauses).SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (rule is null) return null;
        change(rule, timeZone.GetLocalDate());
        rule.UpdatedAt = timeProvider.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(cancellationToken);
        return await GetAsync(id, cancellationToken);
    }

    /// <summary>讀入規則與其版本、暫停區間；id 為 null 時讀全部。</summary>
    private async Task<List<RecurringRule>> LoadRulesAsync(int? id, CancellationToken cancellationToken)
        => await db.RecurringRules.AsNoTracking().AsSplitQuery()
            .Include(item => item.Versions).Include(item => item.Pauses)
            .Where(item => id == null || item.Id == id)
            .OrderBy(item => item.Id)
            .ToListAsync(cancellationToken);

    /// <summary>一次讀入今天、已處理期別、參照與本年實際入帳，讓列表計算不逐筆查詢。</summary>
    private async Task<RuleContext> LoadContextAsync(CancellationToken cancellationToken)
    {
        var today = timeZone.GetLocalDate();
        var occurrences = await db.RecurringOccurrences.AsNoTracking()
            .Select(item => new { item.RuleId, item.DueDate, item.Status, item.TransactionId, item.InstallmentId })
            .ToListAsync(cancellationToken);
        var transactionIds = occurrences.Where(item => item.TransactionId is not null).Select(item => item.TransactionId!.Value).ToList();
        var installmentIds = occurrences.Where(item => item.InstallmentId is not null).Select(item => item.InstallmentId!.Value).ToList();
        var transactions = await db.Transactions.Where(item => transactionIds.Contains(item.Id))
            .Select(item => new { item.Id, item.Amount, item.Date }).ToDictionaryAsync(item => item.Id, cancellationToken);
        var installments = await db.Installments.Where(item => installmentIds.Contains(item.Id))
            .Select(item => new { item.Id, item.TotalAmount, item.PurchaseDate }).ToDictionaryAsync(item => item.Id, cancellationToken);
        var actuals = occurrences.Where(item => item.Status == RecurringOccurrenceStatus.Confirmed).SelectMany(item =>
            item.TransactionId is int transactionId && transactions.TryGetValue(transactionId, out var transaction)
                ? [new ActualEntry(item.RuleId, transaction.Amount, transaction.Date)]
                : item.InstallmentId is int installmentId && installments.TryGetValue(installmentId, out var installment)
                    ? [new ActualEntry(item.RuleId, installment.TotalAmount, installment.PurchaseDate)]
                    : Array.Empty<ActualEntry>()).ToList();
        return new RuleContext(
            today,
            occurrences.Select(item => (item.RuleId, item.DueDate)).ToHashSet(),
            occurrences.Where(item => item.Status == RecurringOccurrenceStatus.Skipped).Select(item => (item.RuleId, item.DueDate)).ToHashSet(),
            actuals,
            await ReferenceLookup.LoadAsync(db, cancellationToken));
    }

    /// <summary>建立帶機器可讀代碼的狀態衝突。</summary>
    private static FinancialCommandException Conflict(string detail, string code)
        => new((int)HttpStatusCode.Conflict, "Recurring rule conflict", detail, code);

    private sealed record ActualEntry(int RuleId, decimal Amount, DateOnly Date);

    private sealed record RuleContext(
        DateOnly Today,
        IReadOnlySet<(int RuleId, DateOnly DueDate)> Processed,
        IReadOnlySet<(int RuleId, DateOnly DueDate)> Skipped,
        IReadOnlyList<ActualEntry> Actuals,
        ReferenceLookup References);
}
