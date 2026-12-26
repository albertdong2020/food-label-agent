using FoodLabel.McpServer.Limits;
using FoodLabel.McpServer.Runs;
using FoodLabel.McpServer.Tools;
using FoodLabel.McpServer.Visitors;

namespace FoodLabel.McpServer.Notices;

public sealed record NoticeRequest(string? Text);

/// <summary>给演示页面用：读一封变更通知，返回给人确认的表单。只读，不会开始运行。</summary>
public static class NoticeEndpoints
{
    /// <param name="own">已经核对过访客凭证的那一组接口。</param>
    public static void MapNotices(this RouteGroupBuilder own) =>
        own.MapPost("/notices", async (NoticeRequest request, HttpContext http, IAgent agent, UsageLimiter limiter, ILogger<NoticeRequest> logger) =>
        {
            if (string.IsNullOrWhiteSpace(request.Text)) return VisitorEndpoints.Problem("Please enter a notice.", StatusCodes.Status400BadRequest);
            if (request.Text.Length > NoticeTools.MaxLength)
                return VisitorEndpoints.Problem($"A notice can have at most {NoticeTools.MaxLength:N0} characters.", StatusCodes.Status400BadRequest);

            var start = limiter.TryStart(WorkKind.ReadNotice, http.Connection.RemoteIpAddress);
            if (start.Work is not { } work)
            {
                if (start.RetryAfter is { } wait) VisitorEndpoints.SetRetryAfter(http, wait);
                return VisitorEndpoints.Problem(start.Problem!, StatusCodes.Status429TooManyRequests);
            }
            using (work)
            {
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted);
                stop.CancelAfter(work.Limit.MaxTime);
                NoticeOutcome outcome;
                try
                {
                    outcome = await agent.ReadNoticeAsync(request.Text, work.Limit, stop.Token);
                    if (outcome.Tokens is { } tokens) work.Finish(tokens);
                }
                catch (Exception ex) // 不管哪里出错，访客都还能自己填表单
                {
                    logger.LogError(ex, "读通知出错"); // 不记录通知的内容
                    outcome = new(null, null);
                }
                return outcome.Form is { } form ? Results.Ok(form)
                    : VisitorEndpoints.Problem("The notice could not be read right now. You can fill in the form yourself.", StatusCodes.Status502BadGateway);
            }
        });
}
