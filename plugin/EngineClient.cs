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
        var result = await ExternalProcess.Run(python, ["-m", "bardmidi", .. arguments], token)
            .ConfigureAwait(false);
        result.EnsureSuccess("Engine");
        var response = JsonSerializer.Deserialize<T>(result.Output, JsonOptions)
                       ?? throw new InvalidOperationException("The engine returned an empty response.");
        if (response.SchemaVersion != 1 || response.Status != "ok")
            throw new InvalidOperationException("The engine returned an unsupported or failed response.");
        return response;
    }

    public Task<T> Library<T>(string python, IEnumerable<string> arguments, CancellationToken token)
        where T : EngineResponse =>
        Run<T>(python, ["library", "--directory", libraryDirectory, .. arguments], token);
}
