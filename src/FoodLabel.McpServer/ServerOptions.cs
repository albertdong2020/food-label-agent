using System.ComponentModel.DataAnnotations;

namespace FoodLabel.McpServer;

public sealed class ContentfulOptions
{
    [Required(ErrorMessage = "缺少 Contentful:SpaceId")]
    public string SpaceId { get; set; } = "";

    public string Environment { get; set; } = "master";

    /// <summary>Content Delivery API 的 token，只能读已发布的内容。</summary>
    [Required(ErrorMessage = "缺少 Contentful:DeliveryToken")]
    public string DeliveryToken { get; set; } = "";

    /// <summary>Content Management API 的 token，能写入。只在人批准或撤销时使用。线上不用填，见 SiteOptions。</summary>
    public string ManagementToken { get; set; } = "";
}

/// <summary>放到网上时的设置。</summary>
public sealed class SiteOptions
{
    /// <summary>
    /// true：只有访客的接口，不开放旧的批准接口，不能写 Contentful，/mcp 只在本机的 McpPort 上。
    /// false：在自己的电脑上用，全部接口都在同一个端口。
    /// </summary>
    public bool Public { get; set; }

    /// <summary>页面和 API 用的端口。</summary>
    public int Port { get; set; } = 8080;

    /// <summary>MCP 用的端口，只有同一台机器能连。</summary>
    public int McpPort { get; set; } = 5190;
}

public sealed class LimitOptions
{
    /// <summary>所有访客合计，每天最多用多少 token。</summary>
    [Range(0, 10_000_000)]
    public int DailyTokens { get; set; } = 200_000;

    /// <summary>当天的用量存在哪个文件夹。线上一定要填，而且要在 /home 里，否则重启后会从 0 算起。</summary>
    public string Folder { get; set; } = "";
}

public sealed class AgentOptions
{
    /// <summary>Python 的服务在哪里。只在同一台机器里连。</summary>
    public string Url { get; set; } = "http://127.0.0.1:8000";
}

public sealed class ContentOptions
{
    /// <summary>不填就读 Contentful。填了就改读这个文件夹里的产品，相对路径从仓库根目录算起。只给 eval 用。</summary>
    public string Folder { get; set; } = "";
}

public sealed class ApprovalOptions
{
    /// <summary>批准人的密钥。agent 不能知道它。</summary>
    [Required(ErrorMessage = "缺少 Approval:Key")]
    [MinLength(32, ErrorMessage = "Approval:Key 至少要 32 个字符")]
    public string Key { get; set; } = "";
}

public sealed class ProposalOptions
{
    /// <summary>修改建议存在哪个文件夹；不填就用仓库里的 .proposals。</summary>
    public string Folder { get; set; } = "";
}

public sealed class AzureOpenAIOptions
{
    [Required(ErrorMessage = "缺少 AzureOpenAI:Endpoint")]
    public string Endpoint { get; set; } = "";

    public string EmbeddingDeployment { get; set; } = "embed-small";
}

/// <summary>仓库里的文件。只有原文、向量缓存、产品、配料清单和示例通知；data/expected、data/notices 有评分用的答案，server 不能读。</summary>
public sealed class RepositoryFiles(string root)
{
    public string Root { get; } = root;

    public string Sources { get; } = Path.Combine(root, "docs", "sources", "2026-12-24");

    public string EmbeddingCache { get; } = Path.Combine(root, "eval", "retrieval", "cache", "text-embedding-3-small.bin");

    /// <summary>可以加进配方的新配料。</summary>
    public string Ingredients { get; } = Path.Combine(root, "data", "ingredients.json");

    /// <summary>给访客选的示例通知。</summary>
    public string SampleNotices { get; } = Path.Combine(root, "data", "sample-notices.json");

    /// <summary>导入 Contentful 时用的产品。线上读不到 Contentful 时用它。</summary>
    public string Products { get; } = Path.Combine(root, "data", "products");

    public string Proposals { get; } = Path.Combine(root, ".proposals");

    public static RepositoryFiles Find(string startFolder)
    {
        for (var dir = new DirectoryInfo(startFolder); dir is not null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "docs", "sources", "2026-12-24"))) return new RepositoryFiles(dir.FullName);
        throw new DirectoryNotFoundException("找不到 docs/sources/2026-12-24");
    }
}
