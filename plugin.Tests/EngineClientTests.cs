using Xunit;

namespace BardMidi.Tests;

public sealed class EngineClientTests
{
    [Fact]
    public async Task PythonLibraryRoundTripProducesAValidatedPluginPlaybackPlan()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "pyproject.toml")))
            root = root.Parent;
        Assert.NotNull(root);
        var python = Environment.GetEnvironmentVariable("BARDMIDI_TEST_PYTHON")
                     ?? Path.Combine(root.FullName, ".venv", "Scripts", "python.exe");
        Assert.True(File.Exists(python), "Install the local Python engine before running integration tests.");
        var temporary = Path.Combine(Path.GetTempPath(), $"BardMidi tests {Guid.NewGuid():N}");
        Directory.CreateDirectory(temporary);
        try
        {
            var source = Path.Combine(temporary, "original song.mid");
            // Original two-note test fixture: 480 PPQ, half-second notes at default tempo.
            await File.WriteAllBytesAsync(source,
            [
                0x4D, 0x54, 0x68, 0x64, 0, 0, 0, 6, 0, 0, 0, 1, 1, 0xE0,
                0x4D, 0x54, 0x72, 0x6B, 0, 0, 0, 22,
                0, 0x90, 60, 96, 0x83, 0x60, 0x80, 60, 0,
                0, 0x90, 64, 96, 0x83, 0x60, 0x80, 64, 0,
                0, 0xFF, 0x2F, 0,
            ]);
            var engine = new EngineClient(Path.Combine(temporary, "library"));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await engine.Library<EngineResponse>(python,
                ["import", source, "--title", "Original; \"test\" melody", "--instrument", "harp"],
                timeout.Token);
            var library = await engine.Library<LibraryResponse>(python, ["list"], timeout.Token);
            var song = Assert.Single(library.Songs);
            Assert.Equal("Original; \"test\" melody", song.Title);
            await engine.Library<EngineResponse>(python,
                ["arrange", song.Id, "--instrument", "flute"], timeout.Token);
            library = await engine.Library<LibraryResponse>(python, ["list"], timeout.Token);
            Assert.Equal(2, library.Songs[0].Arrangements.Length);
            var arrangement = library.Songs[0].Arrangements.Single(a => a.Instrument.Id == "flute");
            var plan = await engine.Library<PlaybackPlan>(python, ["plan", arrangement.Id], timeout.Token);
            PlaybackController.Validate(plan);
            Assert.Equal("flute", plan.Instrument.Id);
            Assert.Equal([60, 64], plan.Notes.Select(note => note.Pitch));
            Assert.True(File.Exists(arrangement.MidiPath));
        }
        finally
        {
            Directory.Delete(temporary, recursive: true);
        }
    }
}
