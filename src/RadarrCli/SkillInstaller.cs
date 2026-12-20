using System.Reflection;

namespace RadarrCli;

/// <summary>A tool ("harness") that reads Agent Skills (folders with a SKILL.md) from a user-level directory.</summary>
/// <param name="Id">Identifier used with <c>--target</c>.</param>
/// <param name="Name">Display name.</param>
/// <param name="SkillsDir">User-level skills directory; the skill goes in <c>SkillsDir/radarr-cli/SKILL.md</c>.</param>
/// <param name="DetectDir">Directory whose existence means the tool is set up on this machine.</param>
internal sealed record SkillTarget(string Id, string Name, string SkillsDir, string DetectDir)
{
    public string SkillFile => Path.Combine(SkillsDir, SkillInstaller.SkillName, "SKILL.md");
    public bool Detected => Directory.Exists(DetectDir);
}

/// <summary>Installs the radarr-cli skill (embedded in this binary) into the skills directory of each chosen tool.</summary>
internal static class SkillInstaller
{
    public const string SkillName = "radarr-cli";

    /// <summary>Overrides the home directory used to locate every skills directory (tests, unusual setups).</summary>
    public const string HomeVariable = "RADARR_CLI_HOME";

    private const string ResourceName = "radarr-cli.SKILL.md";

    private static readonly Lazy<string> EmbeddedSkill = new(() =>
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Embedded resource {ResourceName} is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    /// <summary>The SKILL.md content shipped with this version of the CLI.</summary>
    public static string SkillContent => EmbeddedSkill.Value;

    /// <summary>Every supported tool, with paths resolved for the current user.</summary>
    public static IReadOnlyList<SkillTarget> GetTargets(IReadOnlyDictionary<string, string?> env)
    {
        var homeOverridden = env.TryGetValue(HomeVariable, out var h) && !string.IsNullOrWhiteSpace(h);
        var home = homeOverridden ? h! : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        // OpenCode follows the XDG layout on every OS (~/.config unless XDG_CONFIG_HOME is set).
        // An explicit home override wins so that everything stays under it.
        var xdgConfig = !homeOverridden && env.TryGetValue("XDG_CONFIG_HOME", out var x) && !string.IsNullOrWhiteSpace(x)
            ? x!
            : Path.Combine(home, ".config");

        string In(params string[] parts) => Path.Combine([home, .. parts]);

        return
        [
            new("claude", "Claude Code", In(".claude", "skills"), In(".claude")),
            new("cursor", "Cursor", In(".cursor", "skills"), In(".cursor")),
            // ~/.agents/skills is Codex's user skills directory; Gemini CLI, Copilot and OpenCode read it too.
            new("codex", "Codex CLI (shared ~/.agents/skills)", In(".agents", "skills"), In(".codex")),
            new("copilot", "GitHub Copilot", In(".copilot", "skills"), In(".copilot")),
            new("gemini", "Gemini CLI", In(".gemini", "skills"), In(".gemini")),
            new("opencode", "OpenCode", Path.Combine(xdgConfig, "opencode", "skills"), Path.Combine(xdgConfig, "opencode")),
        ];
    }

    /// <summary>Resolves <c>--target</c> values (repeatable and/or comma-separated) to targets.</summary>
    public static List<SkillTarget> Resolve(IReadOnlyList<SkillTarget> all, IEnumerable<string> ids)
    {
        var result = new List<SkillTarget>();
        foreach (var raw in ids.SelectMany(v => v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)))
        {
            if (raw.Equals("all", StringComparison.OrdinalIgnoreCase))
                return [.. all];
            var target = all.FirstOrDefault(t => t.Id.Equals(raw, StringComparison.OrdinalIgnoreCase))
                ?? throw new CliInputException($"Unknown target '{raw}'. Valid targets: {string.Join(", ", all.Select(t => t.Id))}, all.");
            if (!result.Contains(target)) result.Add(target);
        }
        if (result.Count == 0)
            throw new CliInputException("No target given.");
        return result;
    }

    /// <summary>Asks on <paramref name="prompt"/> which targets to use; reads the answer from <paramref name="input"/>.
    /// An empty answer picks <paramref name="defaults"/> (when there are any).</summary>
    public static List<SkillTarget> Prompt(IReadOnlyList<SkillTarget> all, TextReader input, TextWriter prompt, string verb,
        IReadOnlyList<SkillTarget> defaults)
    {
        prompt.WriteLine($"{verb} the {SkillName} skill for which tools?");
        for (var i = 0; i < all.Count; i++)
        {
            var t = all[i];
            var state = File.Exists(t.SkillFile) ? "installed" : t.Detected ? "detected" : "not found";
            prompt.WriteLine($"  {i + 1}) {t.Name,-38} {t.SkillsDir}  ({state})");
        }
        prompt.WriteLine("  a) All");

        var defaultText = defaults.Count > 0
            ? string.Join(",", defaults.Select(t => all.ToList().IndexOf(t) + 1))
            : null;

        while (true)
        {
            prompt.Write(defaultText is null
                ? "Numbers separated by commas, or 'a' for all: "
                : $"Numbers separated by commas, or 'a' for all [{defaultText}]: ");
            prompt.Flush();

            var line = input.ReadLine()
                ?? throw new CliInputException("No selection made (end of input).");
            line = line.Trim();
            if (line.Length == 0)
            {
                if (defaultText is not null) return [.. defaults];
                continue;
            }
            if (line.Equals("a", StringComparison.OrdinalIgnoreCase) || line.Equals("all", StringComparison.OrdinalIgnoreCase))
                return [.. all];

            var chosen = new List<SkillTarget>();
            var valid = true;
            foreach (var part in line.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries))
            {
                if (int.TryParse(part, out var n) && n >= 1 && n <= all.Count)
                {
                    if (!chosen.Contains(all[n - 1])) chosen.Add(all[n - 1]);
                }
                else
                {
                    prompt.WriteLine($"'{part}' is not one of 1-{all.Count} or 'a'.");
                    valid = false;
                    break;
                }
            }
            if (valid && chosen.Count > 0) return chosen;
        }
    }

    /// <summary>Writes SKILL.md for one target. Returns installed / updated / unchanged.</summary>
    public static string Install(SkillTarget target)
    {
        var file = target.SkillFile;
        if (File.Exists(file))
        {
            if (File.ReadAllText(file) == SkillContent) return "unchanged";
            File.WriteAllText(file, SkillContent);
            return "updated";
        }
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, SkillContent);
        return "installed";
    }

    /// <summary>Removes SKILL.md (and the skill folder if it is then empty). Returns removed / notInstalled.</summary>
    public static string Uninstall(SkillTarget target)
    {
        var file = target.SkillFile;
        if (!File.Exists(file)) return "notInstalled";
        File.Delete(file);
        var dir = Path.GetDirectoryName(file)!;
        if (!Directory.EnumerateFileSystemEntries(dir).Any())
            Directory.Delete(dir);
        return "removed";
    }

    /// <summary>Whether the installed copy matches this binary's skill (null when not installed).</summary>
    public static bool? IsUpToDate(SkillTarget target) =>
        File.Exists(target.SkillFile) ? File.ReadAllText(target.SkillFile) == SkillContent : null;
}
