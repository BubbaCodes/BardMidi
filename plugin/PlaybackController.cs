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
    private NoteEvent[] notes = [];
    private uint instrument;
    private int index;
    private int? heldPitch;
    private double deadline;
    private double readyAt;
    private double startedAt;
    private double releasedAt = double.NegativeInfinity;
    private double pressedAt = double.NegativeInfinity;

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
        if (State != PlaybackState.Playing && now >= deadline)
        {
            Stop("Instrument switching timed out. Unlock Performance and use the expanded keyboard.",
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
        var note = notes[index];
        if (heldPitch is not null)
        {
            if (elapsed >= note.End && now - pressedAt >= 0.05 - 1e-8)
            {
                Release();
                releasedAt = now;
                index++;
                if (index == notes.Length)
                    Stop("Song finished.");
            }
            return;
        }
        if (elapsed >= note.End || elapsed - note.Start > 0.1)
        {
            Stop("Playback fell behind the score. Check frame rate before trying again.", error: true);
            return;
        }
        if (elapsed >= note.Start && now - releasedAt >= 0.01 && now - pressedAt >= 0.1 - 1e-8)
        {
            // Record ownership before the native call so failures still attempt a release.
            heldPitch = note.Pitch;
            client.NoteOn(note.Pitch);
            pressedAt = now;
        }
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
        Status = message;
        Release();
    }
}
