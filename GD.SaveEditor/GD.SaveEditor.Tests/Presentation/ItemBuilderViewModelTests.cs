using GD.SaveEditor.Presentation.ViewModels.Inventory;
using GD.SaveEditor.Services.GameData.Database;
using GD.SaveEditor.Services.GameData.Items;
using GD.SaveEditor.Tests.Support;

namespace GD.SaveEditor.Tests.Presentation;

public sealed class ItemBuilderViewModelTests
{
    private static FakeItemCatalog CreateCatalog(int prefixCount)
    {
        var catalog = new FakeItemCatalog();
        catalog.Items.Add(new CatalogItem("records/items/gearaccessories/rings/a01_ring001.dbr", "Test Ring", "ArmorJewelry_Ring",
            ItemCategory.Gear, "Ring", 0, ItemRarity.Rare, "items/gearaccessories/rings/bitmaps/a01_ring001.tex", 10, null));
        catalog.Parts[ItemPartKind.Prefix] = Enumerable.Range(0, prefixCount)
            .Select(i => new CatalogPart($"records/items/lootaffixes/prefix/p{i:D4}.dbr", ItemPartKind.Prefix, $"Prefix {i:D4}",
                i % 2 == 0 ? ItemRarity.Rare : ItemRarity.Magical, i % 90, $"+{i} Physique", $"p{i:D4}"))
            .ToList();
        return catalog;
    }

    private static async Task<(ItemBuilderViewModel ViewModel, ItemPartSlotViewModel Prefix)> OpenPrefixPickerAsync(FakeItemCatalog catalog)
    {
        var viewModel = new ItemBuilderViewModel(catalog, new FakeGameItems(), new NoIcons(), (_, _) => true, current: null);
        await viewModel.LoadAsync();

        viewModel.SelectedOption = viewModel.OptionRows.OfType<ItemOptionViewModel>().Single();
        var prefix = viewModel.PartSlots.Single(s => s.Kind == ItemPartKind.Prefix);
        Assert.True(prefix.IsAvailable);
        prefix.ChooseCommand.Execute(null);
        return (viewModel, prefix);
    }

    [Fact]
    public async Task LoadAsync_ListsTheCatalogItems()
    {
        var viewModel = new ItemBuilderViewModel(CreateCatalog(0), new FakeGameItems(), new NoIcons(), (_, _) => true, current: null);

        await viewModel.LoadAsync();

        Assert.False(viewModel.IsLoading);
        Assert.Equal("Ring", Assert.IsType<ListGroupHeader>(viewModel.OptionRows[0]).Name);
        Assert.Equal("Test Ring", Assert.IsType<ItemOptionViewModel>(viewModel.OptionRows[1]).Name);
    }

    [Fact]
    public async Task Picker_FiltersWithoutReadingThePartsAgain()
    {
        var catalog = CreateCatalog(prefixCount: 1500);
        var (viewModel, _) = await OpenPrefixPickerAsync(catalog);

        Assert.True(viewModel.IsPicking);
        Assert.True(viewModel.HasPickerLimitText);
        var requests = catalog.PartRequests;

        foreach (var text in new[] { "1", "12", "123", "PREFIX 1234" })
            viewModel.PickerSearchText = text;

        // Every key press filters the entries made when the picker opened.
        Assert.Equal(requests, catalog.PartRequests);
        var listed = viewModel.PickerOptionRows.OfType<PartOptionViewModel>().ToList();
        Assert.Equal("Prefix 1234", Assert.Single(listed).Name);
        Assert.False(viewModel.HasPickerLimitText);

        viewModel.PickerSearchText = string.Empty;
        Assert.Equal(400, viewModel.PickerOptionRows.OfType<PartOptionViewModel>().Count());
        Assert.Equal(requests, catalog.PartRequests);
    }

    [Fact]
    public async Task Picker_OpensWithTheFullListAfterASearch()
    {
        var catalog = CreateCatalog(prefixCount: 10);
        var (viewModel, prefix) = await OpenPrefixPickerAsync(catalog);
        viewModel.PickerSearchText = "0003";
        Assert.Single(viewModel.PickerOptionRows.OfType<PartOptionViewModel>());

        viewModel.ClosePickerCommand.Execute(null);
        prefix.ChooseCommand.Execute(null);

        Assert.Equal(string.Empty, viewModel.PickerSearchText);
        Assert.Equal(10, viewModel.PickerOptionRows.OfType<PartOptionViewModel>().Count());
    }

    [Fact]
    public async Task Picker_PutsThePickedPartIntoItsSlot()
    {
        var catalog = CreateCatalog(prefixCount: 10);
        var (viewModel, prefix) = await OpenPrefixPickerAsync(catalog);
        viewModel.PickerSearchText = "0007";

        viewModel.SelectedPickerOption = viewModel.PickerOptionRows.OfType<PartOptionViewModel>().Single();

        Assert.False(viewModel.IsPicking);
        Assert.Equal("Prefix 0007", prefix.Name);
    }
}
