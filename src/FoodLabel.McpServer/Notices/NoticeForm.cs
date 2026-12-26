using System.ComponentModel;

namespace FoodLabel.McpServer.Notices;

public enum NoticeNutrient { SaturatedFat, TransFat, Sugars, Sodium, Calcium }

public enum NoticeBasis { PerServing, Per100, Other, NotStated }

public enum NoticeAction { Add, Remove }

// ---- 模型读到的，都是从通知里抄的原话。格式和 agent/food_label_agent/answers.py 的 NoticeReading 相同。 ----

/// <param name="Old">通知里写的旧值，没写就是空的。</param>
/// <param name="Stated">通知里说明按什么算的原话，例如 "per serving"。</param>
public sealed record ReadValue(NoticeNutrient Nutrient, string Old, string New, NoticeBasis Basis, string Stated, string Quote);

public sealed record ReadIngredient(NoticeAction Action, string Name, string Quote);

public sealed record NoticeReading(
    [property: Description("True if the text announces a change to the formula or label data of a food product.")] bool Notice,
    [property: Description("Names or codes of the products that change, copied from the text.")] IReadOnlyList<string> Products,
    IReadOnlyList<ReadValue> Values,
    IReadOnlyList<ReadIngredient> Ingredients,
    [property: Description("Sentences about any other change to the product.")] IReadOnlyList<string> Others);

// ---- 核对以后，给人看的表单。Problem 有内容，就是留空了，要人填。 ----

/// <param name="Id">null 表示要人选。</param>
public sealed record FormProduct(string? Id, string? Name, string? Problem);

/// <param name="Value">取整后的数值。</param>
/// <param name="Unrounded">取整前的数值，只有钠用得到。</param>
/// <param name="Quote">通知里的原话。</param>
/// <param name="Note">填好了，但人应该知道的事，例如假设。</param>
public sealed record FormValue(NoticeNutrient Nutrient, decimal? Value, decimal? Unrounded, string Quote, string? Problem, string? Note);

/// <param name="Id">加的：data/ingredients.json 的编号。去掉的：英语配料表里的那一项。null 表示要人处理。</param>
public sealed record FormIngredient(string? Id, string? English, string? French, string Quote, string? Problem);

/// <param name="IsNotice">false 就不继续，Message 说明原因。</param>
/// <param name="NotHandled">流程不支持的变更，原话。</param>
public sealed record NoticeForm(
    bool IsNotice, string? Message, FormProduct? Product, IReadOnlyList<FormValue> Values,
    IReadOnlyList<FormIngredient> Add, IReadOnlyList<FormIngredient> Remove, IReadOnlyList<string> NotHandled);
