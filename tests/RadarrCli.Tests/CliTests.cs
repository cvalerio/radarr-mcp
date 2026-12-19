using System.Text.Json;
using NSubstitute;
using RadarrMcp.Models;
using RadarrMcp.Services;
using Xunit;

namespace RadarrCli.Tests;

public class CliTests : IDisposable
{
    private readonly CliHarness _cli = new();
    private IRadarrClient Radarr => _cli.Radarr;

    public void Dispose() => _cli.Dispose();

    private void LookupReturns(params RadarrLookupResult[] results) =>
        Radarr.LookupMoviesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result<List<RadarrLookupResult>>.Ok(results.ToList()));

    [Fact]
    public async Task Search_PassesQueryAndLimit_AndPrintsToolJson()
    {
        LookupReturns(CliHarness.Lookup(1, "Alien"), CliHarness.Lookup(2, "Aliens"), CliHarness.Lookup(3, "Alien 3"));

        var r = await _cli.RunAsync(["search", "alien", "--limit", "2"]);

        Assert.Equal(0, r.ExitCode);
        await Radarr.Received(1).LookupMoviesAsync("alien", Arg.Any<CancellationToken>());
        using var doc = JsonDocument.Parse(r.Stdout);
        Assert.Equal(2, doc.RootElement.GetArrayLength());
        Assert.Equal("Alien", doc.RootElement[0].GetProperty("Title").GetString());
        Assert.DoesNotContain('\n', r.Stdout.TrimEnd());
    }

    [Fact]
    public async Task Search_DefaultLimitIsFive()
    {
        LookupReturns(Enumerable.Range(1, 8).Select(i => CliHarness.Lookup(i, $"M{i}")).ToArray());

        var r = await _cli.RunAsync(["search", "m"]);

        using var doc = JsonDocument.Parse(r.Stdout);
        Assert.Equal(5, doc.RootElement.GetArrayLength());
    }

    [Fact]
    public async Task ToolErrorEnvelope_ExitsWithOne()
    {
        Radarr.LookupMoviesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result<List<RadarrLookupResult>>.Fail("boom"));

        var r = await _cli.RunAsync(["search", "alien"]);

        Assert.Equal(1, r.ExitCode);
        using var doc = JsonDocument.Parse(r.Stdout);
        Assert.Equal("boom", doc.RootElement.GetProperty("Error").GetString());
    }

    [Fact]
    public async Task ToolValidationError_ExitsWithOne()
    {
        var r = await _cli.RunAsync(["search", "alien", "--limit", "99"]);

        Assert.Equal(1, r.ExitCode);
        Assert.Contains("limit", r.Stdout);
    }

    [Fact]
    public async Task ParseError_ExitsWithTwo_AndKeepsStdoutClean()
    {
        var r = await _cli.RunAsync(["search"]);

        Assert.Equal(2, r.ExitCode);
        Assert.Equal("", r.Stdout);
        Assert.NotEqual("", r.Stderr);

        var unknown = await _cli.RunAsync(["frobnicate"]);
        Assert.Equal(2, unknown.ExitCode);
    }

    [Fact]
    public async Task Help_PrintsToStdoutAndExitsZero()
    {
        var r = await _cli.RunAsync(["--help"], withConfig: false);

        Assert.Equal(0, r.ExitCode);
        Assert.Contains("Command-line client for Radarr v3", r.Stdout);
        Assert.Contains("search-many", r.Stdout);
    }

    [Fact]
    public async Task Pretty_IndentsOutput()
    {
        LookupReturns(CliHarness.Lookup(1, "Alien"));

        var r = await _cli.RunAsync(["search", "alien", "--pretty"]);

        Assert.Equal(0, r.ExitCode);
        Assert.Contains("\n  ", r.Stdout);
        using var doc = JsonDocument.Parse(r.Stdout);
        Assert.Equal(1, doc.RootElement.GetArrayLength());
    }

    [Fact]
    public async Task UpdateMany_AcceptsInlineJson()
    {
        Radarr.GetMovieAsync(5, Arg.Any<CancellationToken>()).Returns(Result<RadarrMovie>.Ok(CliHarness.Movie(5)));
        Radarr.UpdateMovieAsync(5, Arg.Any<RadarrMovie>(), Arg.Any<CancellationToken>())
            .Returns(ci => Result<RadarrMovie>.Ok(ci.ArgAt<RadarrMovie>(1)));

        var r = await _cli.RunAsync(["update-many", "--json", """[{"radarrId":5,"monitored":false}]"""]);

        Assert.Equal(0, r.ExitCode);
        await Radarr.Received(1).UpdateMovieAsync(5, Arg.Is<RadarrMovie>(m => !m.Monitored), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UpdateMany_ReadsJsonFromFile()
    {
        var file = Path.Combine(Path.GetDirectoryName(_cli.ConfigFile)!, "updates.json");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await File.WriteAllTextAsync(file, """[{"radarrId":6,"qualityProfileId":4}]""");
        Radarr.GetMovieAsync(6, Arg.Any<CancellationToken>()).Returns(Result<RadarrMovie>.Ok(CliHarness.Movie(6)));
        Radarr.UpdateMovieAsync(6, Arg.Any<RadarrMovie>(), Arg.Any<CancellationToken>())
            .Returns(ci => Result<RadarrMovie>.Ok(ci.ArgAt<RadarrMovie>(1)));

        var r = await _cli.RunAsync(["update-many", "--json", "@" + file]);

        Assert.Equal(0, r.ExitCode);
        await Radarr.Received(1).UpdateMovieAsync(6, Arg.Is<RadarrMovie>(m => m.QualityProfileId == 4), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UpdateMany_ReadsJsonFromStdin()
    {
        Radarr.GetMovieAsync(7, Arg.Any<CancellationToken>()).Returns(Result<RadarrMovie>.Ok(CliHarness.Movie(7)));
        Radarr.UpdateMovieAsync(7, Arg.Any<RadarrMovie>(), Arg.Any<CancellationToken>())
            .Returns(ci => Result<RadarrMovie>.Ok(ci.ArgAt<RadarrMovie>(1)));

        var r = await _cli.RunAsync(["update-many", "--json", "-"], stdin: """[{"radarrId":7,"monitored":false}]""");

        Assert.Equal(0, r.ExitCode);
        await Radarr.Received(1).UpdateMovieAsync(7, Arg.Any<RadarrMovie>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task MissingJsonFile_IsErrorEnvelope()
    {
        var r = await _cli.RunAsync(["update-many", "--json", "@does-not-exist.json"]);

        Assert.Equal(1, r.ExitCode);
        Assert.Contains("not found", r.Stdout);
    }

    [Fact]
    public async Task MoveDryRun_MapsToDryRunAndDoesNotMove()
    {
        Radarr.GetRootFoldersAsync(Arg.Any<CancellationToken>()).Returns(Result<List<RadarrRootFolder>>.Ok(
            [new RadarrRootFolder(1, "/movies/A", 0), new RadarrRootFolder(2, "/movies/T", 0)]));
        Radarr.GetLibraryAsync(Arg.Any<CancellationToken>()).Returns(Result<List<RadarrMovie>>.Ok(
            [CliHarness.Movie(1, "Alien", "/movies/A/Alien (1979)")]));

        var r = await _cli.RunAsync(["move", "1", "--to", "/movies/T", "--dry-run"]);

        Assert.Equal(0, r.ExitCode);
        using var doc = JsonDocument.Parse(r.Stdout);
        Assert.True(doc.RootElement.GetProperty("dryRun").GetBoolean());
        Assert.True(doc.RootElement.GetProperty("moveFiles").GetBoolean());
        await Radarr.DidNotReceive().MoveMoviesAsync(Arg.Any<RadarrMovieEditorMoveRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Move_RequiresTo()
    {
        var r = await _cli.RunAsync(["move", "1"]);

        Assert.Equal(2, r.ExitCode);
    }

    [Fact]
    public async Task Movies_FetchesEveryId()
    {
        Radarr.GetMovieAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(ci => Result<RadarrMovie>.Ok(CliHarness.Movie(ci.ArgAt<int>(0))));

        var r = await _cli.RunAsync(["movies", "1", "2", "3"]);

        Assert.Equal(0, r.ExitCode);
        await Radarr.Received(1).GetMovieAsync(1, Arg.Any<CancellationToken>());
        await Radarr.Received(1).GetMovieAsync(2, Arg.Any<CancellationToken>());
        await Radarr.Received(1).GetMovieAsync(3, Arg.Any<CancellationToken>());
        await Radarr.Received(3).GetMovieAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SearchMany_BuildsRequestsFromPositionalQueries()
    {
        LookupReturns(CliHarness.Lookup(1, "X"));

        var r = await _cli.RunAsync(["search-many", "alien", "heat", "-l", "1"]);

        Assert.Equal(0, r.ExitCode);
        await Radarr.Received(1).LookupMoviesAsync("alien", Arg.Any<CancellationToken>());
        await Radarr.Received(1).LookupMoviesAsync("heat", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SearchMany_WithoutInput_IsError()
    {
        var r = await _cli.RunAsync(["search-many"]);

        Assert.Equal(1, r.ExitCode);
    }

    [Fact]
    public async Task Add_AppliesOptionsToEveryId()
    {
        Radarr.GetQualityProfilesAsync(Arg.Any<CancellationToken>())
            .Returns(Result<List<RadarrQualityProfile>>.Ok([new RadarrQualityProfile(1, "Any")]));
        Radarr.GetRootFoldersAsync(Arg.Any<CancellationToken>())
            .Returns(Result<List<RadarrRootFolder>>.Ok([new RadarrRootFolder(1, "/movies", 0)]));
        Radarr.LookupMovieByTmdbIdAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Result<List<RadarrLookupResult>>.Fail("not found"));

        var r = await _cli.RunAsync(["add", "10", "20", "--quality-profile-id", "7", "--monitored", "false"]);

        Assert.Equal(0, r.ExitCode);
        await Radarr.Received(1).LookupMovieByTmdbIdAsync(10, Arg.Any<CancellationToken>());
        await Radarr.Received(1).LookupMovieByTmdbIdAsync(20, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Add_WithoutIdsOrJson_IsError()
    {
        var r = await _cli.RunAsync(["add"]);

        Assert.Equal(1, r.ExitCode);
    }

    [Fact]
    public async Task Update_BoolOptionTakesExplicitValue()
    {
        Radarr.GetMovieAsync(9, Arg.Any<CancellationToken>()).Returns(Result<RadarrMovie>.Ok(CliHarness.Movie(9)));
        Radarr.UpdateMovieAsync(9, Arg.Any<RadarrMovie>(), Arg.Any<CancellationToken>())
            .Returns(ci => Result<RadarrMovie>.Ok(ci.ArgAt<RadarrMovie>(1)));

        var r = await _cli.RunAsync(["update", "9", "--monitored", "false"]);

        Assert.Equal(0, r.ExitCode);
        await Radarr.Received(1).UpdateMovieAsync(9, Arg.Is<RadarrMovie>(m => !m.Monitored), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task MissingConfig_ExitsOneWithErrorEnvelope()
    {
        var r = await _cli.RunAsync(["status"], withConfig: false);

        Assert.Equal(1, r.ExitCode);
        using var doc = JsonDocument.Parse(r.Stdout);
        Assert.Contains("RADARR__URL", doc.RootElement.GetProperty("Error").GetString());
        Assert.Equal("status", doc.RootElement.GetProperty("Tool").GetString());
        await Radarr.DidNotReceiveWithAnyArgs().GetSystemStatusAsync(default);
    }

    [Fact]
    public async Task ConfigSetThenShow_UsesFileAndMasksApiKey()
    {
        var set = await _cli.RunAsync(
            ["config", "set", "--url", "http://radarr:7878", "--api-key", "abcdef0123456789abcdef0123456789", "--timeout-ms", "20000"],
            withConfig: false);

        Assert.Equal(0, set.ExitCode);
        Assert.True(File.Exists(_cli.ConfigFile));

        var show = await _cli.RunAsync(["config", "show"], withConfig: false);

        Assert.Equal(0, show.ExitCode);
        using var doc = JsonDocument.Parse(show.Stdout);
        Assert.Equal("http://radarr:7878", doc.RootElement.GetProperty("url").GetString());
        Assert.Equal("abcd…", doc.RootElement.GetProperty("apiKey").GetString());
        Assert.Equal(20000, doc.RootElement.GetProperty("timeoutMs").GetInt32());
        Assert.Equal(_cli.ConfigFile, doc.RootElement.GetProperty("configFile").GetString());
        Assert.DoesNotContain("0123456789", show.Stdout);

        // The saved file is enough to run a Radarr command (no flags).
        Radarr.GetSystemStatusAsync(Arg.Any<CancellationToken>()).Returns(Result<RadarrSystemStatus>.Fail("x"));
        Radarr.GetHealthAsync(Arg.Any<CancellationToken>()).Returns(Result<List<RadarrHealthCheck>>.Fail("x"));
        var status = await _cli.RunAsync(["status"], withConfig: false);
        Assert.DoesNotContain("RADARR__URL", status.Stdout);
    }

    [Fact]
    public async Task ConfigSet_MergesWithExistingFile()
    {
        await _cli.RunAsync(["config", "set", "--url", "http://one"], withConfig: false);
        await _cli.RunAsync(["config", "set", "--api-key", "secretsecretsecret"], withConfig: false);

        var show = await _cli.RunAsync(["config", "show"], withConfig: false);

        using var doc = JsonDocument.Parse(show.Stdout);
        Assert.Equal("http://one", doc.RootElement.GetProperty("url").GetString());
        Assert.Equal("secr…", doc.RootElement.GetProperty("apiKey").GetString());
    }

    [Fact]
    public async Task ConfigSet_WithoutValues_IsError()
    {
        var r = await _cli.RunAsync(["config", "set"], withConfig: false);

        Assert.Equal(1, r.ExitCode);
    }

    [Fact]
    public async Task ConfigPath_PrintsPath()
    {
        var r = await _cli.RunAsync(["config", "path"], withConfig: false);

        Assert.Equal(0, r.ExitCode);
        using var doc = JsonDocument.Parse(r.Stdout);
        Assert.Equal(_cli.ConfigFile, doc.RootElement.GetProperty("path").GetString());
    }
}
