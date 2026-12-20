using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MyExpenses.Api.Data;
using MyExpenses.Api.Models;
using MyExpenses.Api.Models.Requests;
using MyExpenses.Api.Models.Responses;
using MyExpenses.Api.Services;

namespace MyExpenses.Api.Endpoints;

public static class InstallmentEndpoints
{
    /// <summary>Maps installment queries and atomic financial command endpoints.</summary>
    public static void MapInstallmentEndpoints(this WebApplication app)
    {
        app.MapPost("/api/installment-purchases", async (
            InstallmentPurchaseRequest request,
            [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
            InstallmentCommandService commandService,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            try
            {
                var result = await commandService.CreateInstallmentPurchaseAsync(
                    request,
                    idempotencyKey,
                    cancellationToken);
                if (result.Replayed)
                    httpContext.Response.Headers["X-Idempotent-Replay"] = "true";
                return Results.Created($"/api/installments/{result.Installment.Id}", result);
            }
            catch (FinancialCommandException exception)
            {
                return ToProblem(exception);
            }
        }).RequireApiTokenScope(ApiTokenScopes.TransactionsWrite);

        var group = app.MapGroup("/api/installments");

        group.MapGet("/unpaid-groups", async (
            int? cardId,
            AppDbContext db,
            TimeZoneService timeZoneService,
            CancellationToken cancellationToken) =>
            Results.Ok(await GetUnpaidGroupsAsync(cardId, db, timeZoneService, cancellationToken)))
            .RequireApiTokenScope(ApiTokenScopes.TransactionsRead);

        group.MapGet("/unpaid-items", async (
            int? cardId,
            string? dueMonth,
            AppDbContext db,
            CancellationToken cancellationToken) =>
        {
            try
            {
                return Results.Ok(await GetUnpaidItemsAsync(cardId, dueMonth, db, cancellationToken));
            }
            catch (FinancialCommandException exception)
            {
                return ToProblem(exception);
            }
        }).RequireApiTokenScope(ApiTokenScopes.TransactionsRead);

        group.MapGet("/", async (
            int? page,
            int? pageSize,
            int? cardId,
            DateOnly? dateStart,
            DateOnly? dateEnd,
            string? status,
            AppDbContext db,
            TimeZoneService timeZoneService,
            CancellationToken cancellationToken) =>
            Results.Ok(await ListInstallmentsAsync(
                page,
                pageSize,
                cardId,
                dateStart,
                dateEnd,
                status,
                db,
                timeZoneService,
                cancellationToken)))
            .RequireApiTokenScope(ApiTokenScopes.TransactionsRead);

        group.MapGet("/{id:int}", async (int id, AppDbContext db, CancellationToken cancellationToken) =>
        {
            var installment = await db.Installments
                .Include(item => item.Transaction).ThenInclude(item => item!.Category)
                .Include(item => item.Transaction).ThenInclude(item => item!.PaymentMethod)
                .Include(item => item.Card)
                .Include(item => item.Category)
                .Include(item => item.Payments.OrderBy(payment => payment.Period))
                .ThenInclude(payment => payment.WithdrawalLink)
                .FirstOrDefaultAsync(item => item.Id == id, cancellationToken);

            return installment is not null ? Results.Ok(installment) : Results.NotFound();
        }).RequireApiTokenScope(ApiTokenScopes.TransactionsRead);

        group.MapPost("/", async (
            CreateStandaloneInstallmentRequest request,
            [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
            InstallmentCommandService commandService,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            try
            {
                var installment = await commandService.CreateStandaloneInstallmentAsync(
                    request,
                    idempotencyKey,
                    cancellationToken);
                if (installment.Replayed)
                    httpContext.Response.Headers["X-Idempotent-Replay"] = "true";
                return Results.Created($"/api/installments/{installment.Id}", installment);
            }
            catch (FinancialCommandException exception)
            {
                return ToProblem(exception);
            }
        }).RequireApiTokenScope(ApiTokenScopes.TransactionsWrite);

        group.MapPut("/{id:int}", async (
            int id,
            UpdateInstallmentScheduleRequest request,
            InstallmentCommandService commandService,
            CancellationToken cancellationToken) =>
        {
            try
            {
                var installment = await commandService.UpdateInstallmentScheduleAsync(id, request, cancellationToken);
                return Results.Ok(installment);
            }
            catch (FinancialCommandException exception)
            {
                return ToProblem(exception);
            }
        }).RequireApiTokenScope(ApiTokenScopes.TransactionsWrite);

        // 分類維護只開放瀏覽器 owner：刻意不加 API token scope，依 default-deny 讓所有 token 回 403。
        // categoryId 欄位必須出現，整數代表設定、null 代表清除，用 JsonElement 才能區分省略與 null。
        group.MapPut("/{id:int}/category", async (
            int id,
            JsonElement request,
            InstallmentCommandService commandService,
            CancellationToken cancellationToken) =>
        {
            try
            {
                if (request.ValueKind != JsonValueKind.Object
                    || !request.TryGetProperty("categoryId", out var value)
                    || value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Number))
                {
                    throw new FinancialCommandException(400, "Invalid financial command", "categoryId 必須提供整數或 null");
                }
                int? categoryId = null;
                if (value.ValueKind == JsonValueKind.Number)
                {
                    if (!value.TryGetInt32(out var parsed))
                        throw new FinancialCommandException(400, "Invalid financial command", "categoryId 必須提供整數或 null");
                    categoryId = parsed;
                }

                return Results.Ok(await commandService.SetInstallmentCategoryAsync(id, categoryId, cancellationToken));
            }
            catch (FinancialCommandException exception)
            {
                return ToProblem(exception);
            }
        });

        group.MapDelete("/{id:int}", async (int id, AppDbContext db, CancellationToken cancellationToken) =>
        {
            var installment = await db.Installments.FindAsync([id], cancellationToken);
            if (installment is null)
                return Results.NotFound();
            var linkedWithdrawalId = await db.WithdrawalPayments
                .Where(link => link.InstallmentPayment.InstallmentId == id)
                .Select(link => (int?)link.WithdrawalId)
                .FirstOrDefaultAsync(cancellationToken);
            if (linkedWithdrawalId.HasValue)
            {
                return ToProblem(InstallmentCommandService.TransferLinkedError(
                    "此分期有期款由網路匯款結清，請先刪除對應匯款",
                    linkedWithdrawalId));
            }

            db.Installments.Remove(installment);
            await db.SaveChangesAsync(cancellationToken);
            return Results.NoContent();
        }).RequireApiTokenScope(ApiTokenScopes.TransactionsDelete);

        group.MapPatch("/{id:int}/payments/{paymentId:int}", async (
            int id,
            int paymentId,
            SetInstallmentPaymentStateRequest? request,
            InstallmentCommandService commandService,
            CancellationToken cancellationToken) =>
        {
            try
            {
                if (request is null)
                    throw new FinancialCommandException(400, "Invalid financial command", "付款狀態不可為空");

                var installment = await commandService.SetInstallmentPaymentStateAsync(
                    id,
                    paymentId,
                    request,
                    cancellationToken);
                return Results.Ok(installment);
            }
            catch (FinancialCommandException exception)
            {
                return ToProblem(exception);
            }
        }).RequireApiTokenScope(ApiTokenScopes.TransactionsWrite);
    }

    /// <summary>Returns a paginated installment list with complete filtered counts and due-payment aggregates.</summary>
    public static async Task<InstallmentListResponse> ListInstallmentsAsync(
        int? page,
        int? pageSize,
        int? cardId,
        DateOnly? dateStart,
        DateOnly? dateEnd,
        string? status,
        AppDbContext db,
        TimeZoneService? timeZoneService = null,
        CancellationToken cancellationToken = default)
    {
        var query = BuildFilteredQuery(db, cardId, dateStart, dateEnd, status);
        var totalCount = await query.CountAsync(cancellationToken);
        var activeCount = await query
            .CountAsync(installment => installment.Payments.Any(payment => !payment.IsPaid), cancellationToken);

        var localDate = timeZoneService?.GetLocalDate() ?? DateOnly.FromDateTime(DateTime.UtcNow);
        var currentMonthStart = new DateOnly(localDate.Year, localDate.Month, 1);
        var currentMonthEnd = currentMonthStart.AddMonths(1).AddDays(-1);
        var matchingInstallmentIds = query.Select(installment => installment.Id);
        var duePayments = db.InstallmentPayments
            .Where(payment =>
                !payment.IsPaid
                && payment.DueDate.HasValue
                && payment.DueDate.Value >= currentMonthStart
                && payment.DueDate.Value <= currentMonthEnd
                && matchingInstallmentIds.Contains(payment.InstallmentId));
        var dueAmount = await duePayments
            .SumAsync(payment => (decimal?)payment.Amount, cancellationToken) ?? 0m;
        var duePaymentCount = await duePayments.CountAsync(cancellationToken);

        var normalizedPage = PaginationPolicy.NormalizePage(page);
        var normalizedPageSize = PaginationPolicy.NormalizePageSize(pageSize);
        var items = await query
            .Include(installment => installment.Transaction)
            .Include(installment => installment.Card)
            .Include(installment => installment.Category)
            .Include(installment => installment.Payments.OrderBy(payment => payment.Period))
            .ThenInclude(payment => payment.WithdrawalLink)
            .OrderByDescending(installment => installment.PurchaseDate)
            .ThenByDescending(installment => installment.CreatedAt)
            .ThenByDescending(installment => installment.Id)
            .Skip((normalizedPage - 1) * normalizedPageSize)
            .Take(normalizedPageSize)
            .ToListAsync(cancellationToken);

        return new InstallmentListResponse(
            items,
            totalCount,
            normalizedPage,
            normalizedPageSize,
            new InstallmentListSummary(totalCount, activeCount, dueAmount, duePaymentCount));
    }

    /// <summary>Builds the unpaged installment query shared by item and summary calculations.</summary>
    private static IQueryable<Installment> BuildFilteredQuery(
        AppDbContext db,
        int? cardId,
        DateOnly? dateStart,
        DateOnly? dateEnd,
        string? status)
    {
        var query = db.Installments.AsQueryable();

        if (cardId.HasValue)
            query = query.Where(installment => installment.CardId == cardId.Value);

        var hasDateFilter = dateStart.HasValue || dateEnd.HasValue;
        var statusFilter = InstallmentStatus.Active;
        var hasExplicitStatus = !string.IsNullOrEmpty(status)
            && Enum.TryParse(status, true, out statusFilter);

        if (hasDateFilter)
        {
            if (dateStart.HasValue && dateEnd.HasValue)
            {
                query = query.Where(installment =>
                    (installment.PurchaseDate >= dateStart.Value && installment.PurchaseDate <= dateEnd.Value)
                    || installment.Payments.Any(payment => !payment.IsPaid));
            }
            else if (dateStart.HasValue)
            {
                query = query.Where(installment =>
                    installment.PurchaseDate >= dateStart.Value
                    || installment.Payments.Any(payment => !payment.IsPaid));
            }
            else
            {
                query = query.Where(installment =>
                    installment.PurchaseDate <= dateEnd!.Value
                    || installment.Payments.Any(payment => !payment.IsPaid));
            }
        }

        if (hasExplicitStatus)
        {
            query = statusFilter == InstallmentStatus.Active
                ? query.Where(installment => installment.Payments.Any(payment => !payment.IsPaid))
                : query.Where(installment => !installment.Payments.Any(payment => !payment.IsPaid));
        }

        return query;
    }

    /// <summary>Maps an expected financial command failure to a safe ProblemDetails response.</summary>
    private static IResult ToProblem(FinancialCommandException exception)
        => exception.ToProblem();

    /// <summary>
    /// 以全部未繳期款按卡片及截止年月彙總；未定截止日者另成一組且排在最後，
    /// 依最早截止日、卡片與月份穩定排序，不受刷卡日或任何列表分頁影響。
    /// 另以系統時區業務日回傳近期區間（截至下月末，無下限以涵蓋逾期）與其 decimal 合計，
    /// 讓前端不必自行推算月份或以浮點數加總；未定期限只計入未繳總額。
    /// </summary>
    public static async Task<UnpaidPaymentGroupsResponse> GetUnpaidGroupsAsync(
        int? cardId,
        AppDbContext db,
        TimeZoneService timeZoneService,
        CancellationToken cancellationToken = default)
    {
        var today = timeZoneService.GetLocalDate();
        var recentThrough = new DateOnly(today.Year, today.Month, 1).AddMonths(2).AddDays(-1);
        var query = db.InstallmentPayments.AsNoTracking().Where(payment => !payment.IsPaid);
        if (cardId.HasValue)
            query = query.Where(payment => payment.Installment.CardId == cardId.Value);
        var rows = await query
            .Select(payment => new
            {
                payment.Amount,
                payment.DueDate,
                payment.Installment.CardId,
                CardBankName = payment.Installment.Card == null ? null : payment.Installment.Card.BankName,
                CardLastFourDigits = payment.Installment.Card == null ? null : payment.Installment.Card.LastFourDigits,
            })
            .ToListAsync(cancellationToken);

        var groups = rows
            .GroupBy(row => (row.CardId, DueMonth: row.DueDate.HasValue ? row.DueDate.Value.ToString("yyyy-MM") : null))
            .Select(group => new UnpaidPaymentGroup(
                group.Key.CardId,
                group.First().CardBankName,
                group.First().CardLastFourDigits,
                group.Key.DueMonth,
                group.Min(row => row.DueDate),
                group.Count(),
                group.Sum(row => row.Amount)))
            .OrderBy(group => group.EarliestDueDate.HasValue ? 0 : 1)
            .ThenBy(group => group.EarliestDueDate)
            .ThenBy(group => group.CardId ?? int.MaxValue)
            .ThenBy(group => group.DueMonth, StringComparer.Ordinal)
            .ToList();

        return new UnpaidPaymentGroupsResponse(
            groups,
            groups.Count,
            rows.Count,
            rows.Sum(row => row.Amount),
            recentThrough,
            rows.Where(row => row.DueDate <= recentThrough).Sum(row => row.Amount));
    }

    /// <summary>
    /// 回傳指定卡片與截止年月的全部未繳期款；省略 dueMonth 代表未定期限組，省略 cardId 代表未綁卡分期。
    /// </summary>
    public static async Task<UnpaidPaymentItemsResponse> GetUnpaidItemsAsync(
        int? cardId,
        string? dueMonth,
        AppDbContext db,
        CancellationToken cancellationToken = default)
    {
        var query = db.InstallmentPayments.AsNoTracking()
            .Where(payment => !payment.IsPaid && payment.Installment.CardId == cardId);
        if (dueMonth is null)
        {
            query = query.Where(payment => !payment.DueDate.HasValue);
        }
        else
        {
            if (dueMonth.Length != 7 || !DateOnly.TryParseExact(
                    dueMonth + "-01",
                    "yyyy-MM-dd",
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None,
                    out var monthStart))
            {
                throw new FinancialCommandException(400, "Invalid financial query", "截止月份格式必須為 yyyy-MM");
            }
            var monthEnd = monthStart.AddMonths(1).AddDays(-1);
            query = query.Where(payment =>
                payment.DueDate.HasValue
                && payment.DueDate.Value >= monthStart
                && payment.DueDate.Value <= monthEnd);
        }

        var items = await query
            .OrderBy(payment => payment.DueDate)
            .ThenBy(payment => payment.InstallmentId)
            .ThenBy(payment => payment.Period)
            .Select(payment => new UnpaidPaymentItem(
                payment.Id,
                payment.InstallmentId,
                payment.Period,
                payment.Installment.Periods,
                payment.Amount,
                payment.DueDate,
                payment.Installment.Description,
                payment.Installment.PurchaseDate,
                payment.Installment.TransactionId,
                payment.Installment.CardId))
            .ToListAsync(cancellationToken);

        return new UnpaidPaymentItemsResponse(cardId, dueMonth, items, items.Count, items.Sum(item => item.Amount));
    }
}

public sealed record InstallmentListResponse(
    IReadOnlyList<Installment> Items,
    int Total,
    int Page,
    int PageSize,
    InstallmentListSummary Summary);

public sealed record InstallmentListSummary(
    int TotalCount,
    int ActiveCount,
    decimal DueAmount,
    int DuePaymentCount);
