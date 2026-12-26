using System.Security.Cryptography;
using System.Text;
using FoodLabel.Content;
using Microsoft.Extensions.Options;

namespace FoodLabel.McpServer.Proposals;

/// <param name="Reason">选填，agent 会照着重写。</param>
public sealed record Rejection(string? Reason);

/// <summary>给人用的批准接口。每个请求都要带批准人的密钥。</summary>
public static class ApprovalEndpoints
{
    public const string KeyHeader = "X-Approval-Key";

    public static void MapApprovals(this WebApplication app)
    {
        var group = app.MapGroup("/approvals").RequireApprovalKey();

        group.MapGet("/", (ProposalService service) => service.All);
        group.MapGet("/{id:guid}", (Guid id, ProposalService service) => ToResult(new Decision(service.Find(id), service.Find(id) is null ? "This proposal does not exist" : null)));
        group.MapPost("/{id:guid}/approve", (Guid id, ProposalService service) => RunAsync(() => service.ApproveAsync(id)));
        group.MapPost("/{id:guid}/reject", (Guid id, Rejection? body, ProposalService service) => RunAsync(() => service.RejectAsync(id, body?.Reason)));
        group.MapPost("/{id:guid}/undo", (Guid id, ProposalService service) => RunAsync(() => service.UndoAsync(id)));
    }

    /// <summary>这一组接口都要带批准人的密钥。</summary>
    public static RouteGroupBuilder RequireApprovalKey(this RouteGroupBuilder group) => group.AddEndpointFilter(async (context, next) =>
    {
        var expected = context.HttpContext.RequestServices.GetRequiredService<IOptions<ApprovalOptions>>().Value.Key;
        return IsSame(context.HttpContext.Request.Headers[KeyHeader].ToString(), expected) ? await next(context) : Results.Unauthorized();
    });

    private static async Task<IResult> RunAsync(Func<Task<Decision>> action)
    {
        try
        {
            return ToResult(await action());
        }
        catch (ContentfulException ex) when ((int)ex.StatusCode < 500)
        {
            return Failed($"Contentful returned {(int)ex.StatusCode}. Nothing was written. Check the token and permissions, then try again");
        }
        catch (Exception ex) when (ex is ContentfulException or HttpRequestException or TaskCanceledException)
        {
            return Failed("The connection to Contentful failed. Check the status of this proposal: Pending or Approved means nothing was written this time; Applying or Undoing means it is uncertain, so look in Contentful");
        }
    }

    private static IResult ToResult(Decision decision) => decision switch
    {
        { Proposal: null } => Results.Json(decision, statusCode: StatusCodes.Status404NotFound),
        { Problem: not null } => Results.Json(decision, statusCode: StatusCodes.Status409Conflict),
        _ => Results.Ok(decision.Proposal)
    };

    private static IResult Failed(string problem) => Results.Json(new Decision(null, problem), statusCode: StatusCodes.Status502BadGateway);

    /// <summary>先算 hash 再比较，比较所用的时间不会透露密钥对了几位。</summary>
    private static bool IsSame(string given, string expected) => CryptographicOperations.FixedTimeEquals(
        SHA256.HashData(Encoding.UTF8.GetBytes(given)), SHA256.HashData(Encoding.UTF8.GetBytes(expected)));
}
