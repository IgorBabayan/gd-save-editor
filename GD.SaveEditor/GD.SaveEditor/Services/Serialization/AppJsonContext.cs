using System.Text.Json.Serialization;
using GD.SaveEditor.Services.Notifications;
using GD.SaveEditor.Services.Settings;

namespace GD.SaveEditor.Services.Serialization;

/// <summary>
/// Source generated (reflection free) JSON metadata of the editor's own files, <c>settings.json</c> and
/// <c>notifications.json</c>: indented, enums by name. Native AOT has no reflection based serializer, so every type
/// written to or read from JSON must be listed here.
/// </summary>
[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(List<Notification>))]
[JsonSerializable(typeof(IEnumerable<Notification>))]
internal sealed partial class AppJsonContext : JsonSerializerContext;
