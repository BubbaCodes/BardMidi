namespace BardMidi;

public interface IPerformanceClient
{
    string? BlockReason { get; }
    uint CurrentInstrument { get; }
    bool KeyboardReady { get; }
    void RequestInstrument(uint instrument);
    void NoteOn(int pitch);
    void NoteOff(int pitch);
}

public enum PlaybackState { Idle, LeavingInstrument, EquippingInstrument, Settling, Playing, Error }

public sealed class PlaybackController(IPerformanceClient client)
{
    public PlaybackState State { get; private set; }
    public string Status { get; private set; } = "Select a song and arrangement, then press Play Song.";
    public bool IsActive => State is not (PlaybackState.Idle or PlaybackState.Error);
    public bool IsPaused { get; private set; }
    private NoteEvent[] notes = [];
    private uint instrument;
    private int index;
    private int? heldPitch;
    private double deadline;
    private double readyAt;
    private double startedAt;
    private double releasedAt = double.NegativeInfinity;
    private double pressedAt = double.NegativeInfinity;
    private double pausedAt;
    private bool resumeHeld;
    public double DurationSeconds { get; private set; }

    public void Start(PlaybackPlan plan, uint requestedInstrument, double now)
    {
        if (IsActive)
            throw new InvalidOperationException("Stop the current song before starting another.");
        if (client.BlockReason is { } reason)
            throw new InvalidOperationException(reason);
        Validate(plan);
        if (requestedInstrument == 0)
            throw new InvalidOperationException("The selected instrument is not available.");
        notes = plan.Notes.ToArray();
        instrument = requestedInstrument;
        index = 0;
        heldPitch = null;
        IsPaused = resumeHeld = false;
        DurationSeconds = Math.Max(plan.DurationSeconds, notes[^1].End);
        releasedAt = pressedAt = double.NegativeInfinity;
        deadline = now + 5;
        if (client.CurrentInstrument == instrument)
            Settle(now);
        else if (client.CurrentInstrument != 0)
        {
            State = PlaybackState.LeavingInstrument;
            Status = "Putting away the current Performance instrument...";
            client.RequestInstrument(0);
        }
        else
            Equip();
    }

    public static void Validate(PlaybackPlan plan)
    {
        if (plan.SchemaVersion != 1 || plan.Status != "ok" || plan.Notes is not { Length: > 0 })
            throw new InvalidOperationException("The engine returned an invalid playback plan.");
        if (!double.IsFinite(plan.DurationSeconds) || plan.DurationSeconds < 0)
            throw new InvalidOperationException("The engine returned an invalid arrangement duration.");
        NoteEvent? previous = null;
        foreach (var note in plan.Notes)
        {
            if (note is null || note.Pitch is < 48 or > 84 ||
                !double.IsFinite(note.Start) || !double.IsFinite(note.End) ||
                note.Start < 0 || note.End - note.Start < 0.05 - 1e-8 ||
                previous is not null && (note.Start - previous.Start < 0.1 - 1e-8 ||
                                         note.Start - previous.End < 0.01 - 1e-8))
                throw new InvalidOperationException("The arrangement exceeds the single-Bard profile.");
            previous = note;
        }
    }

    public void Update(double now)
    {
        if (!IsActive)
            return;
        if (client.BlockReason is { } reason)
        {
            Stop(reason, error: true);
            return;
        }
        if (IsPaused)
        {
            if (State == PlaybackState.Playing &&
                (client.CurrentInstrument != instrument || !client.KeyboardReady))
                Stop("Performance was closed or the instrument changed while paused.", error: true);
            return;
        }
        if (State != PlaybackState.Playing && now >= deadline)
        {
            Stop(State == PlaybackState.Settling
                    ? "Performance keyboard unavailable. Open its gear settings, Keyboard Controls, " +
                      "and enable Assign all notes to keyboard."
                    : "Instrument switching timed out. Check that Performance is unlocked.",
                error: true);
            return;
        }
        switch (State)
        {
            case PlaybackState.LeavingInstrument:
                if (client.CurrentInstrument == 0)
                    Equip();
                break;
            case PlaybackState.EquippingInstrument:
                if (client.CurrentInstrument == instrument)
                    Settle(now);
                break;
            case PlaybackState.Settling:
                if (client.CurrentInstrument != instrument)
                    Stop("The instrument changed before playback could start.", error: true);
                else if (now >= readyAt && client.KeyboardReady)
                {
                    startedAt = now;
                    State = PlaybackState.Playing;
                    Status = "Playing.";
                    PlayTick(now);
                }
                break;
            case PlaybackState.Playing:
                if (client.CurrentInstrument != instrument || !client.KeyboardReady)
                    Stop("Performance was closed or the instrument changed.", error: true);
                else
                    PlayTick(now);
                break;
        }
    }

    private void Equip()
    {
        State = PlaybackState.EquippingInstrument;
        Status = "Switching to the arrangement's instrument...";
        client.RequestInstrument(instrument);
    }

    private void Settle(double now)
    {
        State = PlaybackState.Settling;
        Status = "Waiting for the Performance keyboard...";
        readyAt = now + 0.2;
    }

    private void PlayTick(double now)
    {
        var elapsed = now - startedAt;
        if (index == notes.Length)
        {
            if (elapsed >= DurationSeconds)
                Stop("Song finished.");
            return;
        }
        var note = notes[index];
        if (heldPitch is not null)
        {
            if (elapsed >= note.End && now - pressedAt >= 0.05 - 1e-8)
            {
                Release();
                releasedAt = now;
                index++;
                if (index == notes.Length && elapsed >= DurationSeconds)
                    Stop("Song finished.");
            }
            return;
        }
        if (elapsed >= note.End || !resumeHeld && elapsed - note.Start > 0.1)
        {
            Stop("Playback fell behind the score. Check frame rate before trying again.", error: true);
            return;
        }
        if (elapsed >= note.Start && now - releasedAt >= 0.01 && now - pressedAt >= 0.1 - 1e-8)
        {
            // Record ownership before the native call so failures still attempt a release.
            heldPitch = note.Pitch;
            resumeHeld = false;
            client.NoteOn(note.Pitch);
            pressedAt = now;
        }
    }

    public void Pause(double now)
    {
        if (!IsActive || IsPaused)
            throw new InvalidOperationException("No running song to pause.");
        Update(now);
        if (!IsActive)
            return;
        pausedAt = now;
        IsPaused = true;
        resumeHeld = heldPitch != null;
        Release();
        Status = "Paused.";
    }

    public void Resume(double now)
    {
        if (!IsPaused)
            throw new InvalidOperationException("Playback is not paused.");
        var delay = now - pausedAt;
        startedAt += delay;
        deadline += delay;
        readyAt += delay;
        releasedAt = pressedAt = double.NegativeInfinity;
        IsPaused = false;
        Status = State == PlaybackState.Playing ? "Playing." : "Waiting for the Performance keyboard...";
    }

    private void Release()
    {
        if (heldPitch is not { } pitch)
            return;
        heldPitch = null;
        client.NoteOff(pitch);
    }

    public void Stop(string message = "Stopped.", bool error = false)
    {
        State = error ? PlaybackState.Error : PlaybackState.Idle;
        IsPaused = false;
        Status = message;
        Release();
    }
}
