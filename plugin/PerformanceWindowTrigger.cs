namespace BardMidi;

public sealed class PerformanceWindowTrigger
{
    private uint previousInstrument;

    public bool Observe(bool isBard, uint instrument)
    {
        var current = isBard ? instrument : 0;
        var changed = current != 0 && current != previousInstrument;
        previousInstrument = current;
        return changed;
    }
}
