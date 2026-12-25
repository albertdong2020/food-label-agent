using System.Text;
using FoodLabel.Retrieval;
using FoodLabel.RetrievalEval;

Console.OutputEncoding = Encoding.UTF8;

// 用法：dotnet run --project src/FoodLabel.RetrievalEval                  调整组，列出没找到的题
//       dotnet run --project src/FoodLabel.RetrievalEval -- --validation  验证组，只显示汇总分数
if (args.Except(["--validation"]).Any())
{
    Console.Error.WriteLine("只支持一个参数：--validation");
    return 1;
}
var validation = args.Contains("--validation");
var sources = Path.Combine("docs", "sources", "2026-12-24");
var questionsFile = Path.Combine("eval", "retrieval", "questions.json");
if (!Directory.Exists(sources) || !File.Exists(questionsFile))
{
    Console.Error.WriteLine("找不到原文或题目，请在仓库根目录运行");
    return 1;
}

const int maxLength = 1200;
var passages = PassageBuilder.LoadFolder(sources, maxLength);
var group = validation ? "validation" : "tuning";
var questions = Evaluation.LoadQuestions(questionsFile).Where(q => q.Group == group).ToList();

Console.WriteLine($"关键词（BM25），每段最多 {maxLength} 字符，{passages.Count} 段；{group} 组 {questions.Count} 题");
var results = await Evaluation.RunAsync(new KeywordSearch(passages), questions);

Print("全部", results);
foreach (var language in results.GroupBy(r => r.Question.Language)) Print(language.Key.ToString(), [.. language]);
if (validation) return 0; // 验证组不看细节，免得照着它改

foreach (var type in results.GroupBy(r => r.Question.Type)) Print(type.Key, [.. type]);

Console.WriteLine("\n没找到的题：");
foreach (var miss in results.Where(r => !r.Found))
{
    Console.WriteLine($"  {miss.Question.Id} [{miss.Question.Type}] {miss.Question.Text}");
    Console.WriteLine($"      答案：{string.Join("; ", miss.Question.Answers)}（{(miss.Rank == 0 ? $"前 {Evaluation.Depth} 段里没有" : $"排第 {miss.Rank}")}）");
    Console.WriteLine($"      前 5：{string.Join("; ", miss.TopReferences)}");
}
return 0;

static void Print(string name, IReadOnlyCollection<QuestionResult> results) =>
    Console.WriteLine($"  {name,-12} 前 5 找到 {results.Count(r => r.Found),2}/{results.Count,-2} = {Evaluation.HitRate(results),5:F1}%   MRR {Evaluation.MeanReciprocalRank(results):F2}");
