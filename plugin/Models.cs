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
    public required InstrumentInfo Instrument { get; init; }
    public required NoteEvent[] Notes { get; init; }
}
