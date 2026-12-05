using GD.SaveEditor.Presentation.ViewModels.Characters;
using GD.SaveEditor.Services.Saves.Models;
using GD.SaveEditor.Tests.Support;

namespace GD.SaveEditor.Tests.Presentation;

public sealed class EquipmentSlotViewModelTests
{
    [Fact]
    public void ResolveAll_KeepsTheOrderOfTheItems()
    {
        var items = new FakeGameItems();
        var views = Enumerable.Range(0, 64)
            .Select(i =>
            {
                var record = $"records/items/test/item{i:D2}.dbr";
                items.Add(record, $"Item {i:D2}");
                return new EquipmentSlotViewModel(SaveItem.Create(record, (uint)i + 1), "Item");
            })
            .ToList();

        var actions = EquipmentSlotViewModel.ResolveAll(views, items, new NoIcons());
        foreach (var action in actions)
            action();

        Assert.Equal(views.Count, actions.Count);
        Assert.Equal(Enumerable.Range(0, 64).Select(i => $"Item {i:D2}"), views.Select(v => v.Name));
    }

    [Fact]
    public void ResolveAll_ThrowsTheFirstFailureItself()
    {
        var items = new FakeGameItems { Failure = new IOException("locked") };
        var views = new[] { new EquipmentSlotViewModel(SaveItem.Create("records/items/a.dbr", 1), "Item") };

        // Callers catch IOException and friends: a wrapping AggregateException would get past them.
        var ex = Assert.Throws<IOException>(() => EquipmentSlotViewModel.ResolveAll(views, items, new NoIcons()));
        Assert.Equal("locked", ex.Message);
    }

    [Fact]
    public void ResolveAll_DoesNothingForNoItems()
    {
        Assert.Empty(EquipmentSlotViewModel.ResolveAll([], new FakeGameItems(), new NoIcons()));
    }
}
