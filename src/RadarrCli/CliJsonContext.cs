using System.Text.Json.Serialization;
using RadarrMcp.Tools;

namespace RadarrCli;

/// <summary>Result of <c>config show</c> / <c>config set</c>.</summary>
/// <param name="Url">Effective Radarr base URL (null when not configured).</param>
/// <param name="ApiKey">Masked API key (null when not configured).</param>
/// <param name="TimeoutMs">Effective per-request timeout in milliseconds.</param>
/// <param name="ConfigFile">Path of the config file (it may not exist yet).</param>
/// <param name="ConfigFileExists">Whether the config file currently exists.</param>
public sealed record ConfigInfo(string? Url, string? ApiKey, int TimeoutMs, string ConfigFile, bool ConfigFileExists);

/// <summary>Result of <c>config path</c>.</summary>
/// <param name="Path">Path of the config file.</param>
public sealed record ConfigPathInfo(string Path);

/// <summary>One element of the array sent to the multi-search tool.</summary>
/// <param name="Query">Search text.</param>
/// <param name="Limit">Maximum results.</param>
public sealed record SearchRequestItem(string Query, int Limit);

/// <summary>Source-generated JSON metadata for CLI-local types (camelCase, case-insensitive on read).</summary>
[JsonSerializable(typeof(ConfigInfo))]
[JsonSerializable(typeof(ConfigPathInfo))]
[JsonSerializable(typeof(List<SearchRequestItem>))]
[JsonSerializable(typeof(AddMovieRequest[]))]
[JsonSerializable(typeof(int[]))]
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
internal sealed partial class CliJsonContext : JsonSerializerContext;
