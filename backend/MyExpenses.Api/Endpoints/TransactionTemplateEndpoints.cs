using MyExpenses.Api.Models.Requests;
using MyExpenses.Api.Services;

namespace MyExpenses.Api.Endpoints;

public static class TransactionTemplateEndpoints
{
    /// <summary>
    /// 註冊範本 CRUD。只開放瀏覽器 owner：刻意不加 API token scope，依 default-deny 讓所有 token 回 403，
    /// 範本可能含金額與備註，MCP 也沒有對應工具。
    /// </summary>
    public static void MapTransactionTemplateEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/transaction-templates").RequireAuthorization();

        group.MapGet("/", async (TransactionTemplateService templates, CancellationToken cancellationToken) =>
            Results.Ok(await templates.ListAsync(cancellationToken)));

        group.MapGet("/{id:int}", async (int id, TransactionTemplateService templates, CancellationToken cancellationToken) =>
            await templates.GetAsync(id, cancellationToken) is { } template ? Results.Ok(template) : Results.NotFound());

        group.MapPost("/", async (TransactionTemplateRequest request, TransactionTemplateService templates, CancellationToken cancellationToken) =>
        {
            try
            {
                var created = await templates.CreateAsync(request, cancellationToken);
                return Results.Created($"/api/transaction-templates/{created.Id}", created);
            }
            catch (TransactionTemplateValidationException exception)
            {
                return Results.ValidationProblem(exception.Errors);
            }
        });

        group.MapPut("/{id:int}", async (int id, TransactionTemplateRequest request, TransactionTemplateService templates, CancellationToken cancellationToken) =>
        {
            try
            {
                return await templates.UpdateAsync(id, request, cancellationToken) is { } updated ? Results.Ok(updated) : Results.NotFound();
            }
            catch (TransactionTemplateValidationException exception)
            {
                return Results.ValidationProblem(exception.Errors);
            }
        });

        group.MapDelete("/{id:int}", async (int id, TransactionTemplateService templates, CancellationToken cancellationToken) =>
            await templates.DeleteAsync(id, cancellationToken) ? Results.NoContent() : Results.NotFound());
    }
}
