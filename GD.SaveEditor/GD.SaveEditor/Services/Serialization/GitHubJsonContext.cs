using System.Text.Json.Serialization;
using GD.SaveEditor.Services.Updates;

namespace GD.SaveEditor.Services.Serialization;

/// <summary>Source generated (reflection free) JSON metadata of the GitHub REST API answers (snake_case names).</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(GitHubUpdateService.ReleaseDto))]
internal sealed partial class GitHubJsonContext : JsonSerializerContext;
