import math
from dataclasses import dataclass

MIN_PITCH = 48
MAX_PITCH = 84
MIN_DURATION = 0.05
MIN_ONSET_INTERVAL = 0.1
RELEASE_GAP = 0.01
VELOCITY = 96


@dataclass(frozen=True)
class Note:
    pitch: int
    start: float
    end: float
    velocity: int = VELOCITY

    def __post_init__(self) -> None:
        if type(self.pitch) is not int or not 0 <= self.pitch <= 127:
            raise ValueError("Note pitch must be an integer from 0 to 127.")
        if not math.isfinite(self.start) or not math.isfinite(self.end):
            raise ValueError("Note times must be finite.")
        if self.start < 0 or self.end <= self.start:
            raise ValueError("Notes must have nonnegative starts and positive durations.")
        if type(self.velocity) is not int or not 1 <= self.velocity <= 127:
            raise ValueError("Note velocity must be an integer from 1 to 127.")


@dataclass(frozen=True)
class Arrangement:
    notes: tuple[Note, ...]
    source_notes: int
    octave_shift: int
    folded_notes: int
    dropped_notes: int


def _distance(pitch: int) -> int:
    return max(MIN_PITCH - pitch, 0, pitch - MAX_PITCH)


def arrange(notes: list[Note]) -> Arrangement:
    if not notes:
        raise ValueError("No pitched notes were found in the input.")
    eligible = [note for note in notes if note.end - note.start >= MIN_DURATION - 1e-9]
    if not eligible:
        raise ValueError("No notes meet the minimum 50 ms duration.")

    shift = min(
        range(-120, 121, 12),
        key=lambda offset: (
            sum(_distance(note.pitch + offset) > 0 for note in eligible),
            sum(_distance(note.pitch + offset) for note in eligible),
            abs(offset),
            offset,
        ),
    )
    selected: list[Note] = []
    folded = 0
    # Highest simultaneous onset wins. Later onsets interrupt the preceding note.
    for note in sorted(eligible, key=lambda n: (n.start, -n.pitch, -n.end)):
        if selected and note.start - selected[-1].start < MIN_ONSET_INTERVAL - 1e-9:
            continue
        pitch = note.pitch + shift
        was_folded = not MIN_PITCH <= pitch <= MAX_PITCH
        while pitch < MIN_PITCH:
            pitch += 12
        while pitch > MAX_PITCH:
            pitch -= 12
        if selected:
            previous = selected[-1]
            selected[-1] = Note(
                previous.pitch,
                previous.start,
                min(previous.end, note.start - RELEASE_GAP),
            )
        selected.append(Note(pitch, note.start, note.end))
        folded += was_folded
    return Arrangement(tuple(selected), len(notes), shift // 12, folded, len(notes) - len(selected))
