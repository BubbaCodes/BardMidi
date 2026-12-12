import os
import tempfile
from pathlib import Path

import mido

from bardmidi.arrange import Arrangement
from bardmidi.instruments import Instrument

TICKS_PER_BEAT = 1000
TEMPO = 500_000


def write_midi(path: Path, arrangement: Arrangement, instrument: Instrument) -> None:
    midi = mido.MidiFile(type=0, ticks_per_beat=TICKS_PER_BEAT)
    track = mido.MidiTrack()
    midi.tracks.append(track)
    track.append(mido.MetaMessage("track_name", name=instrument.name))
    track.append(mido.MetaMessage("text", text=f"bardmidi:instrument={instrument.id}"))
    track.append(mido.MetaMessage("set_tempo", tempo=TEMPO))
    track.append(mido.Message("program_change", program=instrument.gm_program, channel=0))
    events = []
    for note in arrangement.notes:
        start = round(mido.second2tick(note.start, TICKS_PER_BEAT, TEMPO))
        end = round(mido.second2tick(note.end, TICKS_PER_BEAT, TEMPO))
        events.append((start, 1, note.pitch, note.velocity))
        events.append((end, 0, note.pitch, 0))
    previous = 0
    for tick, on, pitch, velocity in sorted(events):
        track.append(
            mido.Message(
                "note_on" if on else "note_off",
                channel=0,
                note=pitch,
                velocity=velocity,
                time=tick - previous,
            )
        )
        previous = tick
    ending = round(mido.second2tick(arrangement.duration_seconds, TICKS_PER_BEAT, TEMPO))
    track.append(mido.MetaMessage("end_of_track", time=max(0, ending - previous)))
    path.parent.mkdir(parents=True, exist_ok=True)
    descriptor, temporary = tempfile.mkstemp(suffix=".mid", dir=path.parent)
    try:
        with os.fdopen(descriptor, "wb") as stream:
            midi.save(file=stream)
        os.replace(temporary, path)
    finally:
        if os.path.exists(temporary):
            os.unlink(temporary)
