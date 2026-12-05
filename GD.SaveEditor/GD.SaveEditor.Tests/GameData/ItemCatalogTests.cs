using GD.SaveEditor.Services.GameData.Items;
using GD.SaveEditor.Tests.Support;

namespace GD.SaveEditor.Tests.GameData;

public sealed class ItemCatalogTests
{
    private const string Relic = "records/test/relic.dbr";
    private const string Table = "records/test/relic_bonuses.dbr";
    private const string BonusA = "records/test/bonus_a.dbr";
    private const string BonusB = "records/test/bonus_b.dbr";

    private static FakeGameItems CreateItems()
    {
        var items = new FakeGameItems();
        items.Add(Relic, "Test relic", $$"""{ "bonusTableName": "{{Table}}" }""", "ItemArtifact");
        items.Add(Table, null, $$"""
            {
              "randomizerName1": "{{BonusA}}",
              "randomizerName2": ["{{BonusB}}", "{{BonusA}}"],
              "randomizerWeight1": 10
            }
            """);
        items.Add(BonusA, "Bonus A");
        items.Add(BonusB, "Bonus B");
        return items;
    }

    [Fact]
    public void GetCompletionBonuses_ListsTheBonusTableOnce()
    {
        var catalog = new ItemCatalog(CreateItems());

        var bonuses = catalog.GetCompletionBonuses(Relic);

        Assert.Equal(["Bonus A", "Bonus B"], bonuses.Select(b => b.Name));
        Assert.All(bonuses, b => Assert.Equal(ItemPartKind.CompletionBonus, b.Kind));
    }

    [Fact]
    public void GetCompletionBonuses_IsReadOncePerRecord()
    {
        var items = CreateItems();
        var catalog = new ItemCatalog(items);

        var first = catalog.GetCompletionBonuses(Relic);
        var lookups = items.Lookups;

        // The builder asks on every selection and search: the same list comes back without new lookups.
        Assert.Same(first, catalog.GetCompletionBonuses(Relic));
        Assert.Same(first, catalog.GetCompletionBonuses(Relic.Replace('/', '\\')));
        Assert.Equal(lookups, items.Lookups);
    }

    [Fact]
    public void GetCompletionBonuses_IsEmptyWithoutABonusTable()
    {
        var items = CreateItems();
        items.Add("records/test/plain.dbr", "Plain");
        var catalog = new ItemCatalog(items);

        Assert.Empty(catalog.GetCompletionBonuses("records/test/plain.dbr"));
        Assert.Empty(catalog.GetCompletionBonuses("records/test/missing.dbr"));
    }
}
