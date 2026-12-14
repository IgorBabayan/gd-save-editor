using GD.SaveEditor.Presentation.ViewModels.Characters;
using GD.SaveEditor.Presentation.ViewModels.Notifications;
using GD.SaveEditor.Presentation.ViewModels.Shell;
using GD.SaveEditor.Services.Desktop;
using GD.SaveEditor.Services.Notifications;
using GD.SaveEditor.Services.Saves;
using GD.SaveEditor.Services.Saves.Models;
using GD.SaveEditor.Tests.Support;

namespace GD.SaveEditor.Tests.Presentation;

public sealed class MainViewModelTests : IDisposable
{
    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private async Task<MainViewModel> LoadAsync()
    {
        _folder.CreateFile(Path.Combine("main", "_MitraSuric", "player.gdc"), Fixtures.Read(Fixtures.MitraSuric));
        _folder.CreateFile(Path.Combine("main", "_DarthRevan", "player.gdc"), Fixtures.Read(Fixtures.DarthRevan));

        var viewModel = Create();

        await viewModel.InitializeAsync();
        Assert.Equal(2, viewModel.Characters.Count);
        return viewModel;
    }

    private MainViewModel Create(
        IDesktopEntryService? desktopEntry = null,
        FakeToasts? toasts = null,
        FakeNotifications? notifications = null)
    {
        var texts = new NoGameTexts();
        var parser = new CharacterSaveParser(texts);
        var dialogs = new FakeDialogs();
        notifications ??= new FakeNotifications();
        return new MainViewModel(
            dialogs,
            new FakeSettings(_folder.Combine("main")),
            new SaveFolderLoader(new SaveFolderScanner(), parser),
            new CharacterSaveWriter(parser),
            notifications,
            toasts ?? new FakeToasts(),
            new NotificationCenterViewModel(notifications),
            new CharacterViewModelFactory(new FakeGameItems(), new NoIcons(), new CharacterSaveEditor(), dialogs, new NoWaypoints(), texts,
                new FakeItemCatalog { IsAvailable = false }),
            new TransferStashService(),
            new MaterialStorageService(),
            desktopEntry ?? new NullDesktopEntryService());
    }

    private static CharacterViewModel Select(MainViewModel viewModel, CharacterSave character)
    {
        viewModel.SelectedCharacterTabIndex = character.Hardcore ? 1 : 0;
        if (character.Hardcore)
            viewModel.SelectedHardcoreCharacter = character;
        else
            viewModel.SelectedSoftcoreCharacter = character;

        Assert.Same(character, viewModel.SelectedCharacter);
        return viewModel.CharacterDetails!;
    }

    [Fact]
    public async Task Selecting_LetsGoOfDetailsWithoutChanges()
    {
        var viewModel = await LoadAsync();
        var (first, second) = (viewModel.Characters[0], viewModel.Characters[1]);

        var firstDetails = Select(viewModel, first);
        Select(viewModel, second);

        // Only the shown character is kept: browsing does not pile up every character's items and icons.
        Assert.Equal(1, viewModel.OpenedCharacterCount);

        var again = Select(viewModel, first);
        Assert.NotSame(firstDetails, again);
        Assert.Same(first, again.Character);
        Assert.Equal(1, viewModel.OpenedCharacterCount);
    }

    [Fact]
    public async Task Selecting_KeepsDetailsWithUnsavedChanges()
    {
        var viewModel = await LoadAsync();
        var (first, second) = (viewModel.Characters[0], viewModel.Characters[1]);

        var changed = Select(viewModel, first);
        var skillPoints = changed.Profile.SkillPoints;
        Assert.True(skillPoints.CanEdit);
        skillPoints.Text = (skillPoints.Original!.Value + 1).ToString();
        Assert.True(changed.HasUnsavedChanges);

        Select(viewModel, second);
        Assert.Equal(2, viewModel.OpenedCharacterCount);
        Assert.True(viewModel.HasUnsavedChanges);

        // The changes are still there when the character is selected again.
        Assert.Same(changed, Select(viewModel, first));

        // Once undone, the details are let go like the others.
        skillPoints.Text = skillPoints.Original!.Value.ToString();
        Assert.False(changed.HasUnsavedChanges);
        Select(viewModel, second);
        Assert.Equal(1, viewModel.OpenedCharacterCount);
        Assert.False(viewModel.HasUnsavedChanges);
    }

    [Fact]
    public void CreateDesktopEntry_IsHiddenAndDisabled_WhenThePlatformHasNoDesktopEntries()
    {
        var viewModel = Create(new NullDesktopEntryService());

        Assert.False(viewModel.CanCreateDesktopEntry);
        Assert.False(viewModel.CreateDesktopEntryCommand.CanExecute(null));
    }

    [Fact]
    public async Task CreateDesktopEntry_WritesTheEntry_AndShowsASuccessToast()
    {
        var desktopEntry = new FakeDesktopEntry();
        var toasts = new FakeToasts();
        var notifications = new FakeNotifications();
        var viewModel = Create(desktopEntry, toasts, notifications);

        Assert.True(viewModel.CanCreateDesktopEntry);
        Assert.True(viewModel.CreateDesktopEntryCommand.CanExecute(null));

        await viewModel.CreateDesktopEntryCommand.ExecuteAsync(null);

        Assert.Equal(1, desktopEntry.CreateCount);
        var toast = Assert.Single(toasts.Toasts);
        Assert.Equal(NotificationSeverity.Success, toast.Severity);
        Assert.Empty(notifications.Notifications);
    }

    [Fact]
    public async Task CreateDesktopEntry_ReportsAFailure_InsteadOfThrowing()
    {
        var desktopEntry = new FakeDesktopEntry { Failure = new UnauthorizedAccessException("Access denied") };
        var toasts = new FakeToasts();
        var notifications = new FakeNotifications();
        var viewModel = Create(desktopEntry, toasts, notifications);

        await viewModel.CreateDesktopEntryCommand.ExecuteAsync(null);

        Assert.Equal(NotificationSeverity.Error, Assert.Single(toasts.Toasts).Severity);
        var notification = Assert.Single(notifications.Notifications);
        Assert.Equal(NotificationSeverity.Error, notification.Severity);
        Assert.Equal("Access denied", notification.Message);
    }
}
