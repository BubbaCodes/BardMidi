using System.Text;

namespace BardMidi;

public sealed record PlaylistTrack(PlaybackPlan Plan, uint Instrument);

public sealed class PlaylistController(PlaybackController playback, IPerformanceClient game,
    Action<string> say)
{
    public const string Farewell = "This will be my last song. Thank you everyone for taking the time to listen. " +
                                   "May the Twelve be with you.";
    private PlaylistTrack[] tracks = [];
    private int index;
    private bool announcements;
    private bool farewellSent;
    private bool trackStarted;
    private double nextActionAt;
    private double lastChatAt = double.NegativeInfinity;
    private double pausedAt;
    private double clock;
    private double startedAt;
    private double pauseDuration;
    private double stoppedElapsed;
    public bool IsActive { get; private set; }
    public bool IsPaused { get; private set; }
    public string Status { get; private set; } = "Select a saved playlist.";
    public double TotalSeconds { get; private set; }
    public double Elapsed(double now) => IsActive
        ? Math.Max(0, (IsPaused ? pausedAt : now) - startedAt - pauseDuration)
        : stoppedElapsed;
    public double Remaining(double now) => IsActive
        ? Math.Max(0, TotalSeconds - Elapsed(now)) : Math.Max(0, TotalSeconds - stoppedElapsed);

    public static string Announcement(PlaybackPlan plan)
    {
        var title = Clean(plan.Title);
        var artist = Clean(plan.Artist);
        return $"Now playing: {title} - {(artist.Length == 0 ? "Unknown artist" : artist)}";
    }

    private static string Clean(string text) => string.Concat(text.EnumerateRunes()
        .Where(rune => !Rune.IsControl(rune) && rune.Value is not (0x3C or 0x3E))
        .Select(rune => rune.ToString())).Trim();

    public static string SayCommand(string text)
    {
        var result = new StringBuilder("/say ");
        var bytes = 5;
        foreach (var rune in Clean(text).EnumerateRunes())
        {
            if (bytes + rune.Utf8SequenceLength > 450)
                break;
            result.Append(rune.ToString());
            bytes += rune.Utf8SequenceLength;
        }
        if (bytes == 5)
            throw new InvalidOperationException("Cannot send an empty announcement.");
        return result.ToString();
    }

    public void Start(PlaylistTrack[] selected, bool announce, double now)
    {
        if (IsActive || playback.IsActive)
            throw new InvalidOperationException("Stop the current playback first.");
        if (game.BlockReason is { } reason)
            throw new InvalidOperationException(reason);
        if (selected.Length == 0)
            throw new InvalidOperationException("Add songs to the playlist first.");
        foreach (var track in selected)
        {
            PlaybackController.Validate(track.Plan);
            if (track.Instrument == 0)
                throw new InvalidOperationException("A playlist instrument is unavailable.");
        }
        tracks = selected.ToArray();
        announcements = announce;
        index = 0;
        farewellSent = trackStarted = IsPaused = false;
        TotalSeconds = tracks.Sum(track => Math.Max(track.Plan.DurationSeconds, track.Plan.Notes[^1].End))
                       + tracks.Length * 0.2;
        if (announcements)
            TotalSeconds += 5 + tracks.SkipLast(1).Sum(track =>
                Math.Max(0, 5 - Math.Max(track.Plan.DurationSeconds, track.Plan.Notes[^1].End) - 0.2));
        nextActionAt = now;
        clock = now;
        startedAt = now;
        pauseDuration = stoppedElapsed = 0;
        playback.Stop();
        IsActive = true;
        Status = "Starting playlist...";
    }

    public void Update(double now)
    {
        clock = now;
        playback.Update(now);
        if (!IsActive)
            return;
        if (game.BlockReason is { } reason)
        {
            Stop(reason, error: true);
            return;
        }
        if (playback.State == PlaybackState.Error)
        {
            Stop(playback.Status, error: true);
            return;
        }
        if (IsPaused)
            return;
        if (trackStarted)
        {
            Status = $"{index + 1}/{tracks.Length}: {tracks[index].Plan.Title} - {playback.Status}";
            if (playback.IsActive)
                return;
            if (playback.Status != "Song finished.")
            {
                Stop("Playlist stopped because the song was interrupted.");
                return;
            }
            trackStarted = false;
            index++;
            if (index == tracks.Length)
            {
                stoppedElapsed = Elapsed(now);
                TotalSeconds = stoppedElapsed;
                IsActive = false;
                Status = "Playlist finished.";
                return;
            }
        }
        if (now < nextActionAt || announcements && now - lastChatAt < 5)
        {
            Status = "Waiting between playlist announcements...";
            return;
        }
        if (announcements && index == tracks.Length - 1 && !farewellSent)
        {
            say(SayCommand(Farewell));
            lastChatAt = now;
            farewellSent = true;
            nextActionAt = now + 5;
            return;
        }
        if (announcements)
        {
            say(SayCommand(Announcement(tracks[index].Plan)));
            lastChatAt = now;
        }
        playback.Start(tracks[index].Plan, tracks[index].Instrument, now);
        trackStarted = true;
        Status = $"Starting {tracks[index].Plan.Title}...";
    }

    public void Pause(double now)
    {
        if (!IsActive || IsPaused)
            throw new InvalidOperationException("No running playlist to pause.");
        pausedAt = now;
        clock = now;
        if (playback.IsActive)
            playback.Pause(now);
        IsPaused = true;
        Status = "Playlist paused.";
    }

    public void Resume(double now)
    {
        clock = now;
        if (!IsPaused)
            throw new InvalidOperationException("The playlist is not paused.");
        nextActionAt += now - pausedAt;
        pauseDuration += now - pausedAt;
        if (playback.IsPaused)
            playback.Resume(now);
        IsPaused = false;
    }

    public void Stop(string reason = "Playlist stopped.", bool error = false)
    {
        if (IsActive)
            stoppedElapsed = Elapsed(clock);
        IsActive = IsPaused = false;
        trackStarted = false;
        Status = reason;
        playback.Stop(reason, error);
    }
}
