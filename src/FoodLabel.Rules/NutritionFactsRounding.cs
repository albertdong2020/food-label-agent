namespace FoodLabel.Rules;

/// <summary>营养成分表的取整规则，FDR B.01.401 的表第 4 栏。</summary>
public static class NutritionFactsRounding
{
    /// <summary>第 8 项。小于 5 mg 且符合"无钠"条件时可写 0 mg，这里不处理，因为不影响是否达到门槛。</summary>
    public static decimal SodiumMilligrams(decimal amount) => amount switch
    {
        < 5m => ToMultiple(amount, 1m),
        <= 140m => ToMultiple(amount, 5m),
        _ => ToMultiple(amount, 10m)
    };

    /// <summary>第 4 项。</summary>
    public static decimal SaturatedFatGrams(decimal amount) => amount switch
    {
        < 0.5m => ToMultiple(amount, 0.1m),
        <= 5m => ToMultiple(amount, 0.5m),
        _ => ToMultiple(amount, 1m)
    };

    /// <summary>第 11 项。</summary>
    public static decimal SugarsGrams(decimal amount) =>
        amount < 0.5m ? 0m : ToMultiple(amount, 1m);

    /// <summary>第 6、8、11 项：百分比取整到 1%。</summary>
    public static decimal Percent(decimal percent) => ToMultiple(percent, 1m);

    // 正好在中间时向上取整。官方只写 "nearest multiple"，这是我们的假设，见 docs/decisions.md 第 4 条。
    private static decimal ToMultiple(decimal value, decimal multiple) =>
        Math.Round(value / multiple, 0, MidpointRounding.AwayFromZero) * multiple;
}
