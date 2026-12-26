using FoodLabel.McpServer.Proposals;

namespace FoodLabel.McpServer.CompanyRules;

public sealed record NewRule(RuleLanguage Language, string Text);

/// <summary>给人用的：看、添加、确认、拒绝、停用。每个请求都要带批准人的密钥，和批准建议时相同。</summary>
public static class CompanyRuleEndpoints
{
    public static void MapCompanyRules(this WebApplication app)
    {
        var group = app.MapGroup("/company-rules").RequireApprovalKey();

        group.MapGet("/", (MainWorkspace main) => main.Workspace.Rules.All);
        group.MapPost("/", (NewRule rule, MainWorkspace main) =>
        {
            try
            {
                return ToResult(main.Workspace.Rules.Add(rule.Language, rule.Text));
            }
            catch (InvalidRuleException ex)
            {
                return Results.Json(new RuleDecision(null, ex.Message), statusCode: StatusCodes.Status400BadRequest);
            }
        });
        group.MapPost("/{id:guid}/approve", (Guid id, MainWorkspace main) => ToResult(main.Workspace.Rules.Approve(id)));
        group.MapPost("/{id:guid}/reject", (Guid id, MainWorkspace main) => ToResult(main.Workspace.Rules.Reject(id)));
        group.MapPost("/{id:guid}/disable", (Guid id, MainWorkspace main) => ToResult(main.Workspace.Rules.Disable(id)));
    }

    private static IResult ToResult(RuleDecision decision) => decision switch
    {
        { Problem: null } => Results.Ok(decision.Rule),
        { Rule: null, Problem: "This rule does not exist" } => Results.Json(decision, statusCode: StatusCodes.Status404NotFound),
        _ => Results.Json(decision, statusCode: StatusCodes.Status409Conflict)
    };
}
