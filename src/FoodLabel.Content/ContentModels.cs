using System.Text.Json.Serialization;
using FoodLabel.Rules;

namespace FoodLabel.Content;

// data/products/*.json 的结构。字段和 Contentful 的 content type 一一对应。

public sealed record Localized<T>(
    [property: JsonPropertyName("en-CA")] T English,
    [property: JsonPropertyName("fr-CA")] T French);

public enum ProductCategory { Soup, Cereal, SnackBar, Yogurt, FrozenEntree }

public enum PageType { Product, Recipe }

public sealed record Product(
    string Id,
    string Sku,
    ProductCategory Category,
    Localized<string> Name,
    Localized<string> Ingredients,
    Localized<string> AllergenStatement,
    IntendedConsumer IntendedFor,
    bool IsMainDish,
    bool IsPrepackagedMeal,
    bool ReferenceAmountIsForPreparedFoodOnly,
    decimal ServingSizeValue,
    string ServingSizeUnit,
    string ReferenceAmountItem,
    decimal ReferenceAmountValue,
    string ReferenceAmountUnit,
    decimal SaturatedFatGrams,
    decimal TransFatGrams,
    decimal SugarsGrams,
    decimal SodiumMilligrams,
    decimal UnroundedSodiumMilligrams,
    decimal CalciumMilligrams,
    IReadOnlyList<Nutrient> FrontSymbolNutrients,
    Localized<IReadOnlyList<string>> FrontClaims);

public sealed record Page(
    string Id, PageType PageType, IReadOnlyList<string> Products, Localized<string> Title, Localized<string> Body);

public sealed record PromoCopy(
    string Id, string Product, string Channel, Localized<string> Headline, Localized<string> Body);

/// <summary>一个 JSON 文件：一个产品，加上它的页面和宣传文案。</summary>
public sealed record ProductFile(Product Product, IReadOnlyList<Page> Pages, IReadOnlyList<PromoCopy> Promos);
