namespace FoodLabel.Rules.Tests;

/// <summary>依据 B.01.010.1(2)、(6)、(7)。例子是自编的。</summary>
public class AllergenSourcesTests
{
    [Theory]
    [InlineData(AllergenSource.Milk, "Whey powder", "Poudre de lactosérum", false, false)]
    [InlineData(AllergenSource.Milk, "Whey powder (milk)", "Lactosérum (lait)", true, true)]
    [InlineData(AllergenSource.Milk, "Coconut milk", "Lait de coco", false, false)]
    [InlineData(AllergenSource.Milk, "Buttermilk", "Babeurre", false, false)]
    [InlineData(AllergenSource.Eggs, "Eggplant", "Aubergine", false, false)]
    [InlineData(AllergenSource.Mustard, "Contains: Mustard", "Contient : Blé", true, false)]
    [InlineData(AllergenSource.Walnuts, "Walnuts", "Noix de cajou", true, false)]
    [InlineData(AllergenSource.Walnuts, "Walnut", "Noix", true, true)]
    [InlineData(AllergenSource.Eggs, "Egg yolk", "Jaune d’œuf", true, true)]
    public void Finds_the_official_name(AllergenSource source, string english, string french, bool inEnglish, bool inFrench)
    {
        var check = AllergenSources.Check(source, [english], [french]);
        Assert.Equal((inEnglish, inFrench), (check.ShownInEnglish, check.ShownInFrench));
        Assert.NotEmpty(check.Citations);
    }

    [Fact]
    public void Seafood_needs_a_person() => Assert.Null(AllergenSources.Check(AllergenSource.Fish, ["Fish"], ["Poisson"]).ShownInEnglish);
}
