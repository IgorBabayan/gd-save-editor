using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using GD.SaveEditor.Presentation.Services;
using GD.SaveEditor.Presentation.Services.Toasts;
using GD.SaveEditor.Presentation.ViewModels.Inventory;
using GD.SaveEditor.Services.Desktop;
using GD.SaveEditor.Services.GameData;
using GD.SaveEditor.Services.GameData.Database;
using GD.SaveEditor.Services.GameData.Items;
using GD.SaveEditor.Services.GameData.Textures;
using GD.SaveEditor.Services.GameData.Waypoints;
using GD.SaveEditor.Services.Notifications;
using GD.SaveEditor.Services.Saves.Models;
using GD.SaveEditor.Services.Settings;
using CommunityToolkit.Mvvm.Input;

namespace GD.SaveEditor.Tests.Support;

/// <summary>Game texts without a database: every tag is unknown.</summary>
internal sealed class NoGameTexts : IGameTextProvider
{
    public string? GetText(string? tag) => null;

    public void ClearCache()
    {
    }
}

/// <summary>Records served from a dictionary; counts the lookups.</summary>
internal sealed class FakeGameItems : IGameItemProvider
{
    private int _lookups;

    public Dictionary<string, GameItemInfo> Records { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Thrown by every lookup when set.</summary>
    public Exception? Failure { get; set; }

    public int Lookups => Volatile.Read(ref _lookups);

    public bool IsDatabaseAvailable => true;

    public GameItemInfo? GetItem(string? recordPath)
    {
        Interlocked.Increment(ref _lookups);
        if (Failure is { } failure)
            throw failure;
        return recordPath is not null && Records.TryGetValue(recordPath.Replace('\\', '/'), out var info) ? info : null;
    }

    public void ClearCache()
    {
    }

    /// <summary>A record whose fields are <paramref name="fieldsJson"/>.</summary>
    public GameItemInfo Add(string path, string? name, string fieldsJson = "{}", string? cls = null, ItemRarity rarity = ItemRarity.Common)
    {
        using var document = System.Text.Json.JsonDocument.Parse(fieldsJson);
        var info = new GameItemInfo(path, name, cls, rarity, null, null, null, null, null, document.RootElement.Clone());
        Records[path] = info;
        return info;
    }
}

/// <summary>No icons (no game files).</summary>
internal sealed class NoIcons : IGameIconProvider
{
    public Bitmap? GetIcon(string? resourcePath) => null;

    public void ClearCache()
    {
    }
}

internal sealed class NoWaypoints : IGameWaypointProvider
{
    public IReadOnlyList<GameWaypoint> GetWaypoints() => [];

    public void ClearCache()
    {
    }
}

/// <summary>A catalog served from lists; counts how often the parts are asked for.</summary>
internal sealed class FakeItemCatalog : IItemCatalog
{
    public bool IsAvailable { get; set; } = true;

    public List<CatalogItem> Items { get; } = [];

    public Dictionary<ItemPartKind, List<CatalogPart>> Parts { get; } = [];

    public int PartRequests { get; private set; }

    public int CompletionBonusRequests { get; private set; }

    public IReadOnlyList<CatalogItem> GetItems() => Items;

    public CatalogItem? FindItem(string? recordPath) =>
        Items.FirstOrDefault(i => string.Equals(i.RecordPath, recordPath, StringComparison.OrdinalIgnoreCase));

    public IReadOnlyList<CatalogPart> GetParts(ItemPartKind kind)
    {
        PartRequests++;
        return Parts.TryGetValue(kind, out var parts) ? parts : [];
    }

    public IReadOnlyList<CatalogPart> GetCompletionBonuses(string recordPath)
    {
        CompletionBonusRequests++;
        return [];
    }
}

/// <summary>Answers every question with <see cref="ConfirmAnswer"/>; opens no windows.</summary>
internal sealed class FakeDialogs : IDialogService
{
    public bool ConfirmAnswer { get; set; } = true;

    public bool ShowSettings() => false;

    public bool Confirm(string title, string message) => ConfirmAnswer;

    public DatabaseGenerationResult? ShowDatabaseGenerator() => null;

    public ItemBuilderResult ShowItemBuilder(SaveItem? current) => new(null, false);

    public void ShowItemInspector(object? anchor, SaveItem? current, Action<BuiltItem> applied, Action? removed = null, NewItemKind? kind = null)
    {
    }

    public void CloseItemInspector()
    {
    }
}

internal sealed class FakeSettings(string saveFolder) : ISettingsService
{
    public AppSettings Current { get; private set; } = new() { SaveFolderPath = saveFolder };

    public event EventHandler<AppSettings>? SettingsChanged;

    public void Save(AppSettings settings)
    {
        Current = settings;
        SettingsChanged?.Invoke(this, settings);
    }
}

internal sealed class FakeNotifications : INotificationService
{
    private readonly ObservableCollection<Notification> _notifications = [];

    public FakeNotifications() => Notifications = new ReadOnlyObservableCollection<Notification>(_notifications);

    public ReadOnlyObservableCollection<Notification> Notifications { get; }

    public int UnreadCount => 0;

    public event EventHandler? UnreadCountChanged;

    public void Notify(string title, string? message = null, NotificationSeverity severity = NotificationSeverity.Info)
    {
        _notifications.Insert(0, new Notification(title, message, severity));
        UnreadCountChanged?.Invoke(this, EventArgs.Empty);
    }

    public void MarkAsRead(Notification notification)
    {
    }

    public void MarkAllAsRead()
    {
    }

    public void Remove(Notification notification) => _notifications.Remove(notification);

    public void Clear() => _notifications.Clear();
}

internal sealed class FakeToasts : IToastService
{
    private readonly ObservableCollection<Toast> _toasts = [];

    public FakeToasts()
    {
        Toasts = new ReadOnlyObservableCollection<Toast>(_toasts);
        DismissCommand = new RelayCommand<Toast>(t => Dismiss(t!));
    }

    public ReadOnlyObservableCollection<Toast> Toasts { get; }

    public IRelayCommand<Toast> DismissCommand { get; }

    public Toast Show(string message, NotificationSeverity severity = NotificationSeverity.Info, TimeSpan? duration = null) =>
        ShowPersistent(message, severity, true);

    public Toast ShowPersistent(string message, NotificationSeverity severity = NotificationSeverity.Info, bool isClosable = false)
    {
        var toast = new Toast(message, severity, isClosable);
        _toasts.Add(toast);
        return toast;
    }

    public void Dismiss(Toast toast) => _toasts.Remove(toast);
}

internal sealed class FakeDesktopEntry : IDesktopEntryService
{
    public bool IsSupported { get; init; } = true;

    public Exception? Failure { get; init; }

    public int CreateCount { get; private set; }

    public Task<string> CreateAsync(CancellationToken cancellationToken = default)
    {
        CreateCount++;
        return Failure is null
            ? Task.FromResult("/tmp/applications/gd-save-editor.desktop")
            : Task.FromException<string>(Failure);
    }
}

/// <summary>Polls until <paramref name="condition"/> holds (view models finish their loading on worker threads).</summary>
internal static class Wait
{
    public static async Task UntilAsync(Func<bool> condition, int timeoutMs = 10_000)
    {
        var started = Environment.TickCount64;
        while (!condition())
        {
            if (Environment.TickCount64 - started > timeoutMs)
                throw new TimeoutException("The condition did not become true in time.");
            await Task.Delay(10);
        }
    }
}
