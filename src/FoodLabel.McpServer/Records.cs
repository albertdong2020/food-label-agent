using System.Collections.Concurrent;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FoodLabel.McpServer;

public interface IRecord
{
    Guid Id { get; }
    DateTimeOffset CreatedAt { get; }
}

/// <summary>一组记录（修改建议或公司规定）存在哪里。访客的只放内存，Albert 的存成文件。</summary>
public class MemoryRecords<T> where T : class, IRecord
{
    private readonly ConcurrentDictionary<Guid, T> _all = new();

    public IReadOnlyList<T> All => _all.Values.OrderBy(r => r.CreatedAt).ToList();

    public T? Find(Guid id) => _all.GetValueOrDefault(id);

    public virtual T Save(T record) => _all[record.Id] = record;
}

/// <summary>每条记录另外存成一个 JSON 文件，server 重启后还在。</summary>
public sealed class FileRecords<T> : MemoryRecords<T> where T : class, IRecord
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _folder;

    public FileRecords(string folder)
    {
        _folder = Directory.CreateDirectory(folder).FullName;
        foreach (var file in Directory.GetFiles(_folder, "*.json"))
            base.Save(JsonSerializer.Deserialize<T>(File.ReadAllText(file), Options)!);
    }

    public override T Save(T record)
    {
        // 先写临时文件再改名，中途断电也不会留下半个文件。
        var path = Path.Combine(_folder, $"{record.Id}.json");
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(record, Options));
        File.Move(path + ".tmp", path, overwrite: true);
        return base.Save(record);
    }
}
