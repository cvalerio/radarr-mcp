using System.CommandLine;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using RadarrMcp;
using RadarrMcp.Tools;

namespace RadarrCli;

/// <summary>
/// Entry point of the CLI, structured so tests can run it in-process with captured output.
/// Every Radarr command is a thin wrapper over the same tool class the MCP server uses.
/// </summary>
public static class CliApplication
{
    /// <summary>Runs the CLI and returns the process exit code (0 ok, 1 tool/config error, 2 usage error).</summary>
    /// <param name="args">Command-line arguments.</param>
    /// <param name="stdout">Writer for the JSON result (and help text).</param>
    /// <param name="stderr">Writer for progress messages and usage errors.</param>
    /// <param name="configureServices">Optional hook to override registrations (tests replace IRadarrClient).</param>
    /// <param name="ct">Cancellation token (Ctrl+C in the real process).</param>
    /// <param name="stdin">Reader used for <c>-</c> JSON inputs (defaults to Console.In).</param>
    /// <param name="environment">Environment snapshot (defaults to the process environment).</param>
    /// <param name="interactive">Whether commands may prompt on stderr and read the answer from stdin
    /// (defaults to true only when stdin is the real console and not redirected).</param>
    public static async Task<int> RunAsync(
        string[] args,
        TextWriter stdout,
        TextWriter stderr,
        Action<IServiceCollection>? configureServices = null,
        CancellationToken ct = default,
        TextReader? stdin = null,
        IReadOnlyDictionary<string, string?>? environment = null,
        bool? interactive = null)
    {
        var runner = new Runner(stdout, stderr, stdin ?? Console.In, configureServices,
            environment ?? CliConfig.ReadProcessEnvironment(),
            interactive ?? (stdin is null && !Console.IsInputRedirected));
        var root = runner.BuildRootCommand();
        var invocation = new InvocationConfiguration { Output = stdout, Error = stderr, EnableDefaultExceptionHandler = false };
        try
        {
            var parse = root.Parse(args, new ParserConfiguration { ResponseFileTokenReplacer = null });
            if (parse.Errors.Count > 0)
            {
                // Usage error: details on stderr only (stdout stays reserved for JSON), exit code 2.
                foreach (var error in parse.Errors)
                    await stderr.WriteLineAsync(error.Message);
                await stderr.WriteLineAsync("Use --help to see usage.");
                return 2;
            }

            return await parse.InvokeAsync(invocation, ct);
        }
        catch (OperationCanceledException)
        {
            await stderr.WriteLineAsync("Cancelled.");
            return 130;
        }
    }

    private sealed class Runner(
        TextWriter stdout, TextWriter stderr, TextReader stdin,
        Action<IServiceCollection>? configureServices, IReadOnlyDictionary<string, string?> env,
        bool interactive)
    {
        private static readonly JsonWriterOptions PrettyOptions = new()
        {
            Indented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        private readonly Option<string> _url = new("--url")
        { Description = "Radarr base URL, e.g. http://radarr:7878 (overrides RADARR__URL and the config file).", Recursive = true };
        private readonly Option<string> _apiKey = new("--api-key")
        { Description = "Radarr API key (overrides RADARR__APIKEY and the config file).", Recursive = true };
        private readonly Option<int> _timeoutMs = new("--timeout-ms")
        { Description = "Per-request timeout in milliseconds, 1000-300000 (default 15000).", Recursive = true };
        private readonly Option<bool> _pretty = new("--pretty")
        { Description = "Indent the JSON output.", Recursive = true };
        private readonly Option<bool> _verbose = new("--verbose")
        { Description = "Write debug logs to stderr.", Recursive = true };

        public RootCommand BuildRootCommand()
        {
            var root = new RootCommand(
                "Command-line client for Radarr v3 (same operations as the RadarrMcp MCP server). Outputs JSON.");
            root.Options.Add(_url);
            root.Options.Add(_apiKey);
            root.Options.Add(_timeoutMs);
            root.Options.Add(_pretty);
            root.Options.Add(_verbose);

            Commands.Register(root, this);
            return root;
        }

        // ── Execution plumbing ────────────────────────────────────────────────

        public delegate Task<string> ToolCall(ParseResult pr, IServiceProvider sp, CancellationToken ct);

        /// <summary>Registers a command that calls a Radarr tool: validates config, runs, prints JSON, maps exit code.</summary>
        public void AddTool(Command parent, Command cmd, ToolCall call)
        {
            cmd.SetAction((pr, ct) => ExecuteAsync(pr, cmd.Name, call, ct));
            parent.Subcommands.Add(cmd);
        }

        /// <summary>Registers a command that needs no Radarr connection (config and skill subcommands).</summary>
        public void AddLocal(Command parent, Command cmd, Func<ParseResult, string> run)
        {
            var name = $"{parent.Name} {cmd.Name}";
            cmd.SetAction(pr =>
            {
                try { return Emit(pr, run(pr)); }
                catch (CliUsageException ex)
                {
                    stderr.WriteLine(ex.Message);
                    stderr.WriteLine("Use --help to see usage.");
                    return 2;
                }
                catch (CliInputException ex) { return Emit(pr, ToolHelpers.ErrorJson(name, ex.Message)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                { return Emit(pr, ToolHelpers.ErrorJson(name, ex.Message)); }
            });
            parent.Subcommands.Add(cmd);
        }

        public Task<string> ReadJsonAsync(string value, CancellationToken ct) => JsonInput.ReadAsync(value, stdin, ct);

        public TextWriter Stderr => stderr;

        public TextReader Stdin => stdin;

        /// <summary>Whether a command may prompt (stderr) and read the answer (stdin).</summary>
        public bool Interactive => interactive;

        public (string File, IConfigurationRoot Config) BuildConfig(ParseResult pr)
        {
            var file = CliConfig.GetConfigFilePath(env);
            var overrides = new Dictionary<string, string?>();
            if (pr.GetResult(_url) is not null) overrides["Radarr:Url"] = pr.GetValue(_url);
            if (pr.GetResult(_apiKey) is not null) overrides["Radarr:ApiKey"] = pr.GetValue(_apiKey);
            if (pr.GetResult(_timeoutMs) is not null) overrides["Radarr:TimeoutMs"] = pr.GetValue(_timeoutMs).ToString();
            return (file, CliConfig.Build(file, env, overrides));
        }

        /// <summary>The values given explicitly on the command line for url/api-key/timeout (used by config set).</summary>
        public (string? Url, string? ApiKey, int? TimeoutMs) GetCliOverrides(ParseResult pr) => (
            pr.GetResult(_url) is not null ? pr.GetValue(_url) : null,
            pr.GetResult(_apiKey) is not null ? pr.GetValue(_apiKey) : null,
            pr.GetResult(_timeoutMs) is not null ? pr.GetValue(_timeoutMs) : null);

        public IReadOnlyDictionary<string, string?> Environment => env;

        private async Task<int> ExecuteAsync(ParseResult pr, string commandName, ToolCall call, CancellationToken ct)
        {
            var (_, config) = BuildConfig(pr);
            var configError = CliConfig.Validate(config, out _);
            if (configError is not null)
                return Emit(pr, ToolHelpers.ErrorJson(commandName, configError));

            var services = new ServiceCollection();
            var verbose = pr.GetValue(_verbose);
            services.AddLogging(b =>
            {
                b.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace)
                    .SetMinimumLevel(verbose ? LogLevel.Debug : LogLevel.Warning);
                if (!verbose)
                {
                    // Connection failures are already reported in the JSON error envelope; keep stderr quiet.
                    b.AddFilter("Polly", LogLevel.None);
                    b.AddFilter("System.Net.Http", LogLevel.None);
                    b.AddFilter("Microsoft.Extensions.Http", LogLevel.None);
                    b.AddFilter("RadarrMcp.Services.RadarrClient", LogLevel.None);
                }
            });
            services.AddRadarrClient(config, validateOnStart: false);
            configureServices?.Invoke(services);

            await using var provider = services.BuildServiceProvider();
            try
            {
                var json = await call(pr, provider, ct);
                return Emit(pr, json);
            }
            catch (CliInputException ex)
            {
                return Emit(pr, ToolHelpers.ErrorJson(commandName, ex.Message));
            }
            catch (JsonException ex)
            {
                return Emit(pr, ToolHelpers.ErrorJson(commandName, $"Invalid JSON: {ex.Message}"));
            }
        }

        /// <summary>Writes the JSON (optionally indented) to stdout; returns 1 when it is an error envelope.</summary>
        private int Emit(ParseResult pr, string json)
        {
            var isError = false;
            var output = json;
            try
            {
                using var doc = JsonDocument.Parse(json);
                isError = IsErrorEnvelope(doc.RootElement);
                if (pr.GetValue(_pretty))
                {
                    using var ms = new MemoryStream();
                    using (var writer = new Utf8JsonWriter(ms, PrettyOptions))
                        doc.RootElement.WriteTo(writer);
                    output = System.Text.Encoding.UTF8.GetString(ms.ToArray());
                }
            }
            catch (JsonException)
            {
                // Not JSON (should not happen): pass through unchanged.
            }

            stdout.WriteLine(output);
            return isError ? 1 : 0;
        }

        private static bool IsErrorEnvelope(JsonElement root)
        {
            if (root.ValueKind != JsonValueKind.Object) return false;
            foreach (var p in root.EnumerateObject())
                if (p.Name.Equals("error", StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.String)
                    return true;
            return false;
        }

        /// <summary>Progress sink that prints move progress lines to stderr.</summary>
        public IProgress<ProgressNotificationValue> StderrProgress() => new StderrProgressSink(stderr);

        private sealed class StderrProgressSink(TextWriter writer) : IProgress<ProgressNotificationValue>
        {
            public void Report(ProgressNotificationValue value) =>
                writer.WriteLine($"[move] {value.Progress:0}s elapsed{(string.IsNullOrWhiteSpace(value.Message) ? "" : ": " + value.Message)}");
        }
    }

    /// <summary>Definition of every CLI command.</summary>
    private static class Commands
    {
        private static T Tool<T>(IServiceProvider sp) where T : class => ActivatorUtilities.CreateInstance<T>(sp);

        public static void Register(RootCommand root, Runner r)
        {
            // status
            r.AddTool(root, new Command("status", "Show Radarr system status, version and health checks."),
                (pr, sp, ct) => Tool<GetSystemStatusTool>(sp).GetSystemStatusAsync(ct));

            // search
            var searchQuery = new Argument<string>("query") { Description = "Movie title to search for." };
            var searchLimit = LimitOption();
            var search = new Command("search", "Search movies by title (TMDB via Radarr). Returns movies not yet in the library and those already added.");
            search.Arguments.Add(searchQuery);
            search.Options.Add(searchLimit);
            r.AddTool(root, search, (pr, sp, ct) =>
                Tool<SearchMovieTool>(sp).SearchMovieAsync(pr.GetValue(searchQuery)!, pr.GetValue(searchLimit), ct));

            // search-many
            var manyQueries = new Argument<string[]>("query")
            { Description = "One or more movie titles (quote titles that contain spaces). Omit when using --json.", Arity = ArgumentArity.ZeroOrMore };
            var manyLimit = LimitOption();
            manyLimit.Description = "Maximum results per query (1-20, default 5).";
            var manyJson = new Option<string>("--json")
            { Description = "JSON array of {query, limit?} instead of positional queries. Inline JSON, @file.json or - for stdin." };
            var searchMany = new Command("search-many", "Search several movies in parallel (max 50 queries).");
            searchMany.Arguments.Add(manyQueries);
            searchMany.Options.Add(manyLimit);
            searchMany.Options.Add(manyJson);
            r.AddTool(root, searchMany, async (pr, sp, ct) =>
            {
                var queries = pr.GetValue(manyQueries) ?? [];
                var jsonOpt = pr.GetValue(manyJson);
                string json;
                if (jsonOpt is not null)
                {
                    if (queries.Length > 0) throw new CliInputException("Use either positional queries or --json, not both.");
                    json = await r.ReadJsonAsync(jsonOpt, ct);
                }
                else
                {
                    if (queries.Length == 0) throw new CliInputException("Provide at least one query or --json.");
                    var limit = pr.GetValue(manyLimit);
                    json = JsonSerializer.Serialize(
                        queries.Select(q => new SearchRequestItem(q, limit)).ToList(), CliJsonContext.Default.ListSearchRequestItem);
                }
                return await Tool<SearchMovieTool>(sp).MultiSearchMovieAsync(json, ct);
            });

            // library
            var filter = new Option<string>("--filter", "-f")
            { Description = "Filter: all | missing | downloaded | monitored | unmonitored.", DefaultValueFactory = _ => "all" };
            filter.AcceptOnlyFromAmong("all", "missing", "downloaded", "monitored", "unmonitored");
            var librarySearch = new Option<string>("--search", "-s")
            { Description = "Case-insensitive substring filter applied to movie titles." };
            var library = new Command("library", "List movies in the Radarr library, optionally filtered.");
            library.Options.Add(filter);
            library.Options.Add(librarySearch);
            r.AddTool(root, library, (pr, sp, ct) =>
                Tool<GetLibraryTool>(sp).GetLibraryAsync(pr.GetValue(filter)!, pr.GetValue(librarySearch), ct));

            // movie
            var movieId = new Argument<int>("radarrId") { Description = "Radarr-assigned numeric movie ID." };
            var movie = new Command("movie", "Get full details of one library movie by its Radarr ID.");
            movie.Arguments.Add(movieId);
            r.AddTool(root, movie, (pr, sp, ct) =>
                Tool<GetMovieDetailsTool>(sp).GetMovieDetailsAsync(pr.GetValue(movieId), ct));

            // movies
            var movieIds = new Argument<int[]>("radarrId") { Description = "One or more Radarr movie IDs (max 100).", Arity = ArgumentArity.OneOrMore };
            var movies = new Command("movies", "Get full details of several library movies in parallel.");
            movies.Arguments.Add(movieIds);
            r.AddTool(root, movies, (pr, sp, ct) =>
                Tool<MultiGetMovieDetailsTool>(sp).MultiGetDetailsAsync(
                    JsonSerializer.Serialize(pr.GetValue(movieIds)!, CliJsonContext.Default.Int32Array), ct));

            // add
            var tmdbIds = new Argument<int[]>("tmdbId")
            { Description = "One or more TMDB IDs to add. Omit when using --json.", Arity = ArgumentArity.ZeroOrMore };
            var qualityProfile = new Option<int>("--quality-profile-id")
            { Description = "Quality profile ID (default: the first profile in Radarr)." };
            var rootFolder = new Option<string>("--root-folder")
            { Description = "Root folder path (default: the first root folder in Radarr)." };
            var addMonitored = new Option<bool>("--monitored")
            { Description = "Monitor the added movies: true or false (default true).", DefaultValueFactory = _ => true };
            var addSearch = new Option<bool>("--search")
            { Description = "Search for the movie right after adding: true or false (default true).", DefaultValueFactory = _ => true };
            var addJson = new Option<string>("--json")
            { Description = "JSON array of {tmdbId, qualityProfileId?, rootFolderPath?, monitored?, searchForMovie?} instead of positional IDs and options. Inline JSON, @file.json or - for stdin." };
            var add = new Command("add", "Add one or more movies to Radarr by TMDB ID.");
            add.Arguments.Add(tmdbIds);
            add.Options.Add(qualityProfile);
            add.Options.Add(rootFolder);
            add.Options.Add(addMonitored);
            add.Options.Add(addSearch);
            add.Options.Add(addJson);
            r.AddTool(root, add, async (pr, sp, ct) =>
            {
                var ids = pr.GetValue(tmdbIds) ?? [];
                var jsonOpt = pr.GetValue(addJson);
                AddMovieRequest[] requests;
                if (jsonOpt is not null)
                {
                    if (ids.Length > 0) throw new CliInputException("Use either positional TMDB IDs or --json, not both.");
                    var text = await r.ReadJsonAsync(jsonOpt, ct);
                    requests = JsonSerializer.Deserialize(text, CliJsonContext.Default.AddMovieRequestArray)
                        ?? throw new CliInputException("--json must be a JSON array of add requests.");
                }
                else
                {
                    if (ids.Length == 0) throw new CliInputException("Provide at least one TMDB ID or --json.");
                    int? profile = pr.GetResult(qualityProfile) is not null ? pr.GetValue(qualityProfile) : null;
                    var folder = pr.GetValue(rootFolder);
                    var monitored = pr.GetValue(addMonitored);
                    var searchAfter = pr.GetValue(addSearch);
                    requests = ids.Select(id => new AddMovieRequest(id, profile, folder, monitored, searchAfter)).ToArray();
                }
                return await Tool<AddMovieTool>(sp).AddMoviesAsync(requests, ct);
            });

            // update
            var updateId = new Argument<int>("radarrId") { Description = "Radarr-assigned numeric movie ID." };
            var updateMonitored = new Option<bool>("--monitored")
            { Description = "Set monitored status: true or false." };
            var updateProfile = new Option<int>("--quality-profile-id")
            { Description = "Quality profile ID to assign." };
            var update = new Command("update", "Update monitored status and/or quality profile of a library movie (at least one option required). Does not move files; use 'move'.");
            update.Arguments.Add(updateId);
            update.Options.Add(updateMonitored);
            update.Options.Add(updateProfile);
            r.AddTool(root, update, (pr, sp, ct) =>
                Tool<UpdateMovieTool>(sp).UpdateMovieAsync(
                    pr.GetValue(updateId),
                    pr.GetResult(updateMonitored) is not null ? pr.GetValue(updateMonitored) : null,
                    pr.GetResult(updateProfile) is not null ? pr.GetValue(updateProfile) : null,
                    ct));

            // update-many
            var updateJson = JsonRequired("JSON array of {radarrId, monitored?, qualityProfileId?}. Inline JSON, @file.json or - for stdin.");
            var updateMany = new Command("update-many", "Update monitored status / quality profile for many movies in parallel.");
            updateMany.Options.Add(updateJson);
            r.AddTool(root, updateMany, async (pr, sp, ct) =>
                await Tool<UpdateMoviesTool>(sp).UpdateMoviesAsync(await r.ReadJsonAsync(pr.GetValue(updateJson)!, ct), ct));

            // delete
            var deleteId = new Argument<int>("radarrId") { Description = "Radarr-assigned numeric movie ID." };
            var deleteFiles = new Option<bool>("--delete-files") { Description = "Also delete the movie files from disk." };
            var addExclusion = new Option<bool>("--add-exclusion") { Description = "Add the movie to the import exclusion list." };
            var delete = new Command("delete", "Remove a movie from the Radarr library.");
            delete.Arguments.Add(deleteId);
            delete.Options.Add(deleteFiles);
            delete.Options.Add(addExclusion);
            r.AddTool(root, delete, (pr, sp, ct) =>
                Tool<DeleteMovieTool>(sp).DeleteMovieAsync(
                    pr.GetValue(deleteId), pr.GetValue(deleteFiles), pr.GetValue(addExclusion), ct));

            // queue
            var noMovie = new Option<bool>("--no-movie") { Description = "Do not include movie details in each queue record." };
            var queue = new Command("queue", "Show the current download queue.");
            queue.Options.Add(noMovie);
            r.AddTool(root, queue, (pr, sp, ct) =>
                Tool<GetQueueTool>(sp).GetQueueAsync(!pr.GetValue(noMovie), ct));

            // root-folders
            r.AddTool(root, new Command("root-folders", "List root folders with IDs, paths, free space and unmapped folder counts."),
                (pr, sp, ct) => Tool<GetRootFoldersTool>(sp).GetRootFoldersAsync(ct));

            // unmapped
            var rootFolderId = new Argument<int>("rootFolderId") { Description = "Numeric ID of the root folder to scan (see 'root-folders')." };
            var unmapped = new Command("unmapped", "Scan a root folder for subdirectories not yet associated to any movie (can take minutes).");
            unmapped.Arguments.Add(rootFolderId);
            r.AddTool(root, unmapped, (pr, sp, ct) =>
                Tool<GetUnmappedFoldersTool>(sp).GetUnmappedFoldersAsync(pr.GetValue(rootFolderId), ct));

            // import
            var importJson = JsonRequired("JSON array of {folderPath, folderName, qualityProfileId?, monitored?}. Inline JSON, @file.json or - for stdin.");
            var import = new Command("import", "Import existing folders on disk as library movies.");
            import.Options.Add(importJson);
            r.AddTool(root, import, async (pr, sp, ct) =>
                await Tool<ImportMoviesTool>(sp).ImportMoviesAsync(await r.ReadJsonAsync(pr.GetValue(importJson)!, ct), ct));

            // move
            var moveIds = new Argument<int[]>("radarrId") { Description = "Radarr IDs of the movies to move (1-100).", Arity = ArgumentArity.OneOrMore };
            var moveTo = new Option<string>("--to") { Description = "Destination root folder path, exactly as listed by 'root-folders'.", Required = true };
            var noMoveFiles = new Option<bool>("--no-move-files") { Description = "Only update the path in Radarr's database; do not move files on disk." };
            var dryRun = new Option<bool>("--dry-run") { Description = "Change nothing; only print the plan." };
            var wait = new Option<bool>("--wait") { Description = "Wait until Radarr's move command finishes (progress is printed to stderr)." };
            var waitTimeout = new Option<int>("--wait-timeout")
            { Description = "Maximum seconds to wait with --wait (1-1800).", DefaultValueFactory = _ => 300 };
            var move = new Command("move", "Move movies to a different root folder (bulk movie editor).");
            move.Arguments.Add(moveIds);
            move.Options.Add(moveTo);
            move.Options.Add(noMoveFiles);
            move.Options.Add(dryRun);
            move.Options.Add(wait);
            move.Options.Add(waitTimeout);
            r.AddTool(root, move, (pr, sp, ct) =>
                Tool<MoveMoviesTool>(sp).MoveMoviesAsync(
                    pr.GetValue(moveIds)!, pr.GetValue(moveTo)!, !pr.GetValue(noMoveFiles), pr.GetValue(dryRun),
                    pr.GetValue(wait), pr.GetValue(waitTimeout), r.StderrProgress(), ct));

            // command
            var commandName = new Argument<string>("name") { Description = "Radarr command name, e.g. MoviesSearch, RescanMovie, RefreshMovie." };
            var commandArgs = new Option<string>("--args")
            { Description = "JSON object merged into the command body, e.g. '{\"movieIds\":[123]}'. Inline JSON, @file.json or - for stdin." };
            var command = new Command("command", "Send a command to Radarr (POST /api/v3/command).");
            command.Arguments.Add(commandName);
            command.Options.Add(commandArgs);
            r.AddTool(root, command, async (pr, sp, ct) =>
            {
                var argsOpt = pr.GetValue(commandArgs);
                var argsJson = argsOpt is null ? null : await r.ReadJsonAsync(argsOpt, ct);
                return await Tool<CommandTool>(sp).SendCommandAsync(pr.GetValue(commandName)!, argsJson, ct);
            });

            // command-status
            var commandId = new Argument<int>("commandId") { Description = "Radarr command ID (from 'command' or 'move' output)." };
            var commandStatus = new Command("command-status", "Show the status of a Radarr command.");
            commandStatus.Arguments.Add(commandId);
            r.AddTool(root, commandStatus, (pr, sp, ct) =>
                Tool<GetCommandTool>(sp).GetCommandAsync(pr.GetValue(commandId), ct));

            // cutoff-unmet
            r.AddTool(root, new Command("cutoff-unmet", "List movies whose quality cutoff has not been met."),
                (pr, sp, ct) => Tool<GetCutoffUnmetTool>(sp).GetCutoffUnmetAsync(ct));

            RegisterConfig(root, r);
            RegisterSkill(root, r);
        }

        private static void RegisterSkill(RootCommand root, Runner r)
        {
            var skill = new Command("skill",
                "Install the radarr-cli Agent Skill (SKILL.md, shipped inside this binary) for Claude Code, Cursor, Codex, GitHub Copilot, Gemini CLI or OpenCode. Does not need a Radarr configuration.");
            root.Subcommands.Add(skill);

            Option<string[]> TargetOption() => new("--target", "-t")
            {
                Description = "Tool(s) to use: claude, cursor, codex, copilot, gemini, opencode or all. Repeatable or comma-separated. Without --target/--all the command asks interactively.",
                AllowMultipleArgumentsPerToken = true
            };
            Option<bool> AllOption() => new("--all") { Description = "Use every supported tool (same as --target all)." };

            List<SkillTarget> Choose(ParseResult pr, Option<string[]> target, Option<bool> all, string verb,
                Func<SkillTarget, bool> isDefault)
            {
                var targets = SkillInstaller.GetTargets(r.Environment);
                if (pr.GetValue(all)) return [.. targets];
                var ids = pr.GetValue(target);
                if (ids is { Length: > 0 }) return SkillInstaller.Resolve(targets, ids);
                if (!r.Interactive)
                    throw new CliUsageException(
                        $"Not running in a terminal: choose with --target <{string.Join("|", targets.Select(t => t.Id))}> (comma-separated) or --all.");
                return SkillInstaller.Prompt(targets, r.Stdin, r.Stderr, verb, [.. targets.Where(isDefault)]);
            }

            string Run(List<SkillTarget> chosen, Func<SkillTarget, string> action)
            {
                var results = new List<SkillTargetResult>();
                foreach (var t in chosen)
                {
                    try { results.Add(new(t.Id, t.Name, t.SkillFile, action(t))); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    { results.Add(new(t.Id, t.Name, t.SkillFile, "failed", ex.Message)); }
                }
                var failed = results.Where(x => x.Status == "failed").Select(x => x.Target).ToList();
                return JsonSerializer.Serialize(new SkillCommandResult(SkillInstaller.SkillName, results,
                    failed.Count > 0 ? $"Failed for: {string.Join(", ", failed)}" : null), CliJsonContext.Default.SkillCommandResult);
            }

            var installTarget = TargetOption();
            var installAll = AllOption();
            var install = new Command("install",
                "Write <skills dir>/radarr-cli/SKILL.md for the chosen tools (overwrites an older copy). Asks which tools when run in a terminal without --target/--all. Example: skill install --target claude,cursor")
            { installTarget, installAll };
            r.AddLocal(skill, install, pr => Run(Choose(pr, installTarget, installAll, "Install", t => t.Detected), SkillInstaller.Install));

            var uninstallTarget = TargetOption();
            var uninstallAll = AllOption();
            var uninstall = new Command("uninstall",
                "Remove the radarr-cli skill from the chosen tools. Asks which tools when run in a terminal without --target/--all.")
            { uninstallTarget, uninstallAll };
            r.AddLocal(skill, uninstall, pr => Run(Choose(pr, uninstallTarget, uninstallAll, "Uninstall", t => File.Exists(t.SkillFile)), SkillInstaller.Uninstall));

            r.AddLocal(skill, new Command("list",
                "List the supported tools with their skills directory, whether the tool is detected on this machine and whether the skill is installed and up to date."),
                pr => JsonSerializer.Serialize(new SkillListResult(SkillInstaller.SkillName,
                    [.. SkillInstaller.GetTargets(r.Environment).Select(t => new SkillTargetInfo(
                        t.Id, t.Name, t.SkillsDir, t.Detected, File.Exists(t.SkillFile), SkillInstaller.IsUpToDate(t)))]),
                    CliJsonContext.Default.SkillListResult));

            r.AddLocal(skill, new Command("show", "Print the SKILL.md shipped with this binary as JSON {\"skill\", \"content\"}."),
                pr => JsonSerializer.Serialize(new SkillContentInfo(SkillInstaller.SkillName, SkillInstaller.SkillContent),
                    CliJsonContext.Default.SkillContentInfo));
        }

        private static void RegisterConfig(RootCommand root, Runner r)
        {
            var config = new Command("config",
                $"Show or edit the CLI configuration file (location: ${CliConfig.ConfigPathVariable} or <user config dir>/radarr-cli/config.json). Does not need a valid configuration.");
            root.Subcommands.Add(config);

            string Show(ParseResult pr)
            {
                var (file, cfg) = r.BuildConfig(pr);
                CliConfig.Validate(cfg, out var options); // errors are fine here: report what is configured
                return JsonSerializer.Serialize(new ConfigInfo(
                    string.IsNullOrEmpty(options.Url) ? null : options.Url,
                    CliConfig.MaskApiKey(options.ApiKey),
                    options.TimeoutMs, file, File.Exists(file)), CliJsonContext.Default.ConfigInfo);
            }

            r.AddLocal(config, new Command("show",
                "Print the effective Url, masked ApiKey, TimeoutMs and config file path (precedence: --url/--api-key/--timeout-ms > RADARR__* env vars > config file)."), Show);

            r.AddLocal(config, new Command("path", "Print the config file path as JSON {\"path\": ...}."),
                pr => JsonSerializer.Serialize(
                    new ConfigPathInfo(CliConfig.GetConfigFilePath(r.Environment)), CliJsonContext.Default.ConfigPathInfo));

            r.AddLocal(config, new Command("set",
                "Save the global --url, --api-key and/or --timeout-ms values into the config file (merged with existing content), then print 'config show'. Example: config set --url http://radarr:7878 --api-key KEY"),
                pr =>
                {
                    var (url, apiKey, timeout) = r.GetCliOverrides(pr);
                    if (url is null && apiKey is null && timeout is null)
                        throw new CliInputException("Provide at least one of --url, --api-key, --timeout-ms.");
                    if (timeout is < 1000 or > 300_000)
                        throw new CliInputException("--timeout-ms must be between 1000 and 300000.");
                    CliConfig.Merge(CliConfig.GetConfigFilePath(r.Environment), url, apiKey, timeout);
                    return Show(pr);
                });
        }

        private static Option<int> LimitOption() => new("--limit", "-l")
        { Description = "Maximum number of results (1-20).", DefaultValueFactory = _ => 5 };

        private static Option<string> JsonRequired(string description) => new("--json")
        { Description = description, Required = true };
    }
}
