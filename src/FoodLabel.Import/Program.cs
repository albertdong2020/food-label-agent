using System.Text;
using FoodLabel.Content;
using FoodLabel.Import;

Console.OutputEncoding = Encoding.UTF8;

// 用法：dotnet run --project src/FoodLabel.Import            只预览
//       dotnet run --project src/FoodLabel.Import -- --apply 确认后写入
if (args.Except(["--apply"]).Any())
{
    Console.Error.WriteLine("只支持一个参数：--apply");
    return 1;
}

var spaceId = Environment.GetEnvironmentVariable("CONTENTFUL_SPACE_ID");
var token = Environment.GetEnvironmentVariable("CONTENTFUL_MANAGEMENT_TOKEN");
var environmentId = Environment.GetEnvironmentVariable("CONTENTFUL_ENVIRONMENT") is { Length: > 0 } e ? e : "master";
var productsFolder = Path.Combine("data", "products");

if (string.IsNullOrWhiteSpace(spaceId) || string.IsNullOrWhiteSpace(token))
{
    Console.Error.WriteLine("请先设置环境变量 CONTENTFUL_SPACE_ID 和 CONTENTFUL_MANAGEMENT_TOKEN");
    return 1;
}
if (!Directory.Exists(productsFolder))
{
    Console.Error.WriteLine("找不到 data/products，请在仓库根目录运行");
    return 1;
}

try
{
    using var http = new HttpClient();
    var client = new ContentfulClient(http, spaceId.Trim(), environmentId, token.Trim());
    var importer = new Importer(client, EntrySource.Load(productsFolder));

    var plan = await importer.PlanAsync();
    Print(plan);

    if (plan.Problems.Count > 0) return 1;
    if (plan.NothingToDo)
    {
        Console.WriteLine("已经和仓库一致，不用写入。");
        return 0;
    }
    if (!args.Contains("--apply"))
    {
        Console.WriteLine($"这是预览，写入次数：{client.Writes}。确认无误后，加上 -- --apply 再运行。");
        return 0;
    }

    Console.Write($"要写入并发布到 \"{plan.SpaceName}\"。请输入 space 的名称确认：");
    if (Console.ReadLine()?.Trim() != plan.SpaceName)
    {
        Console.WriteLine("名称不对，没有写入。");
        return 1;
    }

    var total = plan.Changes.Count(c => c.Change != Change.Unchanged);
    var done = 0;
    await importer.ApplyAsync(plan, c => Console.WriteLine($"{++done}/{total} {c.Id}"));

    // 重新读取，确认真的一致，不只相信写入时的返回值。
    var check = await importer.PlanAsync();
    Print(check);
    Console.WriteLine(check.NothingToDo ? "完成：全部和仓库一致，并且已发布。" : "写入后仍有不一致，请把上面的结果发给我看。");
    return check.NothingToDo ? 0 : 1;
}
catch (Exception ex) when (ex is ContentfulException or HttpRequestException or InvalidDataException or TaskCanceledException)
{
    Console.Error.WriteLine(ex.Message);
    Console.Error.WriteLine("可以直接重新运行：已经写好的不会重复写。");
    return 1;
}

void Print(ImportPlan plan)
{
    Console.WriteLine($"Space：{plan.SpaceName}，environment：{environmentId}");
    foreach (var (collection, name) in new[] { (Importer.ContentTypes, "content type"), (Importer.Entries, "内容") })
        Console.WriteLine($"  {name}：新建 {plan.Count(collection, Change.Create)}，更新 {plan.Count(collection, Change.Update)}，不变 {plan.Count(collection, Change.Unchanged)}");

    var updates = plan.Changes.Where(c => c.Change == Change.Update).Select(c => c.Id).ToList();
    if (updates.Count > 0) Console.WriteLine($"  会用仓库的内容覆盖：{string.Join(", ", updates)}");
    if (plan.ExtraEntries.Count > 0) Console.WriteLine($"  仓库里没有、不会动的条目：{string.Join(", ", plan.ExtraEntries)}");
    foreach (var problem in plan.Problems) Console.WriteLine($"  问题：{problem}");
}
