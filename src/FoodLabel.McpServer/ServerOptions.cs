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

    /// <summary>Content Management API 的 token，能写入。只在人批准或撤销时使用。</summary>
    [Required(ErrorMessage = "缺少 Contentful:ManagementToken")]
    public string ManagementToken { get; set; } = "";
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

/// <summary>仓库里的文件。只有原文和向量缓存；data/expected 是评分用的答案，server 不能读。</summary>
public sealed class RepositoryFiles(string root)
{
    public string Root { get; } = root;

    public string Sources { get; } = Path.Combine(root, "docs", "sources", "2026-12-24");

    public string EmbeddingCache { get; } = Path.Combine(root, "eval", "retrieval", "cache", "text-embedding-3-small.bin");

    public string Proposals { get; } = Path.Combine(root, ".proposals");

    public static RepositoryFiles Find(string startFolder)
    {
        for (var dir = new DirectoryInfo(startFolder); dir is not null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "docs", "sources", "2026-12-24"))) return new RepositoryFiles(dir.FullName);
        throw new DirectoryNotFoundException("找不到 docs/sources/2026-12-24");
    }
}
