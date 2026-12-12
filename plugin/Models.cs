namespace BardMidi;

public sealed record InstrumentInfo
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Family { get; init; }
    public required int GmProgram { get; init; }
}

public sealed record ArrangementInfo
{
    public required string Id { get; init; }
    public required InstrumentInfo Instrument { get; init; }
    public required string MidiPath { get; init; }
    public required int NoteCount { get; init; }
    public required double DurationSeconds { get; init; }
}

public sealed record SongInfo
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public string Artist { get; init; } = "";
    public required ArrangementInfo[] Arrangements { get; init; }
}

public sealed record NoteEvent(int Pitch, double Start, double End);

public class EngineResponse
{
    public required int SchemaVersion { get; init; }
    public required string Status { get; init; }
    public string[] Warnings { get; init; } = [];
}

public sealed class LibraryResponse : EngineResponse
{
    public required SongInfo[] Songs { get; init; }
}

public sealed class InstrumentsResponse : EngineResponse
{
    public required InstrumentInfo[] Instruments { get; init; }
}

public sealed class PlaybackPlan : EngineResponse
{
    public required string ArrangementId { get; init; }
    public required string SongId { get; init; }
    public required string Title { get; init; }
    public string Artist { get; init; } = "";
    public double DurationSeconds { get; init; }
    public required InstrumentInfo Instrument { get; init; }
    public required NoteEvent[] Notes { get; init; }
}

public sealed class PartsResponse : EngineResponse
{
    public required string[] Outputs { get; init; }
}

public sealed class SavedPlaylist
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Name { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public List<string> ArrangementIds { get; set; } = [];

    public bool Matches(string name, DateTime from, DateTime to, IReadOnlySet<string>? arrangements) =>
        Name.Contains(name, StringComparison.OrdinalIgnoreCase) &&
        CreatedAt.LocalDateTime >= from && CreatedAt.LocalDateTime <= to &&
        (arrangements == null || ArrangementIds.Any(arrangements.Contains));

    public static SavedPlaylist Save(IList<SavedPlaylist> playlists, SavedPlaylist? selected, string name)
    {
        name = name.Trim();
        if (name.Length == 0)
            throw new InvalidOperationException("Enter a playlist name.");
        if (playlists.Any(value => value.Id != selected?.Id &&
            string.Equals(value.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("That playlist name already exists.");
        if (selected != null)
            selected.Name = name;
        else
        {
            selected = new SavedPlaylist { Name = name };
            playlists.Add(selected);
        }
        return selected;
    }
}
