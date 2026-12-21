using Microsoft.AspNetCore.Mvc;
using MyExpenses.Api.Models.Requests;
using MyExpenses.Api.Services;

namespace MyExpenses.Api.Endpoints;

public static class RecurringTransactionEndpoints
{
    /// <summary>
    /// 註冊週期規則與待辦路由。只開放瀏覽器 owner：刻意不加 API token scope，依 default-deny 讓所有 token 回 403，
    /// MCP 也沒有對應工具；規則與待辦不提供自動入帳。
    /// </summary>
    public static void MapRecurringTransactionEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/recurring-transactions").RequireAuthorization();

        group.MapGet("/", async (RecurringRuleService rules, CancellationToken cancellationToken) =>
            Results.Ok(await rules.ListAsync(cancellationToken)));

        group.MapGet("/{id:int}", async (int id, RecurringRuleService rules, CancellationToken cancellationToken) =>
            await rules.GetAsync(id, cancellationToken) is { } rule ? Results.Ok(rule) : Results.NotFound());

        group.MapPost("/preview", async (RecurringRuleRequest request, RecurringRuleService rules, CancellationToken cancellationToken) =>
            await Handle(async () => Results.Ok(await rules.PreviewAsync(request, cancellationToken))));

        group.MapPost("/", async (RecurringRuleRequest request, RecurringRuleService rules, CancellationToken cancellationToken) =>
            await Handle(async () =>
            {
                var created = await rules.CreateAsync(request, cancellationToken);
                return Results.Created($"/api/recurring-transactions/{created.Id}", created);
            }));

        group.MapPut("/{id:int}", async (int id, RecurringRuleChangeRequest request, RecurringRuleService rules, CancellationToken cancellationToken) =>
            await Handle(async () => await rules.ChangeAsync(id, request, cancellationToken) is { } rule ? Results.Ok(rule) : Results.NotFound()));

        group.MapPost("/{id:int}/pause", async (int id, RecurringRuleService rules, CancellationToken cancellationToken) =>
            await Handle(async () => await rules.PauseAsync(id, cancellationToken) is { } rule ? Results.Ok(rule) : Results.NotFound()));

        group.MapPost("/{id:int}/resume", async (int id, RecurringRuleService rules, CancellationToken cancellationToken) =>
            await Handle(async () => await rules.ResumeAsync(id, cancellationToken) is { } rule ? Results.Ok(rule) : Results.NotFound()));

        group.MapPost("/{id:int}/terminate", async (int id, RecurringRuleService rules, CancellationToken cancellationToken) =>
            await Handle(async () => await rules.TerminateAsync(id, cancellationToken) is { } rule ? Results.Ok(rule) : Results.NotFound()));

        group.MapGet("/pending", async (int? page, int? pageSize, RecurringRuleService rules, CancellationToken cancellationToken) =>
            Results.Ok(await rules.ListPendingAsync(page, pageSize, cancellationToken)));

        group.MapPost("/{id:int}/occurrences/{dueDate}/confirm", async (
            int id,
            DateOnly dueDate,
            RecurringConfirmRequest request,
            [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
            HttpContext httpContext,
            RecurringOccurrenceService occurrences,
            CancellationToken cancellationToken) =>
            await Handle(async () =>
            {
                var result = await occurrences.ConfirmAsync(id, dueDate, request, idempotencyKey, cancellationToken);
                if (result.Replayed)
                    httpContext.Response.Headers["X-Idempotent-Replay"] = "true";
                return Results.Ok(result);
            }));

        group.MapPost("/{id:int}/occurrences/{dueDate}/skip", async (int id, DateOnly dueDate, RecurringOccurrenceService occurrences, CancellationToken cancellationToken) =>
            await Handle(async () => Results.Ok(await occurrences.SkipAsync(id, dueDate, cancellationToken))));

        group.MapGet("/history", async (int? page, int? pageSize, RecurringRuleService rules, CancellationToken cancellationToken) =>
            Results.Ok(await rules.ListHistoryAsync(page, pageSize, cancellationToken)));
    }

    /// <summary>把服務的驗證與狀態衝突轉成既有的 ProblemDetails 契約。</summary>
    private static async Task<IResult> Handle(Func<Task<IResult>> action)
    {
        try
        {
            return await action();
        }
        catch (RecurringRuleValidationException exception)
        {
            return Results.ValidationProblem(exception.Errors);
        }
        catch (FinancialCommandException exception)
        {
            return exception.ToProblem();
        }
    }
}
