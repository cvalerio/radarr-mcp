using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RadarrMcp;
using RadarrMcp.Services;
using RadarrMcp.Tools;

var builder = Host.CreateApplicationBuilder(args);

// ── Logging ────────────────────────────────────────────────────────────────
// stdout is reserved for the MCP stdio protocol: send every console log to stderr.
// Set in code, not only in appsettings.json, because that file is resolved from the
// current working directory and MCP clients may launch the server from anywhere.
builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);

// ── Configuration + HTTP clients ───────────────────────────────────────────
// Host.CreateApplicationBuilder already adds environment variables.
// Bind from env vars using double-underscore hierarchy separator:
//   RADARR__URL, RADARR__APIKEY, RADARR__TIMEOUTMS, RADARR__MOVETIMEOUTMS
// Shared with the CLI: see RadarrMcp.Core/ServiceCollectionExtensions.cs.
builder.Services.AddRadarrClient(builder.Configuration);

// ── Background services ───────────────────────────────────────────────────
builder.Services.AddHostedService<RadarrHealthCheckService>();

// ── MCP server ────────────────────────────────────────────────────────────
// Tools live in RadarrMcp.Core so the CLI can reuse them.
builder.Services
    .AddMcpServer()
    .WithStdioServerTransport()
    .WithToolsFromAssembly(typeof(ToolHelpers).Assembly);

var app = builder.Build();
await app.RunAsync();
