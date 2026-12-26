using FoodLabel.Content;

namespace FoodLabel.McpServer.Proposals;

/// <summary>把批准、拒绝、撤销的结果变成 HTTP 的回答。Albert 和访客的接口共用。</summary>
public static class DecisionResults
{
    public static async Task<IResult> RunAsync(Func<Task<Decision>> action)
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

    public static IResult ToResult(Decision decision) => decision switch
    {
        { Proposal: null } => Results.Json(decision, statusCode: StatusCodes.Status404NotFound),
        { Problem: not null } => Results.Json(decision, statusCode: StatusCodes.Status409Conflict),
        _ => Results.Ok(decision.Proposal)
    };

    private static IResult Failed(string problem) => Results.Json(new Decision(null, problem), statusCode: StatusCodes.Status502BadGateway);
}
