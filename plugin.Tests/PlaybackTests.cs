using Xunit;

namespace BardMidi.Tests;

public sealed class PlaybackTests
{
    private sealed class FakePerformance : IPerformanceClient
    {
        public string? BlockReason { get; set; }
        public uint CurrentInstrument { get; set; }
        public bool KeyboardReady { get; set; } = true;
        public List<uint> Requests { get; } = [];
        public List<string> Notes { get; } = [];
        public void RequestInstrument(uint instrument) => Requests.Add(instrument);
        public void NoteOn(int pitch) => Notes.Add($"on:{pitch}");
        public void NoteOff(int pitch) => Notes.Add($"off:{pitch}");
    }

    private static PlaybackPlan Plan(params NoteEvent[] notes) => new()
    {
        SchemaVersion = 1,
        Status = "ok",
        ArrangementId = "arrangement",
        SongId = "song",
        Title = "Original test melody",
        Instrument = new InstrumentInfo { Id = "harp", Name = "Harp", Family = "strings", GmProgram = 46 },
        Notes = notes.Length == 0 ? [new NoteEvent(60, 0, 0.5), new NoteEvent(64, 0.6, 1)] : notes,
    };

    [Fact]
    public void NonBardCannotSwitchInstrumentOrStartPlayback()
    {
        var game = new FakePerformance { BlockReason = "You must be on Bard." };
        var player = new PlaybackController(game);
        Assert.Throws<InvalidOperationException>(() => player.Start(Plan(), 1, 0));
        Assert.Empty(game.Requests);
        Assert.Empty(game.Notes);
        Assert.False(player.IsActive);
    }

    [Fact]
    public void DifferentInstrumentIsPutAwayAndNewInstrumentConfirmedBeforeFirstNote()
    {
        var game = new FakePerformance { CurrentInstrument = 7 };
        var player = new PlaybackController(game);
        player.Start(Plan(), 1, 0);
        Assert.Equal([0u], game.Requests);
        player.Update(0.1);
        Assert.Empty(game.Notes);
        game.CurrentInstrument = 0;
        player.Update(0.2);
        Assert.Equal([0u, 1u], game.Requests);
        player.Update(0.3);
        Assert.Empty(game.Notes);
        game.CurrentInstrument = 1;
        player.Update(0.4);
        player.Update(0.61);
        Assert.Equal(["on:60"], game.Notes);
        Assert.Equal(PlaybackState.Playing, player.State);
    }

    [Fact]
    public void MatchingInstrumentIsNotReequippedAndSongFinishesWithNoteRelease()
    {
        var game = new FakePerformance { CurrentInstrument = 1 };
        var player = new PlaybackController(game);
        player.Start(Plan(), 1, 0);
        player.Update(0.21);
        player.Update(0.72);
        player.Update(0.82);
        player.Update(1.22);
        Assert.Empty(game.Requests);
        Assert.Equal(["on:60", "off:60", "on:64", "off:64"], game.Notes);
        Assert.Equal(PlaybackState.Idle, player.State);
    }

    [Fact]
    public void SwitchTimeoutNeverPlaysOnWrongInstrument()
    {
        var game = new FakePerformance { CurrentInstrument = 2 };
        var player = new PlaybackController(game);
        player.Start(Plan(), 1, 0);
        player.Update(5.1);
        Assert.Equal(PlaybackState.Error, player.State);
        Assert.Contains("timed out", player.Status);
        Assert.Empty(game.Notes);
    }

    [Fact]
    public void JobOrSafetyChangeReleasesOwnedNoteAndStops()
    {
        var game = new FakePerformance { CurrentInstrument = 1 };
        var player = new PlaybackController(game);
        player.Start(Plan(), 1, 0);
        player.Update(0.21);
        game.BlockReason = "You must be on Bard.";
        player.Update(0.3);
        player.Update(2);
        Assert.Equal(["on:60", "off:60"], game.Notes);
        Assert.Equal(PlaybackState.Error, player.State);
    }

    [Fact]
    public void ManualInstrumentChangeStopsPlayback()
    {
        var game = new FakePerformance { CurrentInstrument = 1 };
        var player = new PlaybackController(game);
        player.Start(Plan(), 1, 0);
        player.Update(0.21);
        game.CurrentInstrument = 4;
        player.Update(0.3);
        Assert.False(player.IsActive);
        Assert.Equal(["on:60", "off:60"], game.Notes);
    }

    [Fact]
    public void StopDuringInstrumentChangeDoesNotResumeLater()
    {
        var game = new FakePerformance();
        var player = new PlaybackController(game);
        player.Start(Plan(), 1, 0);
        player.Stop();
        game.CurrentInstrument = 1;
        player.Update(1);
        Assert.Empty(game.Notes);
        Assert.False(player.IsActive);
    }

    [Fact]
    public void FrameStallDoesNotBurstMissedNotes()
    {
        var game = new FakePerformance { CurrentInstrument = 1 };
        var player = new PlaybackController(game);
        player.Start(Plan(), 1, 0);
        player.Update(0.21);
        player.Update(3);
        player.Update(3.02);
        Assert.Equal(["on:60", "off:60"], game.Notes);
        Assert.Equal(PlaybackState.Error, player.State);
    }

    [Fact]
    public void KeyboardMustBeReadyBeforeClockStarts()
    {
        var game = new FakePerformance { CurrentInstrument = 1, KeyboardReady = false };
        var player = new PlaybackController(game);
        player.Start(Plan(), 1, 0);
        player.Update(1);
        Assert.Empty(game.Notes);
        game.KeyboardReady = true;
        player.Update(2);
        Assert.Equal(["on:60"], game.Notes);
    }

    [Fact]
    public void InvalidPlanCannotTriggerGameActions()
    {
        var game = new FakePerformance { CurrentInstrument = 4 };
        var player = new PlaybackController(game);
        foreach (var invalid in new[]
                 {
                     Plan(new NoteEvent(90, 0, 1)),
                     Plan(new NoteEvent(60, double.NaN, 1)),
                     Plan(new NoteEvent(60, 0, 1), new NoteEvent(64, 0.1, 0.5)),
                     Plan(new NoteEvent(60, 0, 0.02)),
                 })
            Assert.Throws<InvalidOperationException>(() => player.Start(invalid, 1, 0));
        Assert.Empty(game.Requests);
        Assert.Empty(game.Notes);
    }

    [Fact]
    public void DelayedOnsetStillHoldsNoteForAtLeastFiftyMilliseconds()
    {
        var game = new FakePerformance { CurrentInstrument = 1 };
        var player = new PlaybackController(game);
        player.Start(Plan(new NoteEvent(60, 0, 0.05), new NoteEvent(64, 0.1, 0.15)), 1, 0);
        player.Update(0.21);
        player.Update(0.261);
        player.Update(0.331);
        player.Update(0.365);
        Assert.Equal(["on:60", "off:60", "on:64"], game.Notes);
        player.Update(0.382);
        Assert.Equal(["on:60", "off:60", "on:64", "off:64"], game.Notes);
        Assert.False(player.IsActive);
    }

    [Fact]
    public void MissingKeyboardTimeoutExplainsTheActualSettingInsteadOfInstrumentFailure()
    {
        var game = new FakePerformance { CurrentInstrument = 1, KeyboardReady = false };
        var player = new PlaybackController(game);
        player.Start(Plan(), 1, 0);
        player.Update(5.1);
        Assert.Contains("Assign all notes to keyboard", player.Status);
        Assert.DoesNotContain("Instrument switching timed out", player.Status);
        Assert.Empty(game.Notes);
    }
}
