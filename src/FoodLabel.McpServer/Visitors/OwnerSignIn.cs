using FoodLabel.McpServer.Proposals;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;

namespace FoodLabel.McpServer.Visitors;

/// <summary>线上谁能写真正的 Contentful。ClientId 不填，就没有登录，也不建立能写入的 client。</summary>
public sealed class OwnerOptions
{
    public string TenantId { get; set; } = "";
    /// <summary>登录用的应用的编号。</summary>
    public string ClientId { get; set; } = "";
    /// <summary>Albert 的账号在这个租户里的编号。</summary>
    public string ObjectId { get; set; } = "";
}

/// <summary>Albert 在线上的登录，和他的那一份数据。只有从这里拿到的 Workspace 能写真正的 Contentful。</summary>
/// <param name="Sessions">和访客的分开。访客的 cookie 在这里一定找不到。</param>
/// <param name="ContentUrl">Contentful 里条目的网址，后面加上条目的编号。</param>
public sealed record OwnerSessions(VisitorRegistry Sessions, Workspace Workspace, string ContentUrl);

/// <summary>
/// 用 Microsoft 账号登录。由 .NET 自己验证，不看 App Service 加的请求头，因为 Python 容器能伪造它。
/// 登录成功后另发一个随机的凭证，和访客的一样只在内存里，重启后要重新登录。
/// </summary>
public static class OwnerSignIn
{
    public const string Scheme = "owner";
    private const string UnusedScheme = "unused";
    public const string CookieName = "__Host-owner";
    public const string SignInPath = "/owner/sign-in";

    public static void AddOwnerSignIn(this IServiceCollection services, OwnerOptions owner)
    {
        // 登录途中的临时数据用这个密钥加密。默认会不加密地存进 /home，Python 容器读得到，所以只放在内存里。
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddAuthentication().AddCookie(UnusedScheme).AddOpenIdConnect(Scheme, o =>
        {
            o.Authority = $"https://login.microsoftonline.com/{owner.TenantId}/v2.0";
            o.ClientId = owner.ClientId;
            o.ResponseType = "id_token"; // 不用 client secret
            o.ResponseMode = "form_post";
            o.CallbackPath = "/signin-oidc";
            o.Prompt = "select_account";
            o.Scope.Clear();
            o.Scope.Add("openid");
            o.Scope.Add("profile"); // 没有它就没有 oid
            o.MapInboundClaims = false;
            o.SignInScheme = UnusedScheme; // 必填，但用不到：下面自己发凭证
            o.NonceCookie.SecurePolicy = o.CorrelationCookie.SecurePolicy = CookieSecurePolicy.Always;
            o.Events.OnTicketReceived = context =>
            {
                context.HandleResponse();
                // 租户和账号都要对。签名、有效期、发给谁，前面已经检查过。
                if (context.Principal is not { } user || user.FindFirst("tid")?.Value != owner.TenantId || user.FindFirst("oid")?.Value != owner.ObjectId)
                {
                    context.Response.Redirect("/?sign-in=not-owner");
                    return Task.CompletedTask;
                }
                var (_, cookie) = context.HttpContext.RequestServices.GetRequiredService<OwnerSessions>().Sessions.Create()
                    ?? throw new InvalidOperationException("登录太多次");
                context.Response.Cookies.Append(CookieName, cookie, VisitorEndpoints.CookieOptions(VisitorRegistry.Lifetime));
                context.Response.Redirect("/");
                return Task.CompletedTask;
            };
            o.Events.OnRemoteFailure = context =>
            {
                context.HandleResponse();
                context.Response.Redirect("/?sign-in=failed");
                return Task.CompletedTask;
            };
        });
    }

    public static void MapOwnerSignIn(this WebApplication app) =>
        app.MapGet(SignInPath, () => Results.Challenge(new AuthenticationProperties { RedirectUri = "/" }, [Scheme]));

    /// <summary>上次停下时还没有处理的建议，它们的运行已经没有了，所以作废。</summary>
    public static async Task CancelOldAsync(this OwnerSessions owner)
    {
        foreach (var proposal in owner.Workspace.Proposals.All.Where(p => p.Status == ProposalStatus.Pending))
            await owner.Workspace.Proposals.CancelAsync(proposal.Id, "Cancelled: the site was restarted before this suggestion was decided.");
    }
}
