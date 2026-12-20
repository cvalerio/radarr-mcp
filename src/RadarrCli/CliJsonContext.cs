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

/// <summary>Outcome of <c>skill install</c> / <c>skill uninstall</c> for one tool.</summary>
/// <param name="Target">Target id (claude, cursor, ...).</param>
/// <param name="Name">Tool display name.</param>
/// <param name="Path">Path of the SKILL.md file.</param>
/// <param name="Status">installed, updated, unchanged, removed, notInstalled or failed.</param>
/// <param name="Message">Error message when <paramref name="Status"/> is failed.</param>
public sealed record SkillTargetResult(string Target, string Name, string Path, string Status, string? Message = null);

/// <summary>Result of <c>skill install</c> / <c>skill uninstall</c>.</summary>
/// <param name="Skill">Skill name.</param>
/// <param name="Results">One entry per chosen tool.</param>
/// <param name="Error">Set when at least one tool failed (makes the exit code 1).</param>
public sealed record SkillCommandResult(string Skill, List<SkillTargetResult> Results, string? Error = null);

/// <summary>One row of <c>skill list</c>.</summary>
/// <param name="Target">Target id for --target.</param>
/// <param name="Name">Tool display name.</param>
/// <param name="SkillsDir">The tool's user-level skills directory.</param>
/// <param name="Detected">Whether the tool's config directory exists on this machine.</param>
/// <param name="Installed">Whether the skill is installed for this tool.</param>
/// <param name="UpToDate">Whether the installed copy matches this CLI version (null when not installed).</param>
public sealed record SkillTargetInfo(string Target, string Name, string SkillsDir, bool Detected, bool Installed, bool? UpToDate);

/// <summary>Result of <c>skill list</c>.</summary>
/// <param name="Skill">Skill name.</param>
/// <param name="Targets">Every supported tool.</param>
public sealed record SkillListResult(string Skill, List<SkillTargetInfo> Targets);

/// <summary>Result of <c>skill show</c>.</summary>
/// <param name="Skill">Skill name.</param>
/// <param name="Content">SKILL.md text.</param>
public sealed record SkillContentInfo(string Skill, string Content);

/// <summary>Source-generated JSON metadata for CLI-local types (camelCase, case-insensitive on read).</summary>
[JsonSerializable(typeof(ConfigInfo))]
[JsonSerializable(typeof(ConfigPathInfo))]
[JsonSerializable(typeof(SkillCommandResult))]
[JsonSerializable(typeof(SkillListResult))]
[JsonSerializable(typeof(SkillContentInfo))]
[JsonSerializable(typeof(List<SearchRequestItem>))]
[JsonSerializable(typeof(AddMovieRequest[]))]
[JsonSerializable(typeof(int[]))]
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
internal sealed partial class CliJsonContext : JsonSerializerContext;
