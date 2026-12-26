using FoodLabel.Content;
using FoodLabel.McpServer.Notices;
using FoodLabel.McpServer.Visitors;

namespace FoodLabel.McpServer.Runs;

/// <param name="Confirmed">人看过每一项并确认了。没有就不运行。</param>
/// <param name="Add">新配料在清单里的编号。</param>
/// <param name="Remove">要去掉的配料，写英语配料表里的那一项。</param>
public sealed record RunRequest(string? Product, FormulaChange? Changes, IReadOnlyList<string>? Add = null, IReadOnlyList<string>? Remove = null, bool Confirmed = false);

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

        runs.MapPost("/", async (RunRequest request, HttpContext http, RunService service, IProductStore store, IngredientCatalog ingredients) =>
        {
            // 全部检查完才开始，不合格的不花 token，也不算用掉一次。
            if (!request.Confirmed) return Invalid("Please check and confirm the change first.");
            var (add, remove) = (request.Add ?? [], request.Remove ?? []);
            if (request.Changes is null && add.Count + remove.Count == 0) return Invalid("Please enter the new values.");
            var changes = request.Changes ?? new();
            // 配料的文字由这里拼，不收访客写的，免得指令混进批准页面。
            if (changes.Ingredients is not null) return Invalid("Ingredient lists cannot be typed in. Choose what to add and remove.");
            decimal?[] amounts = [changes.SaturatedFatGrams, changes.TransFatGrams, changes.SugarsGrams, changes.SodiumMilligrams, changes.UnroundedSodiumMilligrams, changes.CalciumMilligrams];
            if (amounts.Any(a => a > MaxAmount)) return Invalid("An amount is too large.");

            var visitor = VisitorEndpoints.Visitor(http);
            var catalog = await store.GetCatalogAsync(http.RequestAborted);
            if (visitor.IsOwner && catalog.IsBackup)
                return VisitorEndpoints.Problem("Contentful cannot be read right now, and the saved copy may be out of date. Please try again in a few minutes.", StatusCodes.Status503ServiceUnavailable);
            var product = catalog.Products.FirstOrDefault(p => p.Id == request.Product);
            if (product is null) return NotFound("This product does not exist.");
            // 读本机文件夹时（只给 eval 用）提不了建议。先说明，免得花了 token 才失败。
            if (!catalog.Entries.ContainsKey(product.Id))
                return VisitorEndpoints.Problem("The server reads its products from a local folder (Content:Folder), so suggestions cannot be saved. Start it without that setting.", StatusCodes.Status503ServiceUnavailable);
            if (add.Count + remove.Count > 0)
            {
                var (list, problem) = ingredients.Apply(product, add, remove);
                if (problem is not null) return Invalid(problem);
                changes = changes with { Ingredients = list };
            }
            var problems = changes.FindProblems(product);
            if (problems.Count > 0) return Invalid(string.Join(" ", problems));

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
