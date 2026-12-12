using System.Text;
using Xunit;

namespace BardMidi.Tests;

public sealed class PlaylistTests
{
    private sealed class Game : IPerformanceClient
    {
        public string? BlockReason { get; set; }
        public uint CurrentInstrument { get; set; } = 1;
        public bool KeyboardReady { get; set; } = true;
        public List<string> Notes { get; } = [];
        public List<uint> Instruments { get; } = [];
        public void RequestInstrument(uint instrument) => Instruments.Add(instrument);
        public void NoteOn(int pitch) => Notes.Add($"on:{pitch}");
        public void NoteOff(int pitch) => Notes.Add($"off:{pitch}");
    }

    private static PlaybackPlan Plan(string title = "Original melody", double duration = 0.5) => new()
    {
        SchemaVersion = 1,
        Status = "ok",
        ArrangementId = Guid.NewGuid().ToString(),
        SongId = "song",
        Title = title,
        Artist = "Test artist",
        Instrument = new InstrumentInfo { Id = "harp", Name = "Harp", Family = "strings", GmProgram = 46 },
        Notes = [new NoteEvent(60, 0, 0.5)],
        DurationSeconds = duration,
    };

    [Fact]
    public void PlaylistAnnouncesSongsAndFarewellOnceBeforeLastSongWithChatSpacing()
    {
        var game = new Game();
        var playback = new PlaybackController(game);
        var messages = new List<string>();
        var playlist = new PlaylistController(playback, game, messages.Add);
        playlist.Start([new(Plan("First"), 1), new(Plan("Final"), 1)], true, 0);
        playlist.Update(0);
        playlist.Update(0.21);
        playlist.Update(0.72);
        playlist.Update(4.99);
        Assert.Single(messages);
        playlist.Update(5);
        Assert.Equal("/say " + PlaylistController.Farewell, messages[1]);
        playlist.Update(9.99);
        Assert.Equal(2, messages.Count);
        playlist.Update(10);
        playlist.Update(10.21);
        playlist.Update(10.72);
        Assert.Equal("/say Now playing: Final - Test artist", messages[2]);
        Assert.Equal(3, messages.Count);
        Assert.Equal(["on:60", "off:60", "on:60", "off:60"], game.Notes);
        Assert.False(playlist.IsActive);
        Assert.Equal(0, playlist.Remaining(20));
        Assert.Equal(10.72, playlist.Elapsed(20), 6);
    }

    [Fact]
    public void PauseReleasesHeldNoteFreezesTimersAndResumesWithoutRestartingSong()
    {
        var game = new Game();
        var playback = new PlaybackController(game);
        var messages = new List<string>();
        var playlist = new PlaylistController(playback, game, messages.Add);
        playlist.Start([new(Plan(duration: 2), 1)], false, 0);
        playlist.Update(0);
        playlist.Update(0.21);
        playlist.Pause(0.4);
        Assert.Equal(["on:60", "off:60"], game.Notes);
        Assert.Equal(0.4, playlist.Elapsed(100), 6);
        playlist.Update(100);
        Assert.Empty(messages);
        playlist.Resume(100.4);
        playlist.Update(100.4);
        Assert.Equal(["on:60", "off:60", "on:60"], game.Notes);
        playlist.Update(100.72);
        Assert.True(playlist.IsActive);
        playlist.Update(102.22);
        Assert.False(playlist.IsActive);
        Assert.Equal(2.22, playlist.Elapsed(200), 6);
    }

    [Fact]
    public void PausingBeforeFarewellPreventsChatAndInstrumentChanges()
    {
        var game = new Game { CurrentInstrument = 0 };
        var messages = new List<string>();
        var playlist = new PlaylistController(new PlaybackController(game), game, messages.Add);
        playlist.Start([new(Plan(), 1)], true, 0);
        playlist.Pause(0);
        playlist.Update(100);
        Assert.Empty(messages);
        Assert.Empty(game.Instruments);
        playlist.Resume(100);
        playlist.Update(100);
        Assert.Single(messages);
        Assert.Empty(game.Instruments);
        playlist.Stop();
        playlist.Update(200);
        Assert.Single(messages);
    }

    [Fact]
    public void JobChangeWhilePausedStopsPlaylistWithoutFurtherAnnouncements()
    {
        var game = new Game();
        var messages = new List<string>();
        var playlist = new PlaylistController(new PlaybackController(game), game, messages.Add);
        playlist.Start([new(Plan(), 1), new(Plan(), 1)], true, 0);
        playlist.Update(0);
        playlist.Update(0.21);
        playlist.Pause(0.3);
        game.BlockReason = "You must be on Bard.";
        playlist.Update(20);
        Assert.False(playlist.IsActive);
        Assert.Single(messages);
        Assert.Equal(["on:60", "off:60"], game.Notes);
    }

    [Fact]
    public void ChatFailureCannotStartANoteOrContinueToAnotherSong()
    {
        var game = new Game();
        var playlist = new PlaylistController(new PlaybackController(game), game,
            _ => throw new InvalidOperationException("Chat unavailable"));
        playlist.Start([new(Plan(), 1)], true, 0);
        Assert.Throws<InvalidOperationException>(() => playlist.Update(0));
        playlist.Stop("Chat unavailable", error: true);
        playlist.Update(20);
        Assert.False(playlist.IsActive);
        Assert.Empty(game.Notes);
    }

    [Fact]
    public void AnnouncementIsSingleSafeSayCommandWithUtf8ByteLimit()
    {
        var plan = Plan(new string('\u6B4C', 300) + "\r\n/shutdown<se.1>");
        var command = PlaylistController.SayCommand(PlaylistController.Announcement(plan));
        Assert.StartsWith("/say Now playing: ", command);
        Assert.True(Encoding.UTF8.GetByteCount(command) <= 450);
        Assert.DoesNotContain('\n', command);
        Assert.DoesNotContain('<', command);
        Assert.DoesNotContain('\uFFFD', command);
    }

    [Fact]
    public void NamingAndFilteringMultiplePlaylistsPreservesCreationTimeAndArrangements()
    {
        var created = DateTimeOffset.Parse("2026-12-12T18:30:00Z");
        var playlists = new List<SavedPlaylist>();
        var evening = SavedPlaylist.Save(playlists, null, " Evening ");
        evening.CreatedAt = created;
        evening.ArrangementIds.AddRange(["harp-id", "flute-id", "harp-id"]);
        var morning = SavedPlaylist.Save(playlists, null, "Morning");
        morning.CreatedAt = created.AddDays(-1);
        morning.ArrangementIds.Add("piano-id");
        Assert.Throws<InvalidOperationException>(() => SavedPlaylist.Save(playlists, null, "evening"));
        Assert.Throws<InvalidOperationException>(() => SavedPlaylist.Save(playlists, evening, " "));
        SavedPlaylist.Save(playlists, evening, "Evening concert");
        Assert.Equal(created, evening.CreatedAt);
        Assert.Equal(["harp-id", "flute-id", "harp-id"], evening.ArrangementIds);
        var from = created.LocalDateTime.AddMinutes(-1);
        var to = created.LocalDateTime.AddMinutes(1);
        Assert.Equal([evening], playlists.Where(value =>
            value.Matches("CONCERT", from, to, new HashSet<string> { "flute-id" })));
        Assert.False(evening.Matches("", from, to, new HashSet<string> { "piano-id" }));
        Assert.False(morning.Matches("", from, to, null));
    }
}
