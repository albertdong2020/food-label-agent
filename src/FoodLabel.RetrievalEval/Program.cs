using System.Text;
using FoodLabel.Retrieval;
using FoodLabel.RetrievalEval;

Console.OutputEncoding = Encoding.UTF8;

// 用法（都在仓库根目录，前面是 dotnet run --project src/FoodLabel.RetrievalEval --）：
//   （不加参数）或 keyword   关键词，调整组，列出没找到的题
//   vector、hybrid           同上，换检索方式
//   compare                  三种方式一起比较，调整组
//   加 --validation          验证组，只显示汇总分数。选定检索方式和切块大小后只跑一次
//   加 --small               每段最多 500 字符，默认 1200
string[] modes = ["keyword", "vector", "hybrid"];
var validation = args.Contains("--validation");
var small = args.Contains("--small");
var commands = args.Where(a => a is not ("--validation" or "--small")).DefaultIfEmpty("keyword").ToList();
if (commands is not [var command] || command != "compare" && !modes.Contains(command) || command == "compare" && validation)
{
    Console.Error.WriteLine("参数：keyword、vector、hybrid 或 compare；验证组加 --validation，不能和 compare 一起用；小切块加 --small");
    return 1;
}

var sources = Path.Combine("docs", "sources", "2026-12-24");
var questionsFile = Path.Combine("eval", "retrieval", "questions.json");
if (!Directory.Exists(sources) || !File.Exists(questionsFile))
{
    Console.Error.WriteLine("找不到原文或题目，请在仓库根目录运行");
    return 1;
}

var maxLength = small ? 500 : 1200;
const string model = "text-embedding-3-small";
var passages = PassageBuilder.LoadFolder(sources, maxLength);
var group = validation ? "validation" : "tuning";
var questions = Evaluation.LoadQuestions(questionsFile).Where(q => q.Group == group).ToList();
Console.WriteLine($"每段最多 {maxLength} 字符，{passages.Count} 段；{group} 组 {questions.Count} 题");

try
{
    var keyword = new KeywordSearch(passages);
    if (command == "keyword")
    {
        PrintDetails("keyword", await Evaluation.RunAsync(keyword, questions));
        return 0;
    }

    using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
    var azure = new Lazy<AzureEmbedder>(() => CreateAzureEmbedder(http));
    var embedder = new CachedEmbedder(new LazyEmbedder(azure), Path.Combine("eval", "retrieval", "cache", $"{model}.bin"), model,
        (done, total) => { if (total > 1) Console.WriteLine($"  已算向量 {done}/{total}"); });

    var texts = passages.Select(VectorSearch.EmbeddingText).Concat(questions.Select(q => q.Text)).ToList();
    var missing = embedder.CountMissing(texts);
    if (missing > 0) Console.WriteLine($"需要算 {missing} 个向量，其余已在缓存里");
    await embedder.EmbedAsync(texts);
    if (azure.IsValueCreated) Console.WriteLine($"用了 {azure.Value.TokensUsed:N0} 个 token");

    var vector = await VectorSearch.CreateAsync(passages, embedder);
    var hybrid = new HybridSearch(keyword, vector);

    if (command == "compare")
    {
        var all = new[]
        {
            await Evaluation.RunAsync(keyword, questions), await Evaluation.RunAsync(vector, questions), await Evaluation.RunAsync(hybrid, questions)
        };
        for (var i = 0; i < modes.Length; i++) PrintSummary(modes[i], all[i], byType: true);
        PrintRanks(all);
        return 0;
    }

    PrintDetails(command, await Evaluation.RunAsync(command == "vector" ? vector : hybrid, questions));
    return 0;
}
catch (Exception e) when (e is EmbeddingException or HttpRequestException or TaskCanceledException or UriFormatException)
{
    Console.Error.WriteLine(e.Message);
    Console.Error.WriteLine("可以直接重新运行：算好的向量已经存下来了。");
    return 1;
}

static AzureEmbedder CreateAzureEmbedder(HttpClient http)
{
    var endpoint = Environment.GetEnvironmentVariable("AZURE_OPENAI_ENDPOINT")?.Trim();
    var token = Environment.GetEnvironmentVariable("AZURE_OPENAI_TOKEN")?.Trim();
    var deployment = Environment.GetEnvironmentVariable("AZURE_OPENAI_EMBEDDING_DEPLOYMENT") is { Length: > 0 } d ? d : "embed-small";
    return string.IsNullOrEmpty(endpoint) || string.IsNullOrEmpty(token)
        ? throw new EmbeddingException("请先设置环境变量 AZURE_OPENAI_ENDPOINT 和 AZURE_OPENAI_TOKEN")
        : new AzureEmbedder(http, endpoint, () => Task.FromResult(token), deployment);
}

void PrintDetails(string name, IReadOnlyList<QuestionResult> results)
{
    PrintSummary(name, results, byType: !validation);
    if (validation) return; // 验证组不看细节，免得照着它改

    Console.WriteLine("\n没找到的题：");
    foreach (var miss in results.Where(r => !r.Found))
    {
        Console.WriteLine($"  {miss.Question.Id} [{miss.Question.Type}] {miss.Question.Text}");
        Console.WriteLine($"      答案：{string.Join("; ", miss.Question.Answers)}（{(miss.Rank == 0 ? $"前 {Evaluation.Depth} 段里没有" : $"排第 {miss.Rank}")}）");
        Console.WriteLine($"      前 5：{string.Join("; ", miss.TopReferences)}");
    }
}

static void PrintSummary(string name, IReadOnlyList<QuestionResult> results, bool byType)
{
    Console.WriteLine($"\n{name}");
    PrintLine("全部", results);
    foreach (var language in results.GroupBy(r => r.Question.Language)) PrintLine(language.Key.ToString(), [.. language]);
    if (byType) foreach (var type in results.GroupBy(r => r.Question.Type)) PrintLine(type.Key, [.. type]);
}

static void PrintLine(string name, IReadOnlyCollection<QuestionResult> results) =>
    Console.WriteLine($"  {name,-12} 前 5 找到 {results.Count(r => r.Found),2}/{results.Count,-2} = {Evaluation.HitRate(results),5:F1}%   MRR {Evaluation.MeanReciprocalRank(results):F2}");

// 至少有一种方式没找到的题，看各自把正确条款排在第几。
static void PrintRanks(IReadOnlyList<QuestionResult>[] all)
{
    Console.WriteLine("\n正确条款的名次（- 表示前 20 段里没有）\n  题号   关键词  向量  混合");
    for (var i = 0; i < all[0].Count; i++)
    {
        if (all.All(results => results[i].Found)) continue;
        var ranks = all.Select(results => results[i].Rank == 0 ? "-" : results[i].Rank.ToString()).ToList();
        Console.WriteLine($"  {all[0][i].Question.Id}  {ranks[0],4}  {ranks[1],4}  {ranks[2],4}   [{all[0][i].Question.Type}] {all[0][i].Question.Text}");
    }
}

/// <summary>向量都在缓存里时，不需要 token，所以用到时才创建。</summary>
internal sealed class LazyEmbedder(Lazy<AzureEmbedder> azure) : IEmbedder
{
    public Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts) => azure.Value.EmbedAsync(texts);
}
