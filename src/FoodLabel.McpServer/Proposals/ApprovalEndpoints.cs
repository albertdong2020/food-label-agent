using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace FoodLabel.McpServer.Proposals;

/// <param name="Reason">选填，agent 会照着重写。</param>
public sealed record Rejection(string? Reason);

/// <summary>给人用的批准接口，写真正的 Contentful。每个请求都要带批准人的密钥。线上不开放，见 Program.cs。</summary>
public static class ApprovalEndpoints
{
    public const string KeyHeader = "X-Approval-Key";

    public static void MapApprovals(this WebApplication app)
    {
        var group = app.MapGroup("/approvals").RequireApprovalKey();

        group.MapGet("/", (MainWorkspace main) => main.Workspace.Proposals.All);
        group.MapGet("/{id:guid}", (Guid id, MainWorkspace main) => DecisionResults.ToResult(new Decision(main.Workspace.Proposals.Find(id), main.Workspace.Proposals.Find(id) is null ? "This proposal does not exist" : null)));
        group.MapPost("/{id:guid}/approve", (Guid id, MainWorkspace main) => DecisionResults.RunAsync(() => main.Workspace.Proposals.ApproveAsync(id)));
        group.MapPost("/{id:guid}/reject", (Guid id, Rejection? body, MainWorkspace main) => DecisionResults.RunAsync(() => main.Workspace.Proposals.RejectAsync(id, body?.Reason)));
        group.MapPost("/{id:guid}/undo", (Guid id, MainWorkspace main) => DecisionResults.RunAsync(() => main.Workspace.Proposals.UndoAsync(id)));
    }

    /// <summary>这一组接口都要带批准人的密钥。</summary>
    public static RouteGroupBuilder RequireApprovalKey(this RouteGroupBuilder group) => group.AddEndpointFilter(async (context, next) =>
    {
        var expected = context.HttpContext.RequestServices.GetRequiredService<IOptions<ApprovalOptions>>().Value.Key;
        return IsSame(context.HttpContext.Request.Headers[KeyHeader].ToString(), expected) ? await next(context) : Results.Unauthorized();
    });

    /// <summary>先算 hash 再比较，比较所用的时间不会透露密钥对了几位。</summary>
    private static bool IsSame(string given, string expected) => CryptographicOperations.FixedTimeEquals(
        SHA256.HashData(Encoding.UTF8.GetBytes(given)), SHA256.HashData(Encoding.UTF8.GetBytes(expected)));
}
