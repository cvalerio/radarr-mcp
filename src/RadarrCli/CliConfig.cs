using System.Collections;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using RadarrMcp.Options;

namespace RadarrCli;

/// <summary>Resolves and edits the CLI configuration (config file, environment, command-line overrides).</summary>
internal static class CliConfig
{
    /// <summary>Environment variable that overrides the config file location.</summary>
    internal const string ConfigPathVariable = "RADARR_CLI_CONFIG";

    /// <summary>Snapshot of the process environment (only keys that matter: RADARR__*, RADARR_CLI_CONFIG, RADARR_CLI_HOME, XDG_CONFIG_HOME).</summary>
    internal static Dictionary<string, string?> ReadProcessEnvironment()
    {
        var result = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry e in Environment.GetEnvironmentVariables())
        {
            var key = (string)e.Key;
            if (key.StartsWith("RADARR__", StringComparison.OrdinalIgnoreCase)
                || key.Equals(ConfigPathVariable, StringComparison.OrdinalIgnoreCase)
                || key.Equals(SkillInstaller.HomeVariable, StringComparison.OrdinalIgnoreCase)
                || key.Equals("XDG_CONFIG_HOME", StringComparison.OrdinalIgnoreCase))
                result[key] = e.Value as string;
        }
        return result;
    }

    /// <summary>Config file path: <c>RADARR_CLI_CONFIG</c> or <c>&lt;ApplicationData&gt;/radarr-cli/config.json</c>.</summary>
    internal static string GetConfigFilePath(IReadOnlyDictionary<string, string?> env)
    {
        if (env.TryGetValue(ConfigPathVariable, out var custom) && !string.IsNullOrWhiteSpace(custom))
            return Path.GetFullPath(custom);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return Path.Combine(appData, "radarr-cli", "config.json");
    }

    /// <summary>
    /// Builds the effective configuration. Precedence (high to low): command-line overrides,
    /// RADARR__* environment variables, config file.
    /// </summary>
    internal static IConfigurationRoot Build(
        string configFile, IReadOnlyDictionary<string, string?> env, IReadOnlyDictionary<string, string?> overrides)
    {
        var builder = new ConfigurationBuilder();
        builder.AddJsonFile(configFile, optional: true, reloadOnChange: false);
        builder.AddInMemoryCollection(env
            .Where(kv => kv.Key.StartsWith("RADARR__", StringComparison.OrdinalIgnoreCase))
            .Select(kv => new KeyValuePair<string, string?>(kv.Key.Replace("__", ":"), kv.Value)));
        builder.AddInMemoryCollection(overrides);
        return builder.Build();
    }

    /// <summary>Binds and validates the options. Returns an error message, or null when valid.</summary>
    internal static string? Validate(IConfiguration configuration, out RadarrOptions options)
    {
        options = new RadarrOptions();
        try
        {
            configuration.GetSection("Radarr").Bind(options);
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException)
        {
            return $"Invalid configuration: {ex.Message}";
        }

        var results = new List<ValidationResult>();
        if (Validator.TryValidateObject(options, new ValidationContext(options), results, validateAllProperties: true))
            return null;

        var messages = results.Select(r => r.ErrorMessage).Where(m => !string.IsNullOrEmpty(m));
        return "Invalid configuration: " + string.Join(" ", messages)
            + " Provide --url/--api-key, set RADARR__URL/RADARR__APIKEY, or run 'radarr-cli config set --url <url> --api-key <key>'.";
    }

    /// <summary>First 4 characters followed by an ellipsis (short keys are fully masked).</summary>
    internal static string? MaskApiKey(string? apiKey)
    {
        if (string.IsNullOrEmpty(apiKey)) return null;
        return apiKey.Length > 8 ? apiKey[..4] + "…" : "…";
    }

    /// <summary>Merges the given values into the config file (creating directory and file as needed).</summary>
    internal static void Merge(string configFile, string? url, string? apiKey, int? timeoutMs)
    {
        JsonObject root = new();
        if (File.Exists(configFile))
        {
            var text = File.ReadAllText(configFile);
            if (!string.IsNullOrWhiteSpace(text))
                root = JsonNode.Parse(text) as JsonObject
                    ?? throw new CliInputException($"Config file '{configFile}' is not a JSON object.");
        }

        var radarr = root["Radarr"] as JsonObject ?? new JsonObject();
        if (url is not null) radarr["Url"] = url;
        if (apiKey is not null) radarr["ApiKey"] = apiKey;
        if (timeoutMs is not null) radarr["TimeoutMs"] = timeoutMs.Value;
        root["Radarr"] = radarr;

        var dir = Path.GetDirectoryName(configFile);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(configFile, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

        // The file holds the API key: keep it readable by the current user only on Unix-like systems.
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(configFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }
}
