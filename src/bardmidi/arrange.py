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
    duration_seconds: float = 0.0


def _distance(pitch: int) -> int:
    return max(MIN_PITCH - pitch, 0, pitch - MAX_PITCH)


def arrange(notes: list[Note], full: bool = False, duration: float = 0.0) -> Arrangement:
    if not notes:
        raise ValueError("No pitched notes were found in the input.")
    eligible = [note for note in notes if note.end - note.start >= MIN_DURATION - 1e-9]
    if not eligible:
        raise ValueError("No notes meet the minimum 50 ms duration.")
    if full:
        boundaries = sorted({time for note in eligible for time in (note.start, note.end)})
        reduced = []
        last_voice = None
        for start, end in zip(boundaries, boundaries[1:]):
            active = [note for note in eligible if note.start <= start < note.end]
            if not active:
                continue
            chosen = max(active, key=lambda note: (note.start, note.pitch))
            if reduced and last_voice is chosen and reduced[-1].end == start:
                previous = reduced.pop()
                reduced.append(Note(chosen.pitch, previous.start, end))
            else:
                reduced.append(Note(chosen.pitch, start, end))
            last_voice = chosen
        eligible = [note for note in reduced if note.end - note.start >= MIN_DURATION - 1e-9]
        if not eligible:
            raise ValueError("No playable melody remains after reducing overlapping parts.")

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
    return Arrangement(
        tuple(selected), len(notes), shift // 12, folded, max(0, len(notes) - len(selected)),
        max(duration, max(note.end for note in notes)),
    )


def ensemble_parts(notes: list[Note]) -> list[list[Note]]:
    if not notes:
        raise ValueError("No pitched notes were found in the input.")
    parts: list[list[Note]] = []
    for note in sorted(notes, key=lambda item: (item.start, -item.pitch)):
        if note.end - note.start < MIN_DURATION - 1e-9:
            continue
        available = next((
            part for part in parts
            if note.start - part[-1].start >= MIN_ONSET_INTERVAL - 1e-9
            and note.start >= part[-1].end - 1e-9
            and note.start - RELEASE_GAP - part[-1].start >= MIN_DURATION - 1e-9
        ), None)
        if available is None:
            available = []
            parts.append(available)
        elif available[-1].end > note.start - RELEASE_GAP:
            previous = available[-1]
            available[-1] = Note(
                previous.pitch, previous.start, note.start - RELEASE_GAP, previous.velocity
            )
        available.append(note)
    if not parts:
        raise ValueError("No notes meet the minimum 50 ms duration.")
    return parts
