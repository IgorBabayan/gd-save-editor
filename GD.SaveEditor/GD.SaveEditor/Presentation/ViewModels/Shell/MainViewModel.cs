using System.Collections.ObjectModel;
using System.IO;
using GD.SaveEditor.Presentation.Services;
using GD.SaveEditor.Presentation.Services.Toasts;
using GD.SaveEditor.Presentation.ViewModels.Characters;
using GD.SaveEditor.Presentation.ViewModels.Notifications;
using GD.SaveEditor.Presentation.ViewModels.Stash;
using GD.SaveEditor.Services.Desktop;
using GD.SaveEditor.Services.GameData;
using GD.SaveEditor.Services.Notifications;
using GD.SaveEditor.Services.Saves;
using GD.SaveEditor.Services.Saves.Models;
using GD.SaveEditor.Services.Settings;

namespace GD.SaveEditor.Presentation.ViewModels.Shell;

public partial class MainViewModel(
    IDialogService dialogService,
    ISettingsService settingsService,
    ISaveFolderLoader saveFolderLoader,
    ICharacterSaveWriter characterSaveWriter,
    INotificationService notificationService,
    IToastService toastService,
    NotificationCenterViewModel notificationCenter,
    CharacterViewModelFactory characterViewModelFactory,
    ITransferStashService transferStashService,
    IMaterialStorageService materialStorageService,
    IDesktopEntryService desktopEntryService) : ViewModelBase
{
    private const int SoftcoreTabIndex = 0;
    private const int HardcoreTabIndex = 1;

    private CancellationTokenSource? _loadCts;

    /// <summary>
    /// Set while the tab lists are rebuilt: clearing a list makes its ListBox push a <c>null</c> selection,
    /// which must not close the details of the selected character.
    /// </summary>
    private bool _isRefreshingLists;

    /// <summary>Character <see cref="CharacterDetails"/> was created for.</summary>
    private CharacterSave? _detailsCharacter;

    /// <summary>
    /// Details of the characters opened since the folder was read that are still needed, by file path: the shown one,
    /// and every one with changes that are not saved yet (they survive selecting another character). Details without
    /// changes are let go once another character is shown (see <see cref="ReleaseUnchangedDetails"/>), so browsing the
    /// characters does not keep every one of them (items, icons, tooltips) in memory.
    /// </summary>
    private readonly Dictionary<string, CharacterViewModel> _openedCharacters = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Shared stash of the softcore and of the hardcore characters (<c>transfer.gst</c>, <c>transfer.gsh</c>); every
    /// character of a mode shows the same one, so its changes survive selecting another character.
    /// </summary>
    private TransferStashViewModel? _softcoreTransfer;

    private TransferStashViewModel? _hardcoreTransfer;

    private TransferStashViewModel? TransferFor(bool hardcore) => hardcore ? _hardcoreTransfer : _softcoreTransfer;

    /// <summary>The Smuggler's material storage of each mode (<c>reagents.gst</c>, <c>reagents.gsh</c>), shared like the stash.</summary>
    private MaterialStorageViewModel? _softcoreMaterials;

    private MaterialStorageViewModel? _hardcoreMaterials;

    private MaterialStorageViewModel? MaterialsFor(bool hardcore) => hardcore ? _hardcoreMaterials : _softcoreMaterials;

    /// <summary>The shared files of <paramref name="hardcore"/> characters (both modes when <c>null</c>) the editor has read.</summary>
    private IEnumerable<ISharedStashFileViewModel> SharedFiles(bool? hardcore = null) =>
        new ISharedStashFileViewModel?[] { _softcoreTransfer, _softcoreMaterials, _hardcoreTransfer, _hardcoreMaterials }
            .OfType<ISharedStashFileViewModel>()
            .Where(f => hardcore is not { } mode || f.Hardcore == mode);

    /// <summary>Bell button and notification popup in the title bar.</summary>
    public NotificationCenterViewModel NotificationCenter { get; } = notificationCenter;

    /// <summary>Characters of the selected save folder, by name.</summary>
    public ObservableCollection<CharacterSave> Characters { get; } = [];

    /// <summary>Softcore characters shown in the Softcore tab.</summary>
    public ObservableCollection<CharacterSave> SoftcoreCharacters { get; } = [];

    /// <summary>Hardcore characters shown in the Hardcore tab.</summary>
    public ObservableCollection<CharacterSave> HardcoreCharacters { get; } = [];

    /// <summary>Character files that could not be read.</summary>
    public ObservableCollection<SaveFileError> LoadErrors { get; } = [];

    /// <summary>Open tab of the character list: 0 = Softcore, 1 = Hardcore.</summary>
    [ObservableProperty]
    private int _selectedCharacterTabIndex = SoftcoreTabIndex;

    /// <summary>Selection of the Softcore tab (kept while the Hardcore tab is open).</summary>
    [ObservableProperty]
    private CharacterSave? _selectedSoftcoreCharacter;

    /// <summary>Selection of the Hardcore tab (kept while the Softcore tab is open).</summary>
    [ObservableProperty]
    private CharacterSave? _selectedHardcoreCharacter;

    /// <summary>Selected character of the open tab; its details are shown on the right.</summary>
    public CharacterSave? SelectedCharacter =>
        SelectedCharacterTabIndex == HardcoreTabIndex ? SelectedHardcoreCharacter : SelectedSoftcoreCharacter;

    /// <summary>Details (Character / Waypoints tabs) of <see cref="SelectedCharacter"/>; <c>null</c> when nothing is selected.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    [NotifyCanExecuteChangedFor(nameof(ReloadCommand))]
    private CharacterViewModel? _characterDetails;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNoCharacters))]
    [NotifyPropertyChangedFor(nameof(ShowLoading))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    [NotifyCanExecuteChangedFor(nameof(ReloadCommand))]
    private bool _isLoading;

    /// <summary>The selected character is being written to its save file.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    [NotifyCanExecuteChangedFor(nameof(ReloadCommand))]
    private bool _isSaving;

    /// <summary>Some opened character or a shared stash has changes that are not saved yet.</summary>
    public bool HasUnsavedChanges => _openedCharacters.Values.Any(c => c.HasUnsavedChanges) || SharedFiles().Any(f => f.HasChanges);

    public bool HasSaveFolder => IsExistingFolder(settingsService.Current.SaveFolderPath);
    public bool ShowNoSaveFolder => !HasSaveFolder;
    public bool HasCharacters => Characters.Count > 0;
    public bool HasSelectedCharacter => SelectedCharacter is not null;
    public bool HasVisibleSoftcoreCharacters => SoftcoreCharacters.Count > 0;
    public bool HasVisibleHardcoreCharacters => HardcoreCharacters.Count > 0;
    public bool HasLoadErrors => LoadErrors.Count > 0;

    /// <summary>A folder is selected and loaded, but it holds no readable characters.</summary>
    public bool ShowNoCharacters => HasSaveFolder && !IsLoading && !HasCharacters;

    /// <summary>Loading message is shown only while the list is still empty (a reload keeps the old list visible).</summary>
    public bool ShowLoading => IsLoading && !HasCharacters;

    public bool ShowSelectCharacterHint => HasCharacters && !HasSelectedCharacter;

    /// <summary>The title bar shows the "Create desktop entry" button (Linux only).</summary>
    public bool CanCreateDesktopEntry => desktopEntryService.IsSupported;

    partial void OnSelectedCharacterTabIndexChanged(int value) => UpdateSelectedCharacter();

    partial void OnSelectedSoftcoreCharacterChanged(CharacterSave? value)
    {
        if (!_isRefreshingLists)
            UpdateSelectedCharacter();
    }

    partial void OnSelectedHardcoreCharacterChanged(CharacterSave? value)
    {
        if (!_isRefreshingLists)
            UpdateSelectedCharacter();
    }

    /// <summary>Recreates <see cref="CharacterDetails"/> when the selected character of the open tab changes.</summary>
    private void UpdateSelectedCharacter()
    {
        var selected = SelectedCharacter;
        if (!ReferenceEquals(selected, _detailsCharacter))
        {
            _detailsCharacter = selected;
            CharacterDetails = selected is null ? null : GetDetails(selected);
            ReleaseUnchangedDetails();
        }

        OnPropertyChanged(nameof(SelectedCharacter));
        OnPropertyChanged(nameof(HasSelectedCharacter));
        OnPropertyChanged(nameof(ShowSelectCharacterHint));
    }

    /// <summary>
    /// Splits <see cref="Characters"/> into the Softcore / Hardcore tabs.
    /// Each tab keeps its selected character if it is still listed, otherwise its first character is selected.
    /// </summary>
    private void RefreshCharacterLists()
    {
        var previousSoftcore = SelectedSoftcoreCharacter?.FilePath;
        var previousHardcore = SelectedHardcoreCharacter?.FilePath;

        _isRefreshingLists = true;
        try
        {
            Replace(SoftcoreCharacters, Characters.Where(c => !c.Hardcore));
            Replace(HardcoreCharacters, Characters.Where(c => c.Hardcore));

            SelectedSoftcoreCharacter = FindByPath(SoftcoreCharacters, previousSoftcore) ?? SoftcoreCharacters.FirstOrDefault();
            SelectedHardcoreCharacter = FindByPath(HardcoreCharacters, previousHardcore) ?? HardcoreCharacters.FirstOrDefault();
        }
        finally
        {
            _isRefreshingLists = false;
        }

        OnPropertyChanged(nameof(HasVisibleSoftcoreCharacters));
        OnPropertyChanged(nameof(HasVisibleHardcoreCharacters));
        UpdateSelectedCharacter();
    }

    /// <summary>The details of <paramref name="character"/>, with its unsaved changes if it was opened before.</summary>
    private CharacterViewModel GetDetails(CharacterSave character)
    {
        if (_openedCharacters.TryGetValue(character.FilePath, out var opened) && ReferenceEquals(opened.Character, character))
            return opened;

        var details = characterViewModelFactory.Create(character, TransferFor(character.Hardcore), MaterialsFor(character.Hardcore));
        details.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(CharacterViewModel.HasUnsavedChanges))
                return;

            OnPropertyChanged(nameof(HasUnsavedChanges));
            SaveCommand.NotifyCanExecuteChanged();
        };

        _openedCharacters[character.FilePath] = details;
        return details;
    }

    /// <summary>
    /// Lets go of the details of characters that are not shown and have nothing to save: they are made again (from the
    /// cached game data) when the character is selected again.
    /// </summary>
    private void ReleaseUnchangedDetails()
    {
        List<string>? released = null;
        foreach (var (path, details) in _openedCharacters)
        {
            if (!ReferenceEquals(details, CharacterDetails) && !details.HasUnsavedChanges)
                (released ??= []).Add(path);
        }

        if (released is null)
            return;

        foreach (var path in released)
            _openedCharacters.Remove(path);
    }

    /// <summary>Opened details that are kept (the shown character and those with unsaved changes); for the tests.</summary>
    internal int OpenedCharacterCount => _openedCharacters.Count;

    /// <summary>Forgets opened details whose character is no longer listed (the folder was read again).</summary>
    private void ForgetClosedCharacters()
    {
        foreach (var (path, details) in _openedCharacters.ToList())
        {
            if (!Characters.Any(c => ReferenceEquals(c, details.Character)))
                _openedCharacters.Remove(path);
        }

        OnPropertyChanged(nameof(HasUnsavedChanges));
    }

    /// <summary>
    /// Asks before something would throw away unsaved changes of <paramref name="characters"/> and
    /// <paramref name="sharedFiles"/> (every opened character and every shared file when <c>null</c>); <c>true</c> when
    /// it may go ahead.
    /// </summary>
    private bool ConfirmDiscardChanges(
        string action, IEnumerable<CharacterViewModel>? characters = null, IEnumerable<ISharedStashFileViewModel>? sharedFiles = null)
    {
        var names = (characters ?? _openedCharacters.Values)
            .Where(c => c.HasUnsavedChanges)
            .Select(c => c.Character.CharacterName)
            .Concat((sharedFiles ?? SharedFiles()).Where(f => f.HasChanges).Select(f => f.Title))
            .ToList();
        if (names.Count == 0)
            return true;

        return dialogService.Confirm(
            "Unsaved changes",
            $"{string.Join(", ", names)} {(names.Count == 1 ? "has" : "have")} unsaved changes. {action} and discard them?");
    }

    /// <summary>Called when the main window is about to close; <c>false</c> keeps it open.</summary>
    public bool ConfirmClose() => ConfirmDiscardChanges("Close the editor");

    private bool CanSave() =>
        !IsSaving && !IsLoading && CharacterDetails is { } details
        && (details.HasUnsavedChanges || SharedFiles(details.Character.Hardcore).Any(f => f.HasChanges));

    /// <summary>
    /// Title bar save button (Ctrl+S): writes the selected character into its <c>player.gdc</c>, the shared stash of its
    /// mode into <c>transfer.gst</c> / <c>transfer.gsh</c> and its material storage into <c>reagents.gst</c> /
    /// <c>reagents.gsh</c> when they were changed. The previous files are kept as backups, and everything is read back
    /// from the written files, so what is shown is what the game loads.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        if (CharacterDetails is not { } details)
            return;

        var character = details.Character;
        IsSaving = true;
        try
        {
            if (TransferFor(character.Hardcore) is { HasChanges: true } transfer && !await SaveTransferAsync(transfer))
                return;

            if (MaterialsFor(character.Hardcore) is { HasChanges: true } materials && !await SaveMaterialsAsync(materials))
                return;

            if (!details.HasUnsavedChanges)
                return;

            var result = await characterSaveWriter.SaveAsync(character, details.GetSaveData());
            ReplaceCharacter(character, result.Character);

            // The name may have been changed: the toast names the character as it was written.
            toastService.Show(
                $"{result.Character.CharacterName} saved. The previous file was kept as {Path.GetFileName(result.BackupPath)}.",
                NotificationSeverity.Success);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // SaveFileChangedException is an IOException: the game (or something else) wrote the file meanwhile.
            notificationService.Notify($"{character.CharacterName} could not be saved", ex.Message, NotificationSeverity.Error);
            toastService.Show($"{character.CharacterName} could not be saved. See the notifications for details.", NotificationSeverity.Error);
        }
        finally
        {
            IsSaving = false;
        }
    }

    /// <summary>
    /// Writes the changed shared stash into its file (keeping a backup) and shows it as read back; <c>false</c> when it
    /// could not be written (the reason goes to the notifications).
    /// </summary>
    private async Task<bool> SaveTransferAsync(TransferStashViewModel transfer)
    {
        if (transfer.Stash is not { } stash || transfer.ChangedTabs is not { } tabs)
            return true;

        try
        {
            var result = await transferStashService.SaveAsync(stash, transferStashService.Apply(stash, tabs));
            SetTransfer(characterViewModelFactory.CreateTransferStash(
                new TransferStashLoad(stash.Hardcore, result.Stash.FilePath, result.Stash, null)));
            toastService.Show(
                $"{transfer.Title} saved. The previous file was kept as {Path.GetFileName(result.BackupPath)}.",
                NotificationSeverity.Success);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            notificationService.Notify($"{transfer.Title} could not be saved", ex.Message, NotificationSeverity.Error);
            toastService.Show($"{transfer.Title} could not be saved. See the notifications for details.", NotificationSeverity.Error);
            return false;
        }
    }

    /// <summary>
    /// Writes the changed material storage into its file (keeping a backup) and shows it as read back; <c>false</c> when
    /// it could not be written (the reason goes to the notifications).
    /// </summary>
    private async Task<bool> SaveMaterialsAsync(MaterialStorageViewModel materials)
    {
        if (materials.Storage is not { } storage)
            return true;

        try
        {
            if (materials.HasErrors)
                throw new InvalidDataException(
                    $"Some amounts are not whole numbers from 0 to {MaterialStorage.MaxAmount:N0}. Fix them (they are marked red) and save again.");
            if (materials.ChangedAmounts is not { } amounts)
                return true;

            var result = await materialStorageService.SaveAsync(storage, materialStorageService.Apply(storage, amounts));
            SetMaterials(characterViewModelFactory.CreateMaterialStorage(
                new MaterialStorageLoad(storage.Hardcore, result.Storage.FilePath, result.Storage, null)));
            toastService.Show(
                $"{materials.Title} saved. The previous file was kept as {Path.GetFileName(result.BackupPath)}.",
                NotificationSeverity.Success);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            notificationService.Notify($"{materials.Title} could not be saved", ex.Message, NotificationSeverity.Error);
            toastService.Show($"{materials.Title} could not be saved. See the notifications for details.", NotificationSeverity.Error);
            return false;
        }
    }

    /// <summary>
    /// Reads the material storage of both modes (or of one) again. A missing file is normal before game version 1.3
    /// and is only shown in the Stash tab; a file that cannot be read is also reported in the notifications.
    /// </summary>
    private async Task LoadMaterialStoragesAsync(string folder, bool? onlyHardcore = null, CancellationToken cancellationToken = default)
    {
        foreach (var hardcore in new[] { false, true })
        {
            if (onlyHardcore is { } only && only != hardcore)
                continue;

            var load = await materialStorageService.LoadAsync(folder, hardcore, cancellationToken);
            if (load.Storage is null && load.FilePath is { } path && File.Exists(path))
                notificationService.Notify(
                    $"The material storage ({(hardcore ? "hardcore" : "softcore")}) could not be read", $"{path}: {load.Error}",
                    NotificationSeverity.Warning);
            SetMaterials(characterViewModelFactory.CreateMaterialStorage(load));
        }
    }

    /// <summary>Shows <paramref name="materials"/> as the material storage of its mode in every opened character.</summary>
    private void SetMaterials(MaterialStorageViewModel materials)
    {
        materials.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(MaterialStorageViewModel.HasChanges))
                return;

            OnPropertyChanged(nameof(HasUnsavedChanges));
            SaveCommand.NotifyCanExecuteChanged();
        };

        if (materials.Hardcore)
            _hardcoreMaterials = materials;
        else
            _softcoreMaterials = materials;

        foreach (var details in _openedCharacters.Values.Where(d => d.Character.Hardcore == materials.Hardcore))
            details.Stash.Materials = materials;

        OnPropertyChanged(nameof(HasUnsavedChanges));
        SaveCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// Reads the shared stash of both modes again. For a stash without items the item layout of the characters of
    /// that mode is assumed (the last one played).
    /// </summary>
    private async Task LoadTransferStashesAsync(string folder, bool? onlyHardcore = null, CancellationToken cancellationToken = default)
    {
        foreach (var hardcore in new[] { false, true })
        {
            if (onlyHardcore is { } only && only != hardcore)
                continue;

            var hint = Characters
                .Where(c => c.Hardcore == hardcore && c.ItemExtraFields is not null)
                .OrderByDescending(c => c.LastPlayed)
                .Select(c => c.ItemExtraFields)
                .FirstOrDefault();
            var load = await transferStashService.LoadAsync(folder, hardcore, hint, cancellationToken);
            if (load.Stash is null && load.FilePath is { } path && File.Exists(path))
                notificationService.Notify(
                    $"The shared stash ({(hardcore ? "hardcore" : "softcore")}) could not be read", $"{path}: {load.Error}",
                    NotificationSeverity.Warning);
            SetTransfer(characterViewModelFactory.CreateTransferStash(load));
        }
    }

    /// <summary>Shows <paramref name="transfer"/> as the shared stash of its mode in every opened character.</summary>
    private void SetTransfer(TransferStashViewModel transfer)
    {
        transfer.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(TransferStashViewModel.HasChanges))
                return;

            OnPropertyChanged(nameof(HasUnsavedChanges));
            SaveCommand.NotifyCanExecuteChanged();
        };

        if (transfer.Hardcore)
            _hardcoreTransfer = transfer;
        else
            _softcoreTransfer = transfer;

        foreach (var details in _openedCharacters.Values.Where(d => d.Character.Hardcore == transfer.Hardcore))
            details.Stash.Transfer = transfer;

        OnPropertyChanged(nameof(HasUnsavedChanges));
        SaveCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Puts <paramref name="updated"/> (read again from its file) in place of <paramref name="previous"/> and shows it.</summary>
    private void ReplaceCharacter(CharacterSave previous, CharacterSave updated)
    {
        for (var i = 0; i < Characters.Count; i++)
        {
            if (ReferenceEquals(Characters[i], previous))
            {
                Characters[i] = updated;
                break;
            }
        }

        // The details are rebuilt from the file; the lists select the new instance by its path.
        _openedCharacters.Remove(previous.FilePath);
        RefreshCharacterLists();
        OnPropertyChanged(nameof(HasUnsavedChanges));
    }

    private static CharacterSave? FindByPath(IEnumerable<CharacterSave> characters, string? filePath) =>
        filePath is null
            ? null
            : characters.FirstOrDefault(c => string.Equals(c.FilePath, filePath, StringComparison.OrdinalIgnoreCase));

    /// <summary>Called once when the main window opens: loads characters if the save folder exists.</summary>
    public async Task InitializeAsync()
    {
        if (HasSaveFolder)
            await LoadSavesAsync();
        else
            NotifyStateChanged();
    }

    [RelayCommand]
    private async Task OpenSettingsAsync()
    {
        // Re-read the folder whenever the user presses Save in the settings dialog.
        if (dialogService.ShowSettings())
            await LoadSavesAsync();
    }

    /// <summary>
    /// Title bar database button: asks for confirmation, then runs the generator in the progress dialog (download of
    /// the game files and a migration of <c>database.db</c> with only what it does not have yet). Once the dialog is
    /// closed, the outcome goes to the notification center and the characters are read again for their class names.
    /// </summary>
    [RelayCommand]
    private async Task GenerateDatabaseAsync()
    {
        if (!dialogService.Confirm("Database", "Are you sure to generate/update Database?"))
            return;

        var result = dialogService.ShowDatabaseGenerator();
        if (result is null)
            return;

        NotifyDatabaseResult(result);

        if (result.Status == DatabaseGenerationStatus.Succeeded && HasSaveFolder)
            await LoadSavesAsync();
    }

    /// <summary>
    /// Title bar button on Linux: adds the editor to the application menu (<c>.desktop</c> file and icon), pointing at
    /// the running executable, so pressing it again after moving the editor fixes the entry.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanCreateDesktopEntry))]
    private async Task CreateDesktopEntryAsync()
    {
        try
        {
            await desktopEntryService.CreateAsync();
            toastService.Show("The editor was added to the application menu", NotificationSeverity.Success);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                                       or InvalidDataException or PlatformNotSupportedException)
        {
            toastService.Show("Could not create the desktop entry", NotificationSeverity.Error);
            notificationService.Notify("Desktop entry failed", ex.Message, NotificationSeverity.Error);
        }
    }

    private void NotifyDatabaseResult(DatabaseGenerationResult result)
    {
        var hasWarnings = result.Messages.Any(m => m.Level == DatabaseGeneratorMessageLevel.Warning);

        var (title, severity) = result.Status switch
        {
            DatabaseGenerationStatus.Succeeded when hasWarnings => ("Database updated with warnings", NotificationSeverity.Warning),
            DatabaseGenerationStatus.Succeeded => ("Database updated", NotificationSeverity.Success),
            DatabaseGenerationStatus.Cancelled => ("Database update cancelled", NotificationSeverity.Warning),
            _ => ("Database update failed", NotificationSeverity.Error)
        };

        var message = string.Join(Environment.NewLine, result.Messages.Select(m => m.Text));
        notificationService.Notify(title, string.IsNullOrWhiteSpace(message) ? null : message, severity);
    }

    private bool CanReload() => HasSaveFolder && !IsLoading && !IsSaving;

    /// <summary>
    /// Title bar reload button (F5): reads the save file of the selected character again (e.g. after the game wrote
    /// it); asks first when it has unsaved changes. Without a selected character the whole folder is read again.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanReload))]
    private async Task ReloadAsync()
    {
        if (SelectedCharacter is not { } character)
        {
            if (await LoadSavesAsync())
                toastService.Show("Save folder reloaded.", NotificationSeverity.Success);
            return;
        }

        CharacterViewModel[] opened = _openedCharacters.TryGetValue(character.FilePath, out var details) ? [details] : [];
        if (!ConfirmDiscardChanges($"Reload {character.CharacterName}", opened, SharedFiles(character.Hardcore).ToList()))
            return;

        IsLoading = true;
        try
        {
            var reloaded = await saveFolderLoader.LoadCharacterAsync(character.FilePath);
            // The shared stash may have been written by the game as well; read it before the details are made again.
            var folder = settingsService.Current.SaveFolderPath ?? string.Empty;
            await LoadTransferStashesAsync(folder, character.Hardcore);
            await LoadMaterialStoragesAsync(folder, character.Hardcore);
            ReplaceCharacter(character, reloaded);

            // A hardcore character that died, or a changed mode, moves it to the other tab: follow it.
            SelectedCharacterTabIndex = reloaded.Hardcore ? HardcoreTabIndex : SoftcoreTabIndex;
            toastService.Show($"{reloaded.CharacterName} reloaded.", NotificationSeverity.Success);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            notificationService.Notify($"{character.CharacterName} could not be reloaded", $"{character.FilePath}: {ex.Message}", NotificationSeverity.Error);
            toastService.Show($"{character.CharacterName} could not be reloaded. See the notifications for details.", NotificationSeverity.Error);
        }
        finally
        {
            IsLoading = false;
            NotifyStateChanged();
        }
    }

    /// <summary>
    /// Reads the save folder; <c>false</c> when the user kept the unsaved changes, a newer load superseded this one or
    /// the folder could not be read.
    /// </summary>
    private async Task<bool> LoadSavesAsync()
    {
        if (!ConfirmDiscardChanges("Read the save folder again"))
            return false;

        // A newer load (e.g. Save pressed again in Settings) supersedes the running one.
        _loadCts?.Cancel();
        using var cts = new CancellationTokenSource();
        _loadCts = cts;

        var folder = settingsService.Current.SaveFolderPath ?? string.Empty;
        var previousSelection = SelectedCharacter?.FilePath;

        var loaded = false;
        IsLoading = true;
        try
        {
            var content = await saveFolderLoader.LoadAsync(folder, cts.Token);
            if (cts.IsCancellationRequested)
                return false;

            Replace(Characters, content.Characters.OrderBy(c => c.CharacterName, StringComparer.CurrentCultureIgnoreCase));
            ForgetClosedCharacters();
            Replace(LoadErrors, content.Errors);
            await LoadTransferStashesAsync(folder, cancellationToken: cts.Token);
            await LoadMaterialStoragesAsync(folder, cancellationToken: cts.Token);
            if (cts.IsCancellationRequested)
                return false;

            if (content.Errors.Count > 0)
                NotifyLoadErrors(content.Errors);

            loaded = true;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // Superseded by a newer load.
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Folder disappeared or is not accessible.
            Characters.Clear();
            ForgetClosedCharacters();
            LoadErrors.Clear();
            LoadErrors.Add(new SaveFileError(folder, ex.Message));

            notificationService.Notify("Save folder could not be read", $"{folder}: {ex.Message}", NotificationSeverity.Error);
        }
        finally
        {
            if (ReferenceEquals(_loadCts, cts))
            {
                _loadCts = null;
                IsLoading = false;
            }
        }

        // Each tab keeps its selected character after a reload, otherwise selects its first one.
        RefreshCharacterLists();

        // Stay on the tab of the previously selected character; otherwise open a tab that has characters.
        if (FindByPath(Characters, previousSelection) is { } previous)
            SelectedCharacterTabIndex = previous.Hardcore ? HardcoreTabIndex : SoftcoreTabIndex;
        else if (SoftcoreCharacters.Count == 0 && HardcoreCharacters.Count > 0)
            SelectedCharacterTabIndex = HardcoreTabIndex;
        else if (HardcoreCharacters.Count == 0 && SoftcoreCharacters.Count > 0)
            SelectedCharacterTabIndex = SoftcoreTabIndex;

        NotifyStateChanged();
        return loaded;
    }

    private void NotifyLoadErrors(IReadOnlyCollection<SaveFileError> errors)
    {
        var title = errors.Count == 1
            ? "1 save file could not be read"
            : $"{errors.Count} save files could not be read";

        var message = string.Join(Environment.NewLine,
            errors.Select(e => $"{Path.GetFileName(Path.GetDirectoryName(e.FilePath))}: {e.Message}"));

        notificationService.Notify(title, message, NotificationSeverity.Warning);
    }

    private void NotifyStateChanged()
    {
        OnPropertyChanged(nameof(HasSaveFolder));
        OnPropertyChanged(nameof(ShowNoSaveFolder));
        OnPropertyChanged(nameof(HasCharacters));
        OnPropertyChanged(nameof(HasLoadErrors));
        OnPropertyChanged(nameof(ShowNoCharacters));
        OnPropertyChanged(nameof(ShowLoading));
        OnPropertyChanged(nameof(ShowSelectCharacterHint));
        ReloadCommand.NotifyCanExecuteChanged();
    }

    private static bool IsExistingFolder(string? path) =>
        !string.IsNullOrWhiteSpace(path) && Directory.Exists(path);

    private static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear();
        foreach (var item in items)
            target.Add(item);
    }
}
