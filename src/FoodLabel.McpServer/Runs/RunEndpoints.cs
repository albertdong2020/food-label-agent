using FoodLabel.Content;
using FoodLabel.McpServer.Visitors;

namespace FoodLabel.McpServer.Runs;

/// <param name="Confirmed">人看过每一项并确认了。没有就不运行。</param>
public sealed record RunRequest(string? Product, FormulaChange? Changes, bool Confirmed = false);

/// <summary>给演示页面用：开始、继续、查进度。</summary>
public static class RunEndpoints
{
    private const decimal MaxAmount = 100_000;

    /// <param name="own">已经核对过访客凭证的那一组接口。</param>
    public static void MapRuns(this RouteGroupBuilder own)
    {
        var runs = own.MapGroup("/runs");
        runs.MapGet("/", (HttpContext http) => VisitorEndpoints.Visitor(http).Workspace.Runs.All);
        runs.MapGet("/{id:guid}", (Guid id, HttpContext http) =>
            VisitorEndpoints.Visitor(http).Workspace.Runs.Find(id) is { } run ? Results.Ok(run) : NotFound("This run does not exist."));

        // 一步的全部内容：模型看到了什么，回答了什么。
        runs.MapGet("/{id:guid}/steps/{index:int}", (Guid id, int index, HttpContext http) =>
            VisitorEndpoints.Visitor(http).Workspace.Runs.Find(id)?.Steps.ElementAtOrDefault(index) is { } step ? Results.Ok(step.Full) : NotFound("This step does not exist."));

        runs.MapPost("/", async (RunRequest request, HttpContext http, RunService service, IProductStore store) =>
        {
            // 全部检查完才开始，不合格的不花 token，也不算用掉一次。
            if (!request.Confirmed) return Invalid("Please check and confirm the change first.");
            if (request.Changes is not { } changes) return Invalid("Please enter the new values.");
            if (changes.Ingredients is not null) return Invalid("Ingredient changes are not available here yet.");
            decimal?[] amounts = [changes.SaturatedFatGrams, changes.TransFatGrams, changes.SugarsGrams, changes.SodiumMilligrams, changes.UnroundedSodiumMilligrams, changes.CalciumMilligrams];
            if (amounts.Any(a => a > MaxAmount)) return Invalid("An amount is too large.");

            var product = (await store.GetCatalogAsync(http.RequestAborted)).Products.FirstOrDefault(p => p.Id == request.Product);
            if (product is null) return NotFound("This product does not exist.");
            var problems = changes.FindProblems(product);
            if (problems.Count > 0) return Invalid(string.Join(" ", problems));

            var visitor = VisitorEndpoints.Visitor(http);
            return ToResult(http, service.Start(visitor.Workspace, visitor.ExpiresAt, RunChange.Create(product, changes), http.Connection.RemoteIpAddress));
        });

        runs.MapPost("/{id:guid}/continue", (Guid id, HttpContext http, RunService service) =>
        {
            var visitor = VisitorEndpoints.Visitor(http);
            return ToResult(http, service.Continue(visitor.Workspace, visitor.ExpiresAt, id));
        });
    }

    private static IResult ToResult(HttpContext http, RunResult result)
    {
        if (result.RetryAfter is { } wait)
        {
            VisitorEndpoints.SetRetryAfter(http, wait);
            return VisitorEndpoints.Problem(result.Problem!, StatusCodes.Status429TooManyRequests);
        }
        return result switch
        {
            { Run: null } => NotFound(result.Problem!),
            { Problem: { } problem } => VisitorEndpoints.Problem(problem, StatusCodes.Status409Conflict),
            _ => Results.Json(result.Run, statusCode: result.Started ? StatusCodes.Status202Accepted : StatusCodes.Status200OK)
        };
    }

    private static IResult Invalid(string problem) => VisitorEndpoints.Problem(problem, StatusCodes.Status400BadRequest);

    private static IResult NotFound(string problem) => VisitorEndpoints.Problem(problem, StatusCodes.Status404NotFound);
}
