using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using RadarrCli;
using RadarrMcp.Models;
using RadarrMcp.Services;

namespace RadarrCli.Tests;

/// <summary>Runs the CLI in-process against a substituted IRadarrClient with captured output.</summary>
internal sealed class CliHarness : IDisposable
{
    public IRadarrClient Radarr { get; } = Substitute.For<IRadarrClient>();
    private readonly string _root = Path.Combine(Path.GetTempPath(), "radarr-cli-tests", Guid.NewGuid().ToString("N"));

    public string ConfigFile => Path.Combine(_root, "config.json");

    /// <summary>Fake home directory used for skill installs (RADARR_CLI_HOME).</summary>
    public string Home => Path.Combine(_root, "home");

    public record RunResult(int ExitCode, string Stdout, string Stderr);

    /// <summary>Runs with --url/--api-key supplied (use <paramref name="withConfig"/>=false to omit them).</summary>
    public async Task<RunResult> RunAsync(string[] args, bool withConfig = true, string? stdin = null, bool interactive = false)
    {
        var all = withConfig ? args.Concat(["--url", "http://radarr.test", "--api-key", "0123456789abcdef0123456789abcdef"]).ToArray() : args;
        var env = new Dictionary<string, string?>
        {
            [CliConfig.ConfigPathVariable] = ConfigFile,
            [SkillInstaller.HomeVariable] = Home
        };
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = await CliApplication.RunAsync(
            all, stdout, stderr,
            services => services.AddSingleton(Radarr),
            stdin: new StringReader(stdin ?? ""),
            environment: env,
            interactive: interactive);
        return new RunResult(code, stdout.ToString(), stderr.ToString());
    }

    public static RadarrMovie Movie(int id, string title = "Movie", string path = "/movies/A/Movie", bool monitored = true) => new(
        Id: id, TmdbId: id * 100, ImdbId: null, Title: title, OriginalTitle: null, TitleSlug: null,
        SortTitle: null, Year: 2000, Overview: null, Genres: null, Runtime: 0, Studio: null,
        Status: null, Monitored: monitored, HasFile: true, SizeOnDisk: 0, QualityProfileId: 1,
        RootFolderPath: null, Path: path, Added: null, InCinemas: null, PhysicalRelease: null,
        DigitalRelease: null, Images: null, MovieFile: null, Ratings: null);

    public static RadarrLookupResult Lookup(int tmdbId, string title) => new(
        Id: 0, TmdbId: tmdbId, ImdbId: null, Title: title, OriginalTitle: null, TitleSlug: null, Year: 1999,
        Overview: null, Genres: null, Runtime: 100, Studio: null, Status: null, Monitored: false, HasFile: false,
        Images: null, Ratings: null);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
