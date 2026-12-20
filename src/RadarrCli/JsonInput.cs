namespace RadarrCli;

/// <summary>Raised for CLI-side input problems; reported as an error envelope with exit code 1.</summary>
internal sealed class CliInputException(string message) : Exception(message);

/// <summary>Raised for usage problems found while running a command; message on stderr, exit code 2.</summary>
internal sealed class CliUsageException(string message) : Exception(message);

/// <summary>Resolves JSON option values: inline JSON, <c>@path</c> (file) or <c>-</c> (stdin).</summary>
internal static class JsonInput
{
    /// <summary>Returns the JSON text designated by <paramref name="value"/>.</summary>
    internal static async Task<string> ReadAsync(string value, TextReader stdin, CancellationToken ct)
    {
        if (value == "-")
            return await stdin.ReadToEndAsync(ct);

        if (value.StartsWith('@'))
        {
            var path = value[1..];
            if (!File.Exists(path))
                throw new CliInputException($"JSON file not found: {path}");
            return await File.ReadAllTextAsync(path, ct);
        }

        return value;
    }
}
