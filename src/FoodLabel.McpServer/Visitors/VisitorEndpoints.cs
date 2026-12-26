using System.Security.Cryptography;
using System.Text;
using FoodLabel.McpServer.Limits;
using FoodLabel.McpServer.Notices;
using FoodLabel.McpServer.Proposals;
using FoodLabel.McpServer.Runs;

namespace FoodLabel.McpServer.Visitors;

/// <param name="CsrfToken">页面每次改数据时，要放在 X-Csrf-Token 请求头里。</param>
public sealed record VisitorSession(string CsrfToken, DateTimeOffset ExpiresAt);

/// <summary>给演示页面用的接口。访客只能看到和处理自己的建议。</summary>
public static class VisitorEndpoints
{
    // __Host- 开头时，浏览器会强制要求 Secure、Path=/，而且不能分给子网域。
    public const string CookieName = "__Host-visitor";
    public const string CsrfHeader = "X-Csrf-Token";
    public const int MaxReasonLength = 300;

    public static void MapVisitors(this WebApplication app)
    {
        var api = app.MapGroup("/api").AddEndpointFilter(RequireSameSite);

        api.MapPost("/visitor", (HttpContext http, VisitorRegistry visitors, UsageLimiter limiter) =>
        {
            if (visitors.Authenticate(http.Request.Cookies[CookieName]) is { } existing) return Results.Ok(ToSession(existing));
            if (limiter.TryAddVisitor(http.Connection.RemoteIpAddress) is { } wait)
            {
                SetRetryAfter(http, wait);
                return Problem("Too many sessions were started from your network. Please try again in a few minutes.", StatusCodes.Status429TooManyRequests);
            }
            if (visitors.Create() is not var (visitor, cookie))
                return Problem("Too many visitors are using the demo right now. Please try again later.", StatusCodes.Status503ServiceUnavailable);

            http.Response.Cookies.Append(CookieName, cookie, new CookieOptions
            {
                HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict, Path = "/", MaxAge = VisitorRegistry.Lifetime, IsEssential = true
            });
            return Results.Ok(ToSession(visitor));
        });

        var own = api.MapGroup("").AddEndpointFilter(RequireCredential);
        own.MapGet("/visitor", (HttpContext http) => ToSession(Visitor(http)));

        own.MapRuns();
        own.MapNotices();

        var proposals = own.MapGroup("/proposals");
        proposals.MapGet("/", (HttpContext http) => Visitor(http).Workspace.Proposals.All);
        proposals.MapPost("/{id:guid}/approve", (Guid id, HttpContext http) => DecisionResults.RunAsync(() => Visitor(http).Workspace.Proposals.ApproveAsync(id)));
        proposals.MapPost("/{id:guid}/undo", (Guid id, HttpContext http) => DecisionResults.RunAsync(() => Visitor(http).Workspace.Proposals.UndoAsync(id)));
        proposals.MapPost("/{id:guid}/reject", async (Guid id, Rejection? body, HttpContext http) => body?.Reason?.Length > MaxReasonLength
            ? Problem($"The reason can have at most {MaxReasonLength} characters.", StatusCodes.Status400BadRequest)
            : await DecisionResults.RunAsync(() => Visitor(http).Workspace.Proposals.RejectAsync(id, body?.Reason)));
    }

    /// <summary>会改变数据的请求，一定要从这个网站自己的页面发出。浏览器会自动加上 Origin，网页的程序改不了。</summary>
    private static async ValueTask<object?> RequireSameSite(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        http.Response.Headers.CacheControl = "no-store";
        return HttpMethods.IsGet(http.Request.Method) || IsSameSite(http.Request)
            ? await next(context) : Problem("This request did not come from this site.", StatusCodes.Status403Forbidden);
    }

    private static bool IsSameSite(HttpRequest request) =>
        Uri.TryCreate(request.Headers.Origin, UriKind.Absolute, out var origin)
        && (origin.Scheme == Uri.UriSchemeHttps || origin.IsLoopback)
        && string.Equals(origin.Authority, request.Host.Value, StringComparison.OrdinalIgnoreCase);

    private static async ValueTask<object?> RequireCredential(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        if (http.RequestServices.GetRequiredService<VisitorRegistry>().Authenticate(http.Request.Cookies[CookieName]) is not { } visitor)
            return Problem("Your session has ended. Please start again.", StatusCodes.Status401Unauthorized);
        if (!HttpMethods.IsGet(http.Request.Method) && !IsSame(http.Request.Headers[CsrfHeader].ToString(), visitor.CsrfToken))
            return Problem("This request could not be verified. Please reload the page.", StatusCodes.Status403Forbidden);

        http.Items[typeof(Visitor)] = visitor;
        return await next(context);
    }

    internal static Visitor Visitor(HttpContext http) => (Visitor)http.Items[typeof(Visitor)]!;

    private static VisitorSession ToSession(Visitor visitor) => new(visitor.CsrfToken, visitor.ExpiresAt);

    private static bool IsSame(string given, string expected) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(expected));

    internal static void SetRetryAfter(HttpContext http, TimeSpan wait) =>
        http.Response.Headers.RetryAfter = ((int)Math.Ceiling(wait.TotalSeconds)).ToString();

    internal static IResult Problem(string problem, int status) => Results.Json(new { problem }, statusCode: status);
}
