namespace FoodLabel.McpServer.Pages;

/// <summary>提供做好的页面（在 src/Web 里运行 npm run build，结果放进 wwwroot）。</summary>
public static class PageFiles
{
    // 只能用本站的脚本和样式，也不能被别的网站放进 iframe。万一有 HTML 混进页面，也运行不了。
    private const string ContentSecurityPolicy = "default-src 'self'; img-src 'self' data:; object-src 'none'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'";

    public static void UsePages(this WebApplication app)
    {
        app.Use((context, next) =>
        {
            var headers = context.Response.Headers;
            headers.ContentSecurityPolicy = ContentSecurityPolicy;
            headers.XContentTypeOptions = "nosniff";
            headers["Referrer-Policy"] = "no-referrer";
            return next(context);
        });

        if (!Directory.Exists(app.Environment.WebRootPath)) return; // 没有做页面，例如只跑 eval 或测试
        // 每个产品的网址都用同一个页面，页面自己看网址里是哪个产品。
        app.Use((context, next) =>
        {
            if (context.Request.Path.StartsWithSegments("/products", out var rest) && rest.Value!.Trim('/') is { Length: > 0 } id && !id.Contains('/') && !id.Contains('.'))
                context.Request.Path = "/products/index.html";
            return next(context);
        });
        app.UseDefaultFiles();
        app.UseStaticFiles(new StaticFileOptions
        {
            // Vite 在 /assets 的文件名里放了 hash，内容不会变；其他文件每次都要问有没有新的。
            OnPrepareResponse = c => c.Context.Response.Headers.CacheControl =
                c.Context.Request.Path.StartsWithSegments("/assets") ? "public, max-age=31536000, immutable" : "no-cache"
        });
    }
}
