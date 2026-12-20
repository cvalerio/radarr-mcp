using System.Text.Json;
using Xunit;

namespace RadarrCli.Tests;

public class SkillCommandTests : IDisposable
{
    private readonly CliHarness _cli = new();

    public void Dispose() => _cli.Dispose();

    private string SkillFile(params string[] dir) =>
        Path.Combine([_cli.Home, .. dir, "radarr-cli", "SKILL.md"]);

    private static JsonElement Results(string stdout) =>
        JsonDocument.Parse(stdout).RootElement.GetProperty("results");

    [Fact]
    public void EmbeddedSkill_MatchesRepositoryFile()
    {
        var repoFile = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "skills", "radarr-cli", "SKILL.md");
        Assert.Equal(File.ReadAllText(repoFile), SkillInstaller.SkillContent);
        Assert.StartsWith("---", SkillInstaller.SkillContent);
    }

    [Fact]
    public async Task Install_WithTargets_WritesSkillForEachTool()
    {
        var r = await _cli.RunAsync(["skill", "install", "--target", "claude,cursor", "-t", "opencode"], withConfig: false);

        Assert.Equal(0, r.ExitCode);
        Assert.Equal(SkillInstaller.SkillContent, File.ReadAllText(SkillFile(".claude", "skills")));
        Assert.True(File.Exists(SkillFile(".cursor", "skills")));
        Assert.True(File.Exists(SkillFile(".config", "opencode", "skills")));
        Assert.False(File.Exists(SkillFile(".gemini", "skills")));

        var results = Results(r.Stdout);
        Assert.Equal(3, results.GetArrayLength());
        Assert.All(results.EnumerateArray(), e => Assert.Equal("installed", e.GetProperty("status").GetString()));
    }

    [Fact]
    public async Task Install_All_CoversEveryTool()
    {
        var r = await _cli.RunAsync(["skill", "install", "--all"], withConfig: false);

        Assert.Equal(0, r.ExitCode);
        Assert.Equal(6, Results(r.Stdout).GetArrayLength());
        Assert.True(File.Exists(SkillFile(".agents", "skills")));
        Assert.True(File.Exists(SkillFile(".copilot", "skills")));
    }

    [Fact]
    public async Task Install_Twice_ReportsUnchanged_AndRefreshesOldCopy()
    {
        await _cli.RunAsync(["skill", "install", "-t", "claude"], withConfig: false);
        var again = await _cli.RunAsync(["skill", "install", "-t", "claude"], withConfig: false);
        Assert.Equal("unchanged", Results(again.Stdout)[0].GetProperty("status").GetString());

        File.WriteAllText(SkillFile(".claude", "skills"), "old");
        var updated = await _cli.RunAsync(["skill", "install", "-t", "claude"], withConfig: false);
        Assert.Equal("updated", Results(updated.Stdout)[0].GetProperty("status").GetString());
        Assert.Equal(SkillInstaller.SkillContent, File.ReadAllText(SkillFile(".claude", "skills")));
    }

    [Fact]
    public async Task Install_UnknownTarget_IsErrorEnvelope()
    {
        var r = await _cli.RunAsync(["skill", "install", "-t", "vim"], withConfig: false);

        Assert.Equal(1, r.ExitCode);
        Assert.Contains("Unknown target 'vim'", JsonDocument.Parse(r.Stdout).RootElement.GetProperty("Error").GetString());
    }

    [Fact]
    public async Task Install_NoTargetAndNotInteractive_IsUsageError()
    {
        var r = await _cli.RunAsync(["skill", "install"], withConfig: false);

        Assert.Equal(2, r.ExitCode);
        Assert.Equal("", r.Stdout);
        Assert.Contains("--target", r.Stderr);
    }

    [Fact]
    public async Task Install_Interactive_InstallsChosenNumbers()
    {
        var r = await _cli.RunAsync(["skill", "install"], withConfig: false, stdin: "1,5\n", interactive: true);

        Assert.Equal(0, r.ExitCode);
        Assert.Contains("a) All", r.Stderr);
        Assert.True(File.Exists(SkillFile(".claude", "skills")));
        Assert.True(File.Exists(SkillFile(".gemini", "skills")));
        Assert.Equal(2, Results(r.Stdout).GetArrayLength());
    }

    [Fact]
    public async Task Install_Interactive_All()
    {
        var r = await _cli.RunAsync(["skill", "install"], withConfig: false, stdin: "a\n", interactive: true);

        Assert.Equal(0, r.ExitCode);
        Assert.Equal(6, Results(r.Stdout).GetArrayLength());
    }

    [Fact]
    public async Task Install_Interactive_EmptyAnswerPicksDetectedTools()
    {
        Directory.CreateDirectory(Path.Combine(_cli.Home, ".cursor"));

        var r = await _cli.RunAsync(["skill", "install"], withConfig: false, stdin: "\n", interactive: true);

        Assert.Equal(0, r.ExitCode);
        Assert.Contains("(detected)", r.Stderr);
        var results = Results(r.Stdout);
        Assert.Equal(1, results.GetArrayLength());
        Assert.Equal("cursor", results[0].GetProperty("target").GetString());
    }

    [Fact]
    public async Task Install_Interactive_InvalidThenValidAnswer_AsksAgain()
    {
        var r = await _cli.RunAsync(["skill", "install"], withConfig: false, stdin: "9\n2\n", interactive: true);

        Assert.Equal(0, r.ExitCode);
        Assert.Contains("'9' is not one of", r.Stderr);
        Assert.Equal("cursor", Results(r.Stdout)[0].GetProperty("target").GetString());
    }

    [Fact]
    public async Task Install_Interactive_EndOfInput_IsError()
    {
        var r = await _cli.RunAsync(["skill", "install"], withConfig: false, stdin: "", interactive: true);

        Assert.Equal(1, r.ExitCode);
        Assert.Contains("No selection", r.Stdout);
    }

    [Fact]
    public async Task Uninstall_RemovesSkillFolder_AndReportsMissing()
    {
        await _cli.RunAsync(["skill", "install", "-t", "claude"], withConfig: false);

        var r = await _cli.RunAsync(["skill", "uninstall", "-t", "claude,cursor"], withConfig: false);

        Assert.Equal(0, r.ExitCode);
        var results = Results(r.Stdout);
        Assert.Equal("removed", results[0].GetProperty("status").GetString());
        Assert.Equal("notInstalled", results[1].GetProperty("status").GetString());
        Assert.False(Directory.Exists(Path.GetDirectoryName(SkillFile(".claude", "skills"))));
        Assert.True(Directory.Exists(Path.Combine(_cli.Home, ".claude", "skills")));
    }

    [Fact]
    public async Task List_ShowsDetectionAndInstallState()
    {
        Directory.CreateDirectory(Path.Combine(_cli.Home, ".gemini"));
        await _cli.RunAsync(["skill", "install", "-t", "claude"], withConfig: false);
        File.WriteAllText(SkillFile(".claude", "skills"), "old");

        var r = await _cli.RunAsync(["skill", "list"], withConfig: false);

        Assert.Equal(0, r.ExitCode);
        var targets = JsonDocument.Parse(r.Stdout).RootElement.GetProperty("targets").EnumerateArray()
            .ToDictionary(t => t.GetProperty("target").GetString()!);
        Assert.Equal(6, targets.Count);
        Assert.True(targets["claude"].GetProperty("installed").GetBoolean());
        Assert.False(targets["claude"].GetProperty("upToDate").GetBoolean());
        Assert.True(targets["gemini"].GetProperty("detected").GetBoolean());
        Assert.False(targets["gemini"].GetProperty("installed").GetBoolean());
        Assert.False(targets["gemini"].TryGetProperty("upToDate", out _));
    }

    [Fact]
    public async Task Show_PrintsEmbeddedSkill()
    {
        var r = await _cli.RunAsync(["skill", "show"], withConfig: false);

        Assert.Equal(0, r.ExitCode);
        Assert.Equal(SkillInstaller.SkillContent, JsonDocument.Parse(r.Stdout).RootElement.GetProperty("content").GetString());
    }
}
