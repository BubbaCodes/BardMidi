using System.Diagnostics;

namespace BardMidi;

public sealed record ProcessResult(int ExitCode, string Output, string Error)
{
    public void EnsureSuccess(string operation)
    {
        if (ExitCode != 0)
            throw new InvalidOperationException(
                $"{operation} failed ({ExitCode}): {(string.IsNullOrWhiteSpace(Error) ? Output : Error)}");
    }
}

public static class ExternalProcess
{
    public static async Task<ProcessResult> Run(
        string executable, IEnumerable<string> arguments, CancellationToken token,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.Environment["PYTHONUTF8"] = "1";
        if (environment != null)
            foreach (var (key, value) in environment)
                start.Environment[key] = value;
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        using var process = new Process { StartInfo = start };
        token.ThrowIfCancellationRequested();
        if (!process.Start())
            throw new InvalidOperationException($"{Path.GetFileName(executable)} did not start.");
        var stdout = process.StandardOutput.ReadToEndAsync(token);
        var stderr = process.StandardError.ReadToEndAsync(token);
        try
        {
            await Task.WhenAll(stdout, stderr, process.WaitForExitAsync(token)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) when (process.HasExited)
            {
                // The owned child exited between checking its state and requesting termination.
            }
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
        return new ProcessResult(process.ExitCode, await stdout.ConfigureAwait(false),
            await stderr.ConfigureAwait(false));
    }
}
