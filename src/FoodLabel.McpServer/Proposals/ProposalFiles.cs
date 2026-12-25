using System.Collections.Concurrent;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FoodLabel.McpServer.Proposals;

/// <summary>每条建议存成一个 JSON 文件，server 重启后还在。</summary>
public sealed class ProposalFiles
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _folder;
    private readonly ConcurrentDictionary<Guid, Proposal> _all;

    public ProposalFiles(string folder)
    {
        _folder = Directory.CreateDirectory(folder).FullName;
        _all = new(Directory.GetFiles(_folder, "*.json")
            .Select(f => JsonSerializer.Deserialize<Proposal>(File.ReadAllText(f), Options)!).ToDictionary(p => p.Id));
    }

    public IReadOnlyList<Proposal> All => _all.Values.OrderBy(p => p.CreatedAt).ToList();

    public Proposal? Find(Guid id) => _all.GetValueOrDefault(id);

    public Proposal Save(Proposal proposal)
    {
        // 先写临时文件再改名，中途断电也不会留下半个文件。
        var path = Path.Combine(_folder, $"{proposal.Id}.json");
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(proposal, Options));
        File.Move(path + ".tmp", path, overwrite: true);
        return _all[proposal.Id] = proposal;
    }
}
