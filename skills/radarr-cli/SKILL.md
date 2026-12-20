---
name: radarr-cli
description: Manage a Radarr v3 movie library from the shell with the `radarr-cli` command — search TMDB, add movies, list/filter the library, check the download queue, update monitoring or quality profile, trigger searches/rescans, import unmapped folders, move movies between root folders, delete movies. Use whenever the user asks about their movies, Radarr, downloads of films, "add this film", "is X in my library", "what's downloading", "move these movies to another disk", or similar, and the radarr-cli binary is available (prefer it over hand-written curl calls to the Radarr API).
---

# radarr-cli

`radarr-cli` is a command-line client for Radarr v3. It runs exactly the same operations as the RadarrMcp MCP
server (same code, same JSON output), so anything the `radarr_*` MCP tools can do, this CLI can do from a shell.

## Before the first command

1. Check it is installed: `radarr-cli --version` (or `radarr-cli.exe` on Windows). If it is not on PATH, look for a
   build in the RadarrMCP repo (`dotnet run --project <repo>/src/RadarrCli -- <args>`) or tell the user to install it
   from the RadarrMCP releases.
2. Check the connection: `radarr-cli status`. If it exits 1 with an error about the URL or API key, the CLI is not
   configured. Ask the user for their Radarr URL and API key (Radarr → Settings → General → Security) and let **them**
   run `radarr-cli config set --url http://host:7878 --api-key <key>` — never invent, print or echo an API key yourself.
   `radarr-cli config show` shows the effective configuration with the key masked.

Configuration precedence: `--url/--api-key/--timeout-ms` flags > env vars `RADARR__URL`, `RADARR__APIKEY`,
`RADARR__TIMEOUTMS`, `RADARR__MOVETIMEOUTMS` > the config file (`radarr-cli config path`).

## Output contract

- stdout is always **one JSON document**. Add `--pretty` for indented output when you want to read it yourself.
- stderr carries logs and progress only (`--verbose` for debug logs).
- Exit code `0` success · `1` the operation failed (stdout holds an error envelope `{"Error": "...", "Tool": "..."}`,
  or a config problem) · `2` wrong command-line usage (message on stderr; read `radarr-cli <command> --help`) ·
  `130` cancelled.
- Property names follow the MCP tools: summaries such as `search` / `library` results are PascalCase (`TmdbId`,
  `RadarrId`, `InLibrary`, `HasFile`), raw Radarr objects (`movie`, `movies`) are camelCase.
- Batch commands (`search-many`, `movies`, `add`, `update-many`, `import`) exit 0 even if single items failed: check
  each item's `error` / `success` field.
- Library listings can be large. Narrow them with `--filter` / `--search` instead of dumping the whole library.

## Commands

| Command | What it does |
|---|---|
| `status` | Radarr version, OS, health warnings |
| `search <query> [-l N]` | Search TMDB by title (1–20 results, default 5); shows `InLibrary` / `RadarrId` for movies already added |
| `search-many <q1> <q2>... [-l N]` or `--json '[{"query":"Heat","limit":3}]'` | Several searches in parallel (max 50) |
| `library [-f all\|missing\|downloaded\|monitored\|unmonitored] [-s text]` | List library movies, optional status filter and title substring |
| `movie <radarrId>` | Full details of one movie |
| `movies <id> <id>...` | Full details of up to 100 movies in parallel |
| `add <tmdbId>... [--quality-profile-id N] [--root-folder PATH] [--monitored true\|false] [--search true\|false]` or `--json '[{"tmdbId":27205,...}]'` | Add movies by TMDB ID. Defaults: first quality profile, first root folder, monitored, **search starts immediately** (`--search false` to only add) |
| `update <radarrId> [--monitored true\|false] [--quality-profile-id N]` | Change monitoring / quality profile of one movie |
| `update-many --json '[{"radarrId":1,"monitored":false}]'` | Same for many movies in parallel |
| `delete <radarrId> [--delete-files] [--add-exclusion]` | Remove a movie (optionally its files from disk) |
| `queue [--no-movie]` | Current download queue |
| `root-folders` | Root folders with IDs, paths, free space, unmapped-folder count |
| `unmapped <rootFolderId>` | Folders on disk not yet linked to a movie (can take minutes on big folders) |
| `import --json '[{"folderPath":"...","folderName":"..."}]'` | Import unmapped folders into the library |
| `move <id>... --to <rootFolderPath> [--dry-run] [--no-move-files] [--wait] [--wait-timeout S]` | Move movies to another root folder |
| `command <Name> [--args '{"movieIds":[1,2]}']` | Run a Radarr command, e.g. `MoviesSearch`, `RefreshMovie`, `RescanMovie`, `RssSync` |
| `command-status <commandId>` | Status of a command started by `command` or `move` |
| `cutoff-unmet` | Monitored movies whose file is below the quality-profile cutoff |
| `config show \| set \| path` | Inspect / write the CLI configuration |
| `skill list \| install \| uninstall \| show` | Manage this skill's own installation for Claude Code, Cursor, Codex, Copilot, Gemini CLI, OpenCode. When you run it, always pass `--target <ids>` or `--all` (without them it would prompt, and exits 2 when there is no terminal) |

Options that take JSON (`--json`, `--args`) accept inline JSON, `@path/to/file.json`, or `-` to read stdin. On
Windows PowerShell inline JSON quoting is fragile: prefer writing the JSON to a temp file and passing `@file`.
In Git Bash / MSYS on Windows, arguments that look like Unix paths (`--to /movies/B`) get rewritten into Windows
paths: prefix the command with `MSYS_NO_PATHCONV=1`.

Always run `radarr-cli <command> --help` when unsure of an option name — the help text is authoritative.

## Common workflows

**"Add movie X"**
1. `radarr-cli search "X" -l 5` → pick the right result by title + year (ask the user if ambiguous).
2. If `InLibrary` is true, say so and stop (report its `RadarrId`).
3. `radarr-cli add <TmdbId>` — by default it uses the first quality profile and root folder, monitors the movie and
   starts searching for a download right away. Pass `--search false` if the user only wants it added, and
   `--quality-profile-id` / `--root-folder` if they care which (list folders with `root-folders`).
4. Check each result's `Success` / `Error` / `RadarrId`. To re-trigger a search later:
   `radarr-cli command MoviesSearch --args '{"movieIds":[<RadarrId>]}'`.

**"Is X in my library / do I have X downloaded?"** → `radarr-cli library -s "X"` and read `HasFile`, `Monitored`,
`Quality`, `SizeOnDisk`.

**"What's downloading?"** → `radarr-cli queue`.

**"Upgrade / re-search movies below cutoff"** → `radarr-cli cutoff-unmet`, then `command MoviesSearch` with those IDs.

**Library import** → `root-folders` → `unmapped <id>` → build the import JSON from the returned `name`/`path`
(`folderName`/`folderPath`) → `import --json @file`. Items with `conflict: true` already exist in Radarr: report
`existingRadarrId` / `existingTitle` to the user and let them decide whether to delete the existing entry first.

**Move movies to another disk**
1. `radarr-cli root-folders` to get the exact destination path.
2. `radarr-cli move <ids> --to <path> --dry-run` and show the plan to the user.
3. Only after the user confirms: run it again without `--dry-run`. Add `--wait` for small batches; for big batches
   return immediately and later check the returned `queuedCommands` with `command-status <id>`.
   Moves across physical volumes are slow copy+delete jobs; a wait timeout is not a failure.

## Safety rules

- **Confirm with the user before** `delete` (especially with `--delete-files`, which is irreversible), `move` without
  `--dry-run`, `import`, and bulk `update-many` touching many movies. Read-only commands (`status`, `search*`,
  `library`, `movie(s)`, `queue`, `root-folders`, `unmapped`, `cutoff-unmet`, `command-status`) need no confirmation.
- Never print the API key; use `config show` (masked) to check configuration.
- Don't loop single-item commands over many movies: use the batch forms (`search-many`, `movies`, `update-many`,
  multi-ID `add`/`move`).
