using System.Text.Json;
using System.Text.Json.Serialization;
using FoodLabel.Content;

namespace FoodLabel.McpServer.Runs;

public enum RunStatus
{
    /// <summary>agent 正在工作。只有这时它能调用工具。</summary>
    Running,
    /// <summary>停下来等人批准。</summary>
    Waiting,
    Finished,
    /// <summary>出错、超时或到了上限，不能继续，可以重新运行。</summary>
    Failed,
    /// <summary>agent 重启过，进度没有了，可以重新运行。</summary>
    Lost
}

/// <summary>交给 agent 的变更，格式和变更文件相同。编号和原因由代码生成，不用访客写的文字。</summary>
public sealed record RunChange(string Id, string Product, string Reason, FormulaChange Changes)
{
    /// <summary>产品和变更数据都相同，就是同一个变更。</summary>
    public bool IsSame(RunChange other) => Product == other.Product && Changes == other.Changes;

    /// <summary>和现在相同的数值会去掉，所以多填一个没变的字段，仍然是同一个变更。</summary>
    public static RunChange Create(Product product, FormulaChange given)
    {
        List<(string Id, string Text)> changed = [];
        decimal? Keep(decimal? value, decimal current, string id, string name, string unit)
        {
            if (value is not { } v || v == current) return null;
            changed.Add((id, $"{name} {current:0.##} → {v:0.##} {unit}"));
            return v;
        }

        var sodium = Keep(given.SodiumMilligrams, product.SodiumMilligrams, "sodium", "Sodium", "mg");
        var unrounded = Keep(given.UnroundedSodiumMilligrams, product.UnroundedSodiumMilligrams, "sodium", "Unrounded sodium", "mg");
        if (sodium is not null && unrounded is not null) changed.RemoveAt(1); // 说明里写标示的数值就够了
        var changes = new FormulaChange(
            Keep(given.SaturatedFatGrams, product.SaturatedFatGrams, "saturated-fat", "Saturated fat", "g"),
            Keep(given.TransFatGrams, product.TransFatGrams, "trans-fat", "Trans fat", "g"),
            Keep(given.SugarsGrams, product.SugarsGrams, "sugars", "Sugars", "g"),
            sodium, unrounded,
            Keep(given.CalciumMilligrams, product.CalciumMilligrams, "calcium", "Calcium", "mg"),
            given.Ingredients is { } list && list != product.Ingredients ? list : null);
        if (changes.Ingredients is not null) changed.Add(("ingredients", DescribeIngredients(product.Ingredients, changes.Ingredients)));
        return new(string.Join('-', changed.Select(c => c.Id).Prepend(product.Id)), product.Id, string.Join("; ", changed.Select(c => c.Text)), changes);
    }

    private static string DescribeIngredients(Localized<string> before, Localized<string> after)
    {
        var (old, now) = (IngredientList.Split(before) ?? [], IngredientList.Split(after) ?? []);
        string Names(string verb, IEnumerable<IngredientItem> items) => string.Join(", ", items.Select(i => i.English)) is { Length: > 0 } names ? $"{verb}: {names}" : "";
        return string.Join("; ", new[] { Names("Added", now.Except(old)), Names("Removed", old.Except(now)) }.Where(t => t != ""));
    }
}

/// <summary>agent 做完的一步，显示在页面上。</summary>
/// <param name="Full">连同模型看到的和回答的全部内容，比较大，所以要看时才单独取。</param>
public sealed record RunStep(DateTimeOffset At, string By, string Text, int? Tokens, [property: JsonIgnore] AgentStep Full);

/// <summary>一次运行。每次改变都换成新的一份，所以读的人不会看到改了一半的内容。</summary>
/// <param name="Id">随机编号，也是 agent 调用工具时带的编号。</param>
/// <param name="Proposals">这次运行提出的建议。</param>
/// <param name="Problem">没有完成的原因，给访客看。</param>
/// <param name="Handled">上一次继续时已经处理过的建议。</param>
public sealed record Run(
    Guid Id,
    RunChange Change,
    DateTimeOffset CreatedAt,
    RunStatus Status,
    IReadOnlyList<RunStep> Steps,
    IReadOnlyList<Guid> Proposals,
    [property: JsonIgnore] IReadOnlyList<Guid> Handled,
    JsonElement? Report = null,
    string? Problem = null) : IRecord
{
    [JsonIgnore] public bool IsOpen => Status is RunStatus.Running or RunStatus.Waiting;
}
