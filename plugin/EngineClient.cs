using System.Diagnostics;
using System.Text.Json;

namespace BardMidi;

public sealed class EngineClient(string libraryDirectory)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    public async Task<T> Run<T>(string python, IEnumerable<string> arguments, CancellationToken token)
        where T : EngineResponse
    {
        if (!Path.IsPathFullyQualified(python) || !File.Exists(python))
            throw new InvalidOperationException("Set the full path to the engine's Python executable.");
        var start = new ProcessStartInfo(python)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.Environment["PYTHONUTF8"] = "1";
        start.ArgumentList.Add("-m");
        start.ArgumentList.Add("bardmidi");
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        using var process = new Process { StartInfo = start };
        token.ThrowIfCancellationRequested();
        if (!process.Start())
            throw new InvalidOperationException("The Python engine did not start.");
        var stdout = process.StandardOutput.ReadToEndAsync(token);
        var stderr = process.StandardError.ReadToEndAsync(token);
        try
        {
            await Task.WhenAll(stdout, stderr, process.WaitForExitAsync(token)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
        var output = await stdout.ConfigureAwait(false);
        var diagnostics = await stderr.ConfigureAwait(false);
        if (process.ExitCode != 0)
            throw new InvalidOperationException(
                $"Engine failed ({process.ExitCode}): {(string.IsNullOrWhiteSpace(diagnostics) ? output : diagnostics)}");
        var response = JsonSerializer.Deserialize<T>(output, JsonOptions)
                       ?? throw new InvalidOperationException("The engine returned an empty response.");
        if (response.SchemaVersion != 1 || response.Status != "ok")
            throw new InvalidOperationException("The engine returned an unsupported or failed response.");
        return response;
    }

    public Task<T> Library<T>(string python, IEnumerable<string> arguments, CancellationToken token)
        where T : EngineResponse =>
        Run<T>(python, ["library", "--directory", libraryDirectory, .. arguments], token);
}
