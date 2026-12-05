using System.ComponentModel;
using GD.SaveEditor.Presentation.ViewModels.Stash;
using GD.SaveEditor.Services.Saves.Models;
using GD.SaveEditor.Tests.Support;

namespace GD.SaveEditor.Tests.Presentation;

public sealed class MaterialStorageViewModelTests
{
    [Theory]
    [InlineData("1234", 1234)]
    [InlineData("1,234", 1234)]
    [InlineData("1 234", 1234)]
    [InlineData("1 234", 1234)]
    [InlineData("", 0)]
    [InlineData("  ", 0)]
    [InlineData("999999", MaterialStorage.MaxAmount)]
    [InlineData("1000000", null)]
    [InlineData("-5", null)]
    [InlineData("12a", null)]
    public void Material_ParsesTheTypedAmount(string text, int? expected)
    {
        var material = new MaterialViewModel("records/items/materia/compa_a.dbr", 5, isEditable: true) { AmountText = text };

        Assert.Equal(expected, material.Amount);
        Assert.Equal(expected is null, material.HasError);
        Assert.Equal(expected is { } amount && amount != 5, material.IsChanged);
    }

    [Fact]
    public void Material_FollowsTheTextOnEveryChange()
    {
        var material = new MaterialViewModel("records/items/materia/compa_a.dbr", 5, isEditable: true);
        Assert.Equal(5, material.Amount);

        material.AmountText = "7";
        Assert.Equal(7, material.Amount);
        Assert.True(material.IsChanged);

        material.Reset();
        Assert.Equal(5, material.Amount);
        Assert.False(material.IsChanged);
    }

    [Fact]
    public async Task Storage_RaisesItsFlagsOnlyWhenTheyChange()
    {
        var storage = await LoadAsync(("records/items/materia/compa_a.dbr", 5), ("records/items/crafting/materials/craft_a.dbr", 9));
        var material = storage.Components.Single();
        var raised = new List<string?>();
        storage.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        material.AmountText = "6";
        material.AmountText = "60";
        material.AmountText = "600";

        // One change from "as in the file" to "changed", not one per key press.
        Assert.True(storage.HasChanges);
        Assert.False(storage.HasErrors);
        Assert.Equal([nameof(MaterialStorageViewModel.HasChanges)], raised);

        raised.Clear();
        material.AmountText = "x";
        Assert.True(storage.HasErrors);
        Assert.Equal([nameof(MaterialStorageViewModel.HasErrors)], raised);

        raised.Clear();
        material.Reset();
        Assert.False(storage.HasChanges);
        Assert.False(storage.HasErrors);
        Assert.Equal([nameof(MaterialStorageViewModel.HasErrors), nameof(MaterialStorageViewModel.HasChanges)], raised);
        Assert.Null(storage.ChangedAmounts);
    }

    [Fact]
    public async Task Storage_ReportsTheChangedAmounts()
    {
        var storage = await LoadAsync(("records/items/materia/compa_a.dbr", 5), ("records/items/crafting/materials/craft_a.dbr", 9));

        storage.CraftingMaterials.Single().AmountText = "12";

        Assert.True(storage.HasChanges);
        var changed = Assert.Single(storage.ChangedAmounts!);
        Assert.Equal(("records/items/crafting/materials/craft_a.dbr", 12), (changed.Key, changed.Value));
    }

    [Fact]
    public async Task Storage_StartsWithAnAmountOverTheLimitAsAnError()
    {
        var storage = await LoadAsync(("records/items/materia/compa_a.dbr", MaterialStorage.MaxAmount + 1));

        Assert.True(storage.HasErrors);
        Assert.True(storage.HasChanges);
    }

    private static async Task<MaterialStorageViewModel> LoadAsync(params (string Record, int Amount)[] materials)
    {
        var storage = new MaterialStorage
        {
            FilePath = "reagents.gst",
            Hardcore = false,
            Materials = materials.Select(m => new StoredMaterial(m.Record, m.Amount)).ToList(),
            RawData = [],
            FileLength = 0,
            FileLastWriteUtc = DateTime.UtcNow
        };

        var viewModel = new MaterialStorageViewModel(
            new MaterialStorageLoad(false, storage.FilePath, storage, null), new FakeGameItems(), new NoIcons(),
            new FakeItemCatalog { IsAvailable = false });
        await Wait.UntilAsync(() => !viewModel.IsLoading && viewModel.Components.Count + viewModel.CraftingMaterials.Count == materials.Length);
        return viewModel;
    }
}
