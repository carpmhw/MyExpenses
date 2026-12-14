using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MyExpenses.Api.Data;
using MyExpenses.Api.Models;
using MyExpenses.Api.Models.Requests;
using MyExpenses.Api.Models.Responses;
using MyExpenses.Api.Services;

namespace MyExpenses.Api.Endpoints;

public static class WithdrawalEndpoints
{
    /// <summary>
    /// 對應提款與轉帳端點。刻意不加 API token scope metadata，維持只有 browser owner 可讀寫，不擴大 token 權限。
    /// </summary>
    public static void MapWithdrawalEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/withdrawals");

        group.MapGet("/", async (
            DateOnly? startDate,
            DateOnly? endDate,
            WithdrawalKind? kind,
            int? bankAccountId,
            int? cardId,
            int? page,
            int? pageSize,
            AppDbContext db,
            IServiceProvider services) =>
        {
            try
            {
                return Results.Ok(await ListWithdrawalsAsync(
                    startDate,
                    endDate,
                    page,
                    pageSize,
                    db,
                    services.GetService<IExchangeRateService>(),
                    kind,
                    bankAccountId,
                    cardId));
            }
            catch (ExchangeRateUnavailableException exception)
            {
                return Results.Problem(
                    detail: exception.Message,
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        });

        group.MapGet("/{id:int}", async (int id, WithdrawalCommandService service, CancellationToken cancellationToken) =>
            await service.FindAsync(id, cancellationToken) is WithdrawalResponse withdrawal
                ? Results.Ok(withdrawal)
                : Results.NotFound());

        group.MapPost("/", async (
            CreateWithdrawalRequest request,
            [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
            WithdrawalCommandService service,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            try
            {
                var result = await service.CreateAsync(request, idempotencyKey, cancellationToken);
                if (result.Replayed)
                    httpContext.Response.Headers["X-Idempotent-Replay"] = "true";
                return Results.Created($"/api/withdrawals/{result.Withdrawal.Id}", result.Withdrawal);
            }
            catch (FinancialCommandException exception)
            {
                return exception.ToProblem();
            }
        });

        group.MapPut("/{id:int}", async (
            int id,
            UpdateWithdrawalRequest request,
            WithdrawalCommandService service,
            CancellationToken cancellationToken) =>
        {
            try
            {
                return Results.Ok(await service.UpdateAsync(id, request, cancellationToken));
            }
            catch (FinancialCommandException exception)
            {
                return exception.ToProblem();
            }
        });

        group.MapDelete("/{id:int}", async (int id, WithdrawalCommandService service, CancellationToken cancellationToken) =>
        {
            try
            {
                await service.DeleteAsync(id, cancellationToken);
                return Results.NoContent();
            }
            catch (FinancialCommandException exception)
            {
                return exception.ToProblem();
            }
        });
    }

    /// <summary>
    /// 先套用日期、類型、帳戶與信用卡交集篩選，再以完整結果換算 TWD 摘要並分頁；
    /// 卡片條件自然排除 ATM，摘要不受頁碼影響。
    /// </summary>
    public static async Task<WithdrawalListResponse> ListWithdrawalsAsync(
        DateOnly? startDate,
        DateOnly? endDate,
        int? page,
        int? pageSize,
        AppDbContext db,
        IExchangeRateService? exchangeRateService = null,
        WithdrawalKind? kind = null,
        int? bankAccountId = null,
        int? cardId = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        var query = WithdrawalCommandService.WithDetails(db.Withdrawals.AsNoTracking());
        if (startDate.HasValue)
            query = query.Where(withdrawal => withdrawal.Date >= startDate.Value);
        if (endDate.HasValue)
            query = query.Where(withdrawal => withdrawal.Date <= endDate.Value);
        if (kind.HasValue)
            query = query.Where(withdrawal => withdrawal.Kind == kind.Value);
        if (bankAccountId.HasValue)
            query = query.Where(withdrawal => withdrawal.BankAccountId == bankAccountId.Value);
        if (cardId.HasValue)
            query = query.Where(withdrawal => withdrawal.CardId == cardId.Value);

        var allWithdrawals = await query
            .OrderByDescending(withdrawal => withdrawal.Date)
            .ThenByDescending(withdrawal => withdrawal.Id)
            .AsSplitQuery()
            .ToListAsync();
        var exchangeRateSnapshot = await ExchangeRateSnapshotResolver.ResolveForAccountsAsync(
            allWithdrawals.Select(withdrawal => withdrawal.BankAccount),
            exchangeRateService);
        var converted = allWithdrawals
            .Select(withdrawal => (
                withdrawal.Kind,
                Amount: ConvertWithdrawalAmount(withdrawal, exchangeRateService, exchangeRateSnapshot)))
            .ToList();
        var count = converted.Count;
        var totalAmount = converted.Sum(item => item.Amount);
        var maxAmount = count == 0 ? 0m : converted.Max(item => item.Amount);
        var averageAmount = count == 0 ? 0m : totalAmount / count;
        var atm = converted.Where(item => item.Kind == WithdrawalKind.Atm).ToList();
        var transfers = converted.Where(item => item.Kind == WithdrawalKind.CardTransfer).ToList();
        var p = PaginationPolicy.NormalizePage(page);
        var ps = PaginationPolicy.NormalizePageSize(pageSize);
        var items = allWithdrawals
            .Skip((p - 1) * ps)
            .Take(ps)
            .Select(WithdrawalCommandService.ToResponse)
            .ToList();

        return new WithdrawalListResponse(
            items,
            count,
            p,
            ps,
            new WithdrawalListSummary(
                totalAmount,
                count,
                averageAmount,
                maxAmount,
                CurrencyPolicy.BaseCurrencyCode,
                exchangeRateSnapshot.UpdatedAtUtc == DateTime.UnixEpoch ? null : exchangeRateSnapshot.UpdatedAtUtc,
                exchangeRateSnapshot.IsStale,
                true,
                totalAmount,
                atm.Sum(item => item.Amount),
                atm.Count,
                transfers.Sum(item => item.Amount),
                transfers.Count));
    }

    /// <summary>以提款關聯帳戶幣別將單筆提款換算為 TWD。</summary>
    private static decimal ConvertWithdrawalAmount(
        Withdrawal withdrawal,
        IExchangeRateService? exchangeRateService,
        ExchangeRateSnapshot exchangeRateSnapshot)
    {
        var currencyCode = CurrencyPolicy.NormalizeOrDefault(withdrawal.BankAccount.CurrencyCode);
        if (currencyCode == CurrencyPolicy.BaseCurrencyCode)
            return withdrawal.Amount;
        if (exchangeRateService is null)
            throw new ExchangeRateUnavailableException("存在外幣提款但未設定匯率服務");

        return exchangeRateService.ConvertToBase(
                   withdrawal.Amount,
                   currencyCode,
                   exchangeRateSnapshot)
               ?? throw new ExchangeRateUnavailableException($"缺少 {currencyCode} 匯率，無法產生提款摘要");
    }
}

public sealed record WithdrawalListResponse(
    IReadOnlyList<WithdrawalResponse> Items,
    int Total,
    int Page,
    int PageSize,
    WithdrawalListSummary Summary);

public sealed record WithdrawalListSummary(
    decimal TotalAmount,
    int Count,
    decimal AverageAmount,
    decimal MaxAmount,
    string BaseCurrency,
    DateTime? ExchangeRateUpdatedAt,
    bool ExchangeRateIsStale,
    bool ConversionAvailable,
    decimal TotalAmountInBaseCurrency,
    decimal AtmAmount,
    int AtmCount,
    decimal CardTransferAmount,
    int CardTransferCount);
