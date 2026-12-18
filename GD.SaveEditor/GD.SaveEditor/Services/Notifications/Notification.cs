using System.Text.Json.Serialization;

namespace GD.SaveEditor.Services.Notifications;

/// <summary>A single entry of the notification center.</summary>
public sealed class Notification : ObservableObject
{
    [JsonConstructor]
    public Notification(Guid id, string title, string? message, NotificationSeverity severity, DateTimeOffset createdAt, bool isRead)
    {
        Id = id;
        Title = title;
        Message = message;
        Severity = severity;
        CreatedAt = createdAt;
        IsRead = isRead;
    }

    public Notification(string title, string? message, NotificationSeverity severity)
        : this(Guid.NewGuid(), title, message, severity, DateTimeOffset.Now, isRead: false)
    {
    }

    public Guid Id { get; }

    public string Title { get; }

    public string? Message { get; }

    [JsonIgnore]
    public bool HasMessage => !string.IsNullOrWhiteSpace(Message);

    public NotificationSeverity Severity { get; }

    // CreatedAt and IsRead are written by hand: the JSON source generator does not see the properties that
    // [ObservableProperty] generates, so they would be missing from notifications.json.

    /// <summary>When the notification was raised (or last repeated, see <see cref="INotificationService.Notify"/>).</summary>
    public DateTimeOffset CreatedAt
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
                OnPropertyChanged(nameof(CreatedAtLocal));
        }
    }

    [JsonIgnore]
    public DateTime CreatedAtLocal => CreatedAt.LocalDateTime;

    public bool IsRead
    {
        get;
        set => SetProperty(ref field, value);
    }
}
