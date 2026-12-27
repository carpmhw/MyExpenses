using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MyExpenses.Api.Data;
using MyExpenses.Api.Models;
using MyExpenses.Api.Models.Requests;
using MyExpenses.Api.Models.Responses;

namespace MyExpenses.Api.Services;

/// <summary>
/// 在單一 SQLite 寫入交易內維護提款與網路匯款、帳戶原幣餘額、期款付款狀態及建立回執的一致性。
/// </summary>
public sealed class WithdrawalCommandService
{
    public const string CreateOperation = "withdrawal.create";
    private readonly AppDbContext _db;

    /// <summary>建立提款命令服務。</summary>
    public WithdrawalCommandService(AppDbContext db)
    {
        _db = db;
    }

    /// <summary>
    /// 建立 ATM 提款或網路匯款；匯款期款清單為空時只記錄實付扣款，不結清任何期款。順序固定為解析回執回放、再驗證現況，
    /// 讓遺失回應的重試不會因期款已結清或餘額變動而被誤判失敗或重複扣款。
    /// </summary>
    public async Task<WithdrawalCommandResult> CreateAsync(
        CreateWithdrawalRequest request,
        string? idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        if (request is null)
            throw ValidationError("提款資料不可為空");
        if (string.IsNullOrWhiteSpace(idempotencyKey))
            throw ValidationError("新增提款與轉帳需要 Idempotency-Key", "idempotency_key_required");
        if (!Guid.TryParse(idempotencyKey, out var parsedKey))
            throw ValidationError("Idempotency-Key 必須為有效 UUID");
        var key = parsedKey.ToString("D");

        var kind = ValidateCreateEnvelope(request);
        var selectedIds = kind == WithdrawalKind.CardTransfer
            ? request.InstallmentPaymentIds!.Order().ToArray()
            : [];
        var hash = IdempotencyRequestHasher.Compute(new
        {
            kind = kind.ToString(),
            amount = request.Amount,
            date = request.Date!.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            bankAccountId = request.BankAccountId!.Value,
            description = NormalizeDescription(request.Description),
            cardId = kind == WithdrawalKind.CardTransfer ? request.CardId : null,
            dueMonth = kind == WithdrawalKind.CardTransfer ? request.DueMonth : null,
            installmentPaymentIds = kind == WithdrawalKind.CardTransfer ? selectedIds : null,
            expectedSelectedTotal = kind == WithdrawalKind.CardTransfer ? request.ExpectedSelectedTotal : null,
            confirmedDifference = request.ConfirmedDifference,
            confirmedResultingBalance = request.ConfirmedResultingBalance,
        });

        var existing = await FindReceiptAsync(key, hash, cancellationToken);
        if (existing is not null)
            return new WithdrawalCommandResult(await LoadReceiptResultAsync(existing, cancellationToken), true);

        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            existing = await FindReceiptAsync(key, hash, cancellationToken);
            if (existing is not null)
            {
                await transaction.CommitAsync(cancellationToken);
                return new WithdrawalCommandResult(await LoadReceiptResultAsync(existing, cancellationToken), true);
            }

            var account = await _db.BankAccounts.FirstOrDefaultAsync(
                item => item.Id == request.BankAccountId!.Value,
                cancellationToken)
                ?? throw NotFoundError("銀行帳戶不存在");
            var currencyCode = CurrencyPolicy.NormalizeOrDefault(account.CurrencyCode);

            var withdrawal = new Withdrawal
            {
                Kind = kind,
                Amount = request.Amount,
                Date = request.Date!.Value,
                Description = NormalizeDescription(request.Description),
                BankAccountId = account.Id,
                BalanceApplied = true,
                AppliedCurrencyCode = currencyCode,
            };

            decimal? difference = null;
            List<InstallmentPayment> selectedPayments = [];
            if (kind == WithdrawalKind.CardTransfer)
            {
                if (currencyCode != CurrencyPolicy.BaseCurrencyCode)
                    throw SemanticError("信用卡繳款僅支援 TWD 帳戶，請改選 TWD 帳戶", "currency_not_supported");
                if (!await _db.CreditCards.AnyAsync(card => card.Id == request.CardId!.Value, cancellationToken))
                    throw NotFoundError("信用卡不存在");

                withdrawal.CardId = request.CardId;
                withdrawal.DueMonth = request.DueMonth;
                // 空清單代表明確不關聯期款：合計與差額留 null，避免以零作比較基準而誤報多繳。
                if (selectedIds.Length > 0)
                {
                    selectedPayments = await LoadSelectableSelectionAsync(
                        request.CardId!.Value,
                        request.DueMonth!,
                        selectedIds,
                        cancellationToken);
                    var selectedTotal = selectedPayments.Sum(payment => payment.Amount);
                    if (selectedTotal != request.ExpectedSelectedTotal!.Value)
                    {
                        throw ConflictError(
                            "勾選期款金額已變更，請重新核對",
                            "selection_changed",
                            new Dictionary<string, object?> { ["selectedTotal"] = selectedTotal });
                    }

                    difference = request.Amount - selectedTotal;
                    withdrawal.SelectedTotal = selectedTotal;
                    withdrawal.Difference = difference;
                }
            }

            var resultingBalance = account.Balance - request.Amount;
            EnsureConfirmed(
                account.Balance,
                request.Amount,
                resultingBalance,
                currencyCode,
                request.ConfirmedResultingBalance,
                withdrawal.SelectedTotal,
                difference,
                request.ConfirmedDifference);

            account.Balance = resultingBalance;
            account.UpdatedAt = DateTime.UtcNow;
            _db.Withdrawals.Add(withdrawal);
            foreach (var payment in selectedPayments)
            {
                InstallmentPaymentMarker.SetPaidState(payment, true, withdrawal.Date);
                withdrawal.Payments.Add(new WithdrawalPayment
                {
                    InstallmentPaymentId = payment.Id,
                    Amount = payment.Amount,
                });
            }
            await _db.SaveChangesAsync(cancellationToken);

            _db.IdempotencyRecords.Add(new IdempotencyRecord
            {
                Key = key,
                Operation = CreateOperation,
                RequestHash = hash,
                WithdrawalId = withdrawal.Id,
                CreatedAt = DateTime.UtcNow,
            });
            await _db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new WithdrawalCommandResult(await LoadResponseAsync(withdrawal.Id, cancellationToken), false);
        }
        catch (DbUpdateException)
        {
            await transaction.RollbackAsync(cancellationToken);
            _db.ChangeTracker.Clear();
            existing = await FindReceiptAsync(key, hash, cancellationToken);
            if (existing is not null)
                return new WithdrawalCommandResult(await LoadReceiptResultAsync(existing, cancellationToken), true);

            throw ConflictError("所選期款已被其他操作變更，請重新核對", "selection_changed");
        }
    }

    /// <summary>
    /// 修改提款。同步 ATM 依差額或換帳戶調整餘額；未同步歷史 ATM 只改紀錄；網路匯款僅可改說明。
    /// 相同目標值重送時差額為零，因此不會重複扣款。
    /// </summary>
    public async Task<WithdrawalResponse> UpdateAsync(
        int id,
        UpdateWithdrawalRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request is null)
            throw ValidationError("提款資料不可為空");
        if (request.Kind.HasValue && !Enum.IsDefined(request.Kind.Value))
            throw ValidationError("提款類型無效");

        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var withdrawal = await _db.Withdrawals.FirstOrDefaultAsync(item => item.Id == id, cancellationToken)
                ?? throw NotFoundError("提款紀錄不存在");
            if (request.Kind.HasValue && request.Kind.Value != withdrawal.Kind)
                throw ConflictError("提款類型不可轉換", "kind_locked");

            if (withdrawal.Kind == WithdrawalKind.CardTransfer)
            {
                // 匯款金額、日期、帳戶與期款共同決定已結清範圍，只允許修改說明以免帳務與期款脫鉤。
                // 期款清單只要出現就拒絕，不比對內容，避免呼叫端誤以為關聯已更新。
                if (request.InstallmentPaymentIds.ValueKind != JsonValueKind.Undefined
                    || request.Amount != withdrawal.Amount
                    || request.Date.HasValue && request.Date.Value != withdrawal.Date
                    || request.BankAccountId.HasValue && request.BankAccountId.Value != withdrawal.BankAccountId
                    || request.CardId.HasValue && request.CardId.Value != withdrawal.CardId
                    || request.DueMonth is not null && request.DueMonth != withdrawal.DueMonth)
                {
                    throw ConflictError("網路匯款只可修改說明，如需更正請刪除後重新登記", "transfer_locked");
                }

                withdrawal.Description = NormalizeDescription(request.Description);
                await _db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return await LoadResponseAsync(id, cancellationToken);
            }

            ValidateAtmFields(request.Amount, request.Date, request.BankAccountId);
            var targetAccount = await _db.BankAccounts.FirstOrDefaultAsync(
                item => item.Id == request.BankAccountId!.Value,
                cancellationToken)
                ?? throw NotFoundError("銀行帳戶不存在");

            if (withdrawal.BalanceApplied)
            {
                var sourceAccount = await _db.BankAccounts.FirstAsync(
                    item => item.Id == withdrawal.BankAccountId,
                    cancellationToken);
                var now = DateTime.UtcNow;
                if (sourceAccount.Id == targetAccount.Id)
                {
                    var delta = request.Amount - withdrawal.Amount;
                    if (delta != 0)
                    {
                        EnsureSameCurrency(sourceAccount, withdrawal);
                        var resultingBalance = sourceAccount.Balance - delta;
                        if (delta > 0)
                        {
                            EnsureConfirmed(
                                sourceAccount.Balance,
                                delta,
                                resultingBalance,
                                withdrawal.AppliedCurrencyCode!,
                                request.ConfirmedResultingBalance,
                                null,
                                null,
                                null);
                        }

                        sourceAccount.Balance = resultingBalance;
                        sourceAccount.UpdatedAt = now;
                    }
                }
                else
                {
                    EnsureSameCurrency(sourceAccount, withdrawal);
                    var targetCurrency = CurrencyPolicy.NormalizeOrDefault(targetAccount.CurrencyCode);
                    var resultingBalance = targetAccount.Balance - request.Amount;
                    EnsureConfirmed(
                        targetAccount.Balance,
                        request.Amount,
                        resultingBalance,
                        targetCurrency,
                        request.ConfirmedResultingBalance,
                        null,
                        null,
                        null);

                    sourceAccount.Balance += withdrawal.Amount;
                    sourceAccount.UpdatedAt = now;
                    targetAccount.Balance = resultingBalance;
                    targetAccount.UpdatedAt = now;
                    withdrawal.AppliedCurrencyCode = targetCurrency;
                }
            }

            withdrawal.Amount = request.Amount;
            withdrawal.Date = request.Date!.Value;
            withdrawal.BankAccountId = targetAccount.Id;
            withdrawal.Description = NormalizeDescription(request.Description);
            await _db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return await LoadResponseAsync(id, cancellationToken);
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            _db.ChangeTracker.Clear();
            throw;
        }
    }

    /// <summary>
    /// 刪除提款：同步紀錄加回實付金額，匯款另將原關聯期款恢復未繳並解除關聯；
    /// 不以舊餘額覆寫，因此其後的其他異動不受影響。
    /// </summary>
    public async Task DeleteAsync(int id, CancellationToken cancellationToken = default)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var withdrawal = await _db.Withdrawals
                .Include(item => item.Payments)
                .ThenInclude(link => link.InstallmentPayment)
                .FirstOrDefaultAsync(item => item.Id == id, cancellationToken)
                ?? throw NotFoundError("提款紀錄不存在");

            if (withdrawal.BalanceApplied)
            {
                var account = await _db.BankAccounts.FirstAsync(
                    item => item.Id == withdrawal.BankAccountId,
                    cancellationToken);
                EnsureSameCurrency(account, withdrawal);
                account.Balance += withdrawal.Amount;
                account.UpdatedAt = DateTime.UtcNow;
            }

            foreach (var link in withdrawal.Payments.ToList())
            {
                InstallmentPaymentMarker.SetPaidState(link.InstallmentPayment, false, null);
                _db.WithdrawalPayments.Remove(link);
            }
            await _db.SaveChangesAsync(cancellationToken);

            _db.Withdrawals.Remove(withdrawal);
            await _db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            _db.ChangeTracker.Clear();
            throw;
        }
    }

    /// <summary>載入單筆提款並映射為無循環回應。</summary>
    public async Task<WithdrawalResponse?> FindAsync(int id, CancellationToken cancellationToken = default)
    {
        var withdrawal = await WithDetails(_db.Withdrawals.AsNoTracking())
            .FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        return withdrawal is null ? null : ToResponse(withdrawal);
    }

    /// <summary>套用回應所需的帳戶、卡片與期款明細導覽。</summary>
    public static IQueryable<Withdrawal> WithDetails(IQueryable<Withdrawal> query)
        => query
            .Include(item => item.BankAccount)
            .Include(item => item.Card)
            .Include(item => item.Payments)
            .ThenInclude(link => link.InstallmentPayment)
            .ThenInclude(payment => payment.Installment);

    /// <summary>將已載入明細的提款映射為 API 回應，期款依截止日與期別排序。</summary>
    public static WithdrawalResponse ToResponse(Withdrawal withdrawal)
        => new(
            withdrawal.Id,
            withdrawal.Kind,
            withdrawal.Amount,
            withdrawal.Date,
            withdrawal.Description,
            withdrawal.BankAccountId,
            new WithdrawalBankAccountResponse(
                withdrawal.BankAccount.Id,
                withdrawal.BankAccount.BankName,
                withdrawal.BankAccount.AccountNumber,
                CurrencyPolicy.NormalizeOrDefault(withdrawal.BankAccount.CurrencyCode),
                withdrawal.BankAccount.Balance,
                withdrawal.BankAccount.UpdatedAt),
            withdrawal.BalanceApplied,
            withdrawal.AppliedCurrencyCode,
            withdrawal.CardId,
            withdrawal.Card is null
                ? null
                : new WithdrawalCardResponse(withdrawal.Card.Id, withdrawal.Card.BankName, withdrawal.Card.LastFourDigits),
            withdrawal.DueMonth,
            withdrawal.SelectedTotal,
            withdrawal.Difference,
            withdrawal.Payments
                .OrderBy(link => link.InstallmentPayment.DueDate)
                .ThenBy(link => link.InstallmentPayment.InstallmentId)
                .ThenBy(link => link.InstallmentPayment.Period)
                .Select(link => new WithdrawalPaymentResponse(
                    link.InstallmentPaymentId,
                    link.InstallmentPayment.InstallmentId,
                    link.InstallmentPayment.Period,
                    link.InstallmentPayment.Installment.Periods,
                    link.Amount,
                    link.InstallmentPayment.DueDate,
                    link.InstallmentPayment.Installment.Description))
                .ToList());

    /// <summary>驗證建立命令的必要欄位，回傳已確定的類型；只檢查格式，不讀取資料庫現況。</summary>
    private static WithdrawalKind ValidateCreateEnvelope(CreateWithdrawalRequest request)
    {
        if (!request.Kind.HasValue || !Enum.IsDefined(request.Kind.Value))
            throw ValidationError("請選擇提款類型");
        ValidateAtmFields(request.Amount, request.Date, request.BankAccountId);
        if (request.ConfirmedResultingBalance is >= 0)
            throw ValidationError("只有負餘額需要確認");

        if (request.Kind.Value == WithdrawalKind.Atm)
        {
            if (request.CardId.HasValue || request.DueMonth is not null || request.InstallmentPaymentIds is not null
                || request.ExpectedSelectedTotal.HasValue || request.ConfirmedDifference.HasValue)
            {
                throw ValidationError("ATM 提款不可指定信用卡或期款");
            }
            return WithdrawalKind.Atm;
        }

        if (!request.CardId.HasValue || request.CardId.Value <= 0)
            throw ValidationError("請選擇信用卡");
        if (request.DueMonth is null || !TryParseDueMonth(request.DueMonth, out _))
            throw ValidationError("截止月份格式必須為 yyyy-MM");
        // 只有明確的空陣列才代表不關聯期款；漏傳或 null 一律拒絕，避免用戶端缺欄位時誤扣款。
        if (request.InstallmentPaymentIds is null)
            throw ValidationError("缺少期款清單，請重新核對；不關聯期款時須明確送出空清單");
        if (request.InstallmentPaymentIds.Count == 0)
        {
            if (request.ExpectedSelectedTotal.HasValue || request.ConfirmedDifference.HasValue)
                throw ValidationError("未關聯期款時不可指定勾選合計或差額，請重新核對");
            return WithdrawalKind.CardTransfer;
        }
        if (request.InstallmentPaymentIds.Distinct().Count() != request.InstallmentPaymentIds.Count)
            throw ValidationError("勾選期款不可重複");
        if (!request.ExpectedSelectedTotal.HasValue)
            throw ValidationError("缺少勾選合計，請重新核對");
        return WithdrawalKind.CardTransfer;
    }

    /// <summary>驗證金額、日期與帳戶等 ATM 與匯款共用欄位。</summary>
    private static void ValidateAtmFields(decimal amount, DateOnly? date, int? bankAccountId)
    {
        if (amount <= 0)
            throw ValidationError("金額必須大於零");
        if (decimal.Round(amount, 2) != amount)
            throw ValidationError("金額最多兩位小數");
        if (!date.HasValue)
            throw ValidationError("請選擇日期");
        if (!bankAccountId.HasValue || bankAccountId.Value <= 0)
            throw ValidationError("請選擇銀行帳戶");
    }

    /// <summary>
    /// 重讀所選期款並驗證全部存在、屬同卡同截止月、未繳且未被其他匯款關聯；任何一筆不符即整筆拒絕。
    /// </summary>
    private async Task<List<InstallmentPayment>> LoadSelectableSelectionAsync(
        int cardId,
        string dueMonth,
        IReadOnlyCollection<int> paymentIds,
        CancellationToken cancellationToken)
    {
        TryParseDueMonth(dueMonth, out var monthStart);
        var monthEnd = monthStart.AddMonths(1).AddDays(-1);
        var payments = await _db.InstallmentPayments
            .Include(payment => payment.Installment)
            .Include(payment => payment.WithdrawalLink)
            .Where(payment => paymentIds.Contains(payment.Id))
            .ToListAsync(cancellationToken);

        if (payments.Count != paymentIds.Count)
            throw ConflictError("部分期款已不存在，請重新核對", "selection_changed");
        if (payments.Any(payment => payment.Installment.CardId != cardId
                || !payment.DueDate.HasValue
                || payment.DueDate.Value < monthStart
                || payment.DueDate.Value > monthEnd))
        {
            throw SemanticError("勾選期款必須屬於同一張信用卡及同一截止月份", "selection_mismatch");
        }
        if (payments.Any(payment => payment.IsPaid || payment.WithdrawalLink is not null))
            throw ConflictError("部分期款已繳，請重新核對", "selection_changed");

        return payments;
    }

    /// <summary>
    /// 非零差額或扣款後負餘額未經使用者以相同數值確認時，回傳兩項影響供一次揭露，且不寫入任何資料。
    /// </summary>
    private static void EnsureConfirmed(
        decimal currentBalance,
        decimal deduction,
        decimal resultingBalance,
        string currencyCode,
        decimal? confirmedResultingBalance,
        decimal? selectedTotal,
        decimal? difference,
        decimal? confirmedDifference)
    {
        var requiresBalanceConfirmation = resultingBalance < 0 && confirmedResultingBalance != resultingBalance;
        var requiresDifferenceConfirmation = difference is not null and not 0m && confirmedDifference != difference;
        if (!requiresBalanceConfirmation && !requiresDifferenceConfirmation)
            return;

        throw ConflictError(
            "請確認扣款影響後再送出",
            "confirmation_required",
            new Dictionary<string, object?>
            {
                ["currentBalance"] = currentBalance,
                ["deduction"] = deduction,
                ["resultingBalance"] = resultingBalance,
                ["currencyCode"] = currencyCode,
                ["selectedTotal"] = selectedTotal,
                ["difference"] = difference,
                ["requiresBalanceConfirmation"] = resultingBalance < 0,
                ["requiresDifferenceConfirmation"] = difference is not null and not 0m,
            });
    }

    /// <summary>帳戶現幣別與扣帳時幣別不同時拒絕加減，避免以不同幣別數字直接抵銷。</summary>
    private static void EnsureSameCurrency(BankAccount account, Withdrawal withdrawal)
    {
        if (CurrencyPolicy.NormalizeOrDefault(account.CurrencyCode) != withdrawal.AppliedCurrencyCode)
        {
            throw ConflictError(
                "帳戶幣別已變更，請先核對帳戶幣別後再更正此筆提款",
                "currency_mismatch");
        }
    }

    /// <summary>解析 yyyy-MM 截止月份並回傳該月第一天。</summary>
    private static bool TryParseDueMonth(string value, out DateOnly monthStart)
        => DateOnly.TryParseExact(
            value + "-01",
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out monthStart)
           && value.Length == 7;

    /// <summary>空白說明視為未填，避免空字串與 null 產生不同冪等雜湊。</summary>
    private static string? NormalizeDescription(string? description)
        => string.IsNullOrWhiteSpace(description) ? null : description.Trim();

    /// <summary>依鍵查詢回執；同鍵不同操作或內容時回應衝突。</summary>
    private async Task<IdempotencyRecord?> FindReceiptAsync(
        string key,
        string requestHash,
        CancellationToken cancellationToken)
    {
        var receipt = await _db.IdempotencyRecords.AsNoTracking().FirstOrDefaultAsync(
            item => item.Key == key,
            cancellationToken);
        if (receipt is null)
            return null;
        if (receipt.Operation != CreateOperation || receipt.RequestHash != requestHash)
            throw ConflictError("Idempotency-Key 已用於不同的請求", "idempotency_key_reused");
        return receipt;
    }

    /// <summary>回放回執指向的目前紀錄；紀錄已刪除時回報 result_unavailable 而不重建。</summary>
    private async Task<WithdrawalResponse> LoadReceiptResultAsync(
        IdempotencyRecord receipt,
        CancellationToken cancellationToken)
    {
        var response = receipt.WithdrawalId.HasValue
            ? await FindAsync(receipt.WithdrawalId.Value, cancellationToken)
            : null;
        return response ?? throw new FinancialCommandException(
            (int)HttpStatusCode.Gone,
            "Financial result unavailable",
            "此筆提款已刪除，不會重新建立",
            "result_unavailable");
    }

    /// <summary>載入剛提交的紀錄，供回應使用最新帳戶餘額。</summary>
    private async Task<WithdrawalResponse> LoadResponseAsync(int id, CancellationToken cancellationToken)
    {
        _db.ChangeTracker.Clear();
        return await FindAsync(id, cancellationToken)
               ?? throw NotFoundError("提款紀錄不存在");
    }

    /// <summary>建立格式錯誤的命令例外。</summary>
    private static FinancialCommandException ValidationError(string detail, string? code = null)
        => new((int)HttpStatusCode.BadRequest, "Invalid financial command", detail, code);

    /// <summary>建立參考資料不存在的命令例外。</summary>
    private static FinancialCommandException NotFoundError(string detail)
        => new((int)HttpStatusCode.NotFound, "Financial resource not found", detail);

    /// <summary>建立財務關聯不相容的命令例外。</summary>
    private static FinancialCommandException SemanticError(string detail, string code)
        => new((int)HttpStatusCode.UnprocessableEntity, "Invalid financial relationship", detail, code);

    /// <summary>建立狀態衝突或需要重新核對的命令例外。</summary>
    private static FinancialCommandException ConflictError(
        string detail,
        string? code = null,
        IReadOnlyDictionary<string, object?>? extensions = null)
        => new((int)HttpStatusCode.Conflict, "Financial command conflict", detail, code, extensions);
}

/// <summary>提款建立結果與是否為冪等回放。</summary>
public sealed record WithdrawalCommandResult(WithdrawalResponse Withdrawal, bool Replayed);
