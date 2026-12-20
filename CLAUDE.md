# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this is

A production-grade Model Context Protocol (MCP) server for Radarr v3, built with .NET 10. It exposes Radarr's HTTP API as MCP tools (stdio transport) so an MCP client (Claude Desktop, Claude Code, etc.) can search, add, monitor, and manage movies via natural language.

The same operations are also available as a command-line tool, `radarr-cli` (`src/RadarrCli`), and a Claude skill that drives it lives in `skills/radarr-cli/SKILL.md`.

**Projects:**
- `src/RadarrMcp.Core` — class library with everything shared: `Models/`, `Options/`, `Services/` (`IRadarrClient`/`RadarrClient`), `Tools/` (the `[McpServerToolType]` classes) and `ServiceCollectionExtensions.AddRadarrClient` (options + all named `HttpClient`s + `TimeProvider`). Namespaces stay `RadarrMcp.*`.
- `src/RadarrMcp` — the MCP server host: `Program.cs`, `RadarrHealthCheckService`, `appsettings.json`.
- `src/RadarrCli` — the CLI host (assembly `radarr-cli`, System.CommandLine). Each command instantiates the same Core tool class and prints its JSON, so CLI output == MCP output.
- `tests/RadarrMcp.Tests` (Core tools) and `tests/RadarrCli.Tests` (CLI parsing/exit codes, in-process with a substituted `IRadarrClient`).

## Commands

```bash
# Build
dotnet build RadarrMCP.sln

# Run tests
dotnet test RadarrMCP.sln

# Run a single test
dotnet test RadarrMCP.sln --filter "FullyQualifiedName~ClassName.MethodName"

# Self-contained single-binary publish (linux-x64 / win-x64 / osx-arm64)
dotnet publish -c Release -r linux-x64 --self-contained
```

CI (`.github/workflows/ci.yml`) runs `dotnet restore`, `dotnet build -c Release`, `dotnet test -c Release` on push/PR to `main`.

Running the server locally requires `RADARR__URL` and `RADARR__APIKEY` env vars (see below) pointed at a real or test Radarr instance — there's no mock mode.

## Architecture

Paths below are relative to `src/RadarrMcp.Core` unless they say otherwise.

**Request flow:** MCP client (or `radarr-cli` command) → `[McpServerTool]` method in `Tools/*.cs` → `IRadarrClient` (injected) → `RadarrClient` (typed `HttpClient`) → Radarr v3 HTTP API.

- **`src/RadarrMcp/Program.cs`** — MCP composition root. Uses `Host.CreateApplicationBuilder`, calls `AddRadarrClient(builder.Configuration)` (options validated on start, default client with Polly resilience, `"RadarrSlow"` with a 5-minute timeout for the unmapped-folder scan, `"RadarrMove"`), registers the `RadarrHealthCheckService` hosted service, and the MCP server (`AddMcpServer().WithStdioServerTransport().WithToolsFromAssembly(typeof(ToolHelpers).Assembly)` — every `[McpServerToolType]` class in Core is auto-discovered, no manual tool registration).
- **`src/RadarrCli`** — CLI composition root: plain `ServiceCollection` + `AddRadarrClient(config, validateOnStart: false)`; config from `--url/--api-key` flags > `RADARR__*` env vars > `config.json` in the user config dir (`radarr-cli config path`). stdout = one JSON document; logs/progress to stderr. Exit codes: 0 ok, 1 tool error envelope or bad config, 2 usage error.
- **`Tools/`** — one class per MCP tool surface, `[McpServerToolType]` + `[McpServerTool(Name = "radarr_...")]`. Tools validate their own inputs, call `IRadarrClient`, and return a **JSON string** (never throw to the client) via `ToolHelpers.ToJson` / `ToolHelpers.ErrorJson`. Tools that fan out to multiple Radarr calls (search, import, multi-get, multi-update) bound concurrency with a `static readonly SemaphoreSlim` and cap batch size (e.g. max 50 in `MultiSearchMovieAsync`).
- **`Services/IRadarrClient.cs` / `RadarrClient.cs`** — the only class that talks HTTP to Radarr. Every method returns `Result<T>` (`Services/RadarrClient.cs`, discriminated success/error record) — **exceptions never propagate out of `RadarrClient`**; they're caught and converted to a `Result.Fail` with a user-facing message via `HandleException`/`FormatHttpError`. When adding a new Radarr endpoint, follow this pattern rather than throwing.
- **`Models/RadarrModels.cs`** — all DTOs: both Radarr API wire models (`RadarrMovie`, `RadarrLookupResult`, etc.) and MCP tool response/request shapes (`MovieSearchResult`, `MultiUpdateRequest`, `ErrorResponse`, etc.).
- **`Models/RadarrJsonContext.cs`** — a single `JsonSerializerContext` (source-generated, `System.Text.Json`) listing every serializable type. **Any new model used in a tool request/response or in `RadarrClient` must be added here** (as both the bare type and `List<T>` if applicable) or serialization will fail at runtime with no compile-time warning.
- **`Options/RadarrOptions.cs`** — `Url`, `ApiKey`, `TimeoutMs`, validated via data annotations at startup (`ValidateOnStart`).

**Config:** bound from env vars using the .NET double-underscore hierarchy separator — `RADARR__URL`, `RADARR__APIKEY`, `RADARR__TIMEOUTMS` (default 15000ms). No underscore-to-underscore substitution: `RADARR__APIKEY` → `ApiKey`, not `RADARR__API_KEY`.

**Logging:** all logs go to **stderr** — stdout is reserved exclusively for the MCP stdio protocol. Never write to stdout directly.

**Resilience:** the default `HttpClient` uses `AddStandardResilienceHandler` (Polly) — 2 retries, exponential backoff, per-attempt timeout from `RadarrOptions.TimeoutMs`, total timeout = 3× per-attempt. The `"RadarrSlow"` named client (used only for `GetRootFolderAsync`'s unmapped-folder scan) bypasses this with a flat 5-minute timeout since that Radarr endpoint can take minutes to enumerate a large folder.

**Startup health check:** `RadarrHealthCheckService` pings `/api/v3/system/status` on start and logs a warning on failure — it does **not** abort startup. Radarr being unreachable at boot is not fatal; individual tool calls will surface the connection error to the client when invoked.

## Adding a new tool

1. Add the Radarr HTTP call to `IRadarrClient` + `RadarrClient` (returning `Result<T>`, following the existing `GetAsync`/`PostAsync`/`PutAsync`/`DeleteAsync` private helpers).
2. Add any new request/response DTOs to `Models/RadarrModels.cs`.
3. Register those DTOs in `Models/RadarrJsonContext.cs` (`[JsonSerializable]`, both bare and `List<T>` forms as needed).
4. Add a new `Tools/XyzTool.cs` (or a method on an existing tool class) with `[McpServerToolType]` / `[McpServerTool(Name = "radarr_...")]`, validate inputs, call `IRadarrClient`, return JSON via `ToolHelpers`.
5. Add the matching `radarr-cli` command in `src/RadarrCli` (call the tool method, print its JSON) and a CLI test.
6. Update the tool table and the CLI command table in `README.md`, and the command table in `skills/radarr-cli/SKILL.md`.

## Notes

- `TreatWarningsAsErrors` is enabled — a build with warnings will fail.
- `tests/RadarrMcp.Tests` and `tests/RadarrCli.Tests` use xUnit + NSubstitute, substituting `IRadarrClient` and asserting on the tool's JSON output (see `MoveMoviesToolTests.cs`). There is no global `using Xunit;` — add it per file.
- `radarr_move_movies` with `waitForCompletion` polls via `Task.Delay(..., TimeProvider)`; `TimeProvider.System` is registered in `Program.cs` and tests inject `ManualTimeProvider` (fake clock, no real sleeps).
- `radarr_move_movies` uses a third named client, `"RadarrMove"` (no Polly retries — re-sending a move isn't safe; timeout `RADARR__MOVETIMEOUTMS`, default 120s).
- Core has `InternalsVisibleTo` for `RadarrMcp`, `radarr-cli` and both test assemblies (`ToolHelpers` is internal).
- `skills/radarr-cli/SKILL.md` is embedded in `radarr-cli` (`radarr-cli skill install` writes it for Claude Code, Cursor, Codex, Copilot, Gemini CLI, OpenCode; target list in `src/RadarrCli/SkillInstaller.cs`). Editing the skill needs no code change; a test checks the embedded copy matches the file.
- Target framework is `net10.0`; both executables (`RadarrMcp`, `radarr-cli`) publish as `PublishSingleFile` + `SelfContained` with `DebugType=none` (no `.pdb` in release output).
