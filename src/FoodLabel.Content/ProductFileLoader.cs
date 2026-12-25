using System.Text.Json;
using System.Text.Json.Serialization;

namespace FoodLabel.Content;

public static class ProductFileLoader
{
    /// <summary>严格读取：多了字段、少了字段、该有值的是 null，都直接报错。</summary>
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        NumberHandling = JsonNumberHandling.Strict,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    public static IReadOnlyList<ProductFile> LoadFolder(string folder) =>
        Directory.GetFiles(folder, "*.json").Order(StringComparer.Ordinal).Select(Load).ToList();

    private static ProductFile Load(string path)
    {
        try
        {
            var file = JsonSerializer.Deserialize<ProductFile>(File.ReadAllText(path), Options)
                ?? throw new JsonException("文件内容是 null");

            return file.Product.Id == Path.GetFileNameWithoutExtension(path)
                ? file
                : throw new JsonException($"文件名和产品 ID 不同：{file.Product.Id}");
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"{Path.GetFileName(path)}：{e.Message}", e);
        }
    }
}
