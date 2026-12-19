using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Polly;
using RadarrMcp.Options;
using RadarrMcp.Services;

namespace RadarrMcp;

/// <summary>DI registration shared by every host (MCP server, CLI) that talks to Radarr.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="RadarrOptions"/> (bound from the "Radarr" section and validated),
    /// the typed <see cref="IRadarrClient"/> with the Polly resilience pipeline, the
    /// "RadarrSlow" and "RadarrMove" named clients, and <see cref="TimeProvider.System"/>.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">Configuration root containing the "Radarr" section.</param>
    /// <param name="validateOnStart">True to validate options when the host starts (long-running hosts).</param>
    public static IServiceCollection AddRadarrClient(
        this IServiceCollection services, IConfiguration configuration, bool validateOnStart = true)
    {
        var options = services
            .AddOptions<RadarrOptions>()
            .Bind(configuration.GetSection("Radarr"))
            .ValidateDataAnnotations();
        if (validateOnStart)
            options.ValidateOnStart();

        // Read timeout from config at setup time — IOptions<T> is not yet resolvable here.
        var timeoutMs = int.TryParse(configuration["Radarr:TimeoutMs"], out var ms) ? ms : 15_000;
        var perAttempt = TimeSpan.FromMilliseconds(timeoutMs);

        services
            .AddHttpClient<IRadarrClient, RadarrClient>((sp, client) =>
            {
                var opts = sp.GetRequiredService<IOptions<RadarrOptions>>().Value;
                client.BaseAddress = new Uri(opts.Url.TrimEnd('/'));
                client.DefaultRequestHeaders.Add("X-Api-Key", opts.ApiKey);
                client.Timeout = Timeout.InfiniteTimeSpan; // Polly manages per-request timeout
            })
            .AddStandardResilienceHandler(o =>
            {
                o.AttemptTimeout.Timeout = perAttempt;
                o.TotalRequestTimeout.Timeout = perAttempt * 3;
                o.Retry.MaxRetryAttempts = 2;
                o.Retry.Delay = TimeSpan.FromSeconds(1);
                o.Retry.BackoffType = DelayBackoffType.Exponential;
            });

        // Slow client for endpoints that can take minutes (e.g. root folder unmapped scan).
        services.AddHttpClient("RadarrSlow", (sp, client) =>
        {
            var opts = sp.GetRequiredService<IOptions<RadarrOptions>>().Value;
            client.BaseAddress = new Uri(opts.Url.TrimEnd('/'));
            client.DefaultRequestHeaders.Add("X-Api-Key", opts.ApiKey);
            client.Timeout = TimeSpan.FromMinutes(5);
        });

        // Move client for the bulk movie editor. No retry pipeline: re-sending a move is not safe.
        services.AddHttpClient("RadarrMove", (sp, client) =>
        {
            var opts = sp.GetRequiredService<IOptions<RadarrOptions>>().Value;
            client.BaseAddress = new Uri(opts.Url.TrimEnd('/'));
            client.DefaultRequestHeaders.Add("X-Api-Key", opts.ApiKey);
            client.Timeout = TimeSpan.FromMilliseconds(opts.MoveTimeoutMs);
        });

        // Injected into tools that wait (radarr_move_movies waitForCompletion) so tests can fake the clock.
        services.AddSingleton(TimeProvider.System);

        return services;
    }
}
