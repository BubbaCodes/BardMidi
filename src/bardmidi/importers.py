import math
from collections import defaultdict, deque
from dataclasses import dataclass
from pathlib import Path

import mido

from bardmidi.arrange import Note

AUDIO_EXTENSIONS = {".wav", ".flac", ".ogg", ".mp3"}


@dataclass(frozen=True)
class ImportedSong:
    notes: list[Note]
    warnings: tuple[str, ...]


def read_midi(path: Path, track: int | None = None) -> ImportedSong:
    midi = mido.MidiFile(path)
    if midi.type == 2:
        raise ValueError("Asynchronous type-2 MIDI is unsupported. Export a type-0 or type-1 file.")
    if midi.ticks_per_beat <= 0:
        raise ValueError("SMPTE MIDI timing is unsupported. Export with ticks-per-beat timing.")
    if track is not None and not 0 <= track < len(midi.tracks):
        raise ValueError(f"Track must be between 0 and {len(midi.tracks) - 1} (zero-based).")
    events = []
    for track_index, messages in enumerate(midi.tracks):
        ticks = 0
        for index, message in enumerate(messages):
            ticks += message.time
            events.append((ticks, track_index, index, message))
    events.sort(key=lambda event: event[:3])
    active: dict[tuple[int, int, int], deque[tuple[float, int]]] = defaultdict(deque)
    notes = []
    warnings = {"MIDI dynamics, sustain, pitch bends and expression are not reproduced."}
    tempo = 500_000
    previous_tick = 0
    seconds = 0.0
    for tick, track_index, _, message in events:
        seconds += mido.tick2second(tick - previous_tick, midi.ticks_per_beat, tempo)
        previous_tick = tick
        if message.type == "set_tempo":
            if message.tempo <= 0:
                raise ValueError("MIDI tempo must be positive.")
            tempo = message.tempo
        if track is not None and track_index != track:
            continue
        if message.type not in {"note_on", "note_off"}:
            continue
        if message.channel == 9:
            warnings.add("General MIDI drum-channel notes were excluded.")
            continue
        key = (track_index, message.channel, message.note)
        if message.type == "note_on" and message.velocity > 0:
            active[key].append((seconds, message.velocity))
        elif active[key]:
            start, velocity = active[key].popleft()
            if seconds > start:
                notes.append(Note(message.note, start, seconds, velocity))
        else:
            warnings.add("Unmatched note-off events were ignored.")
    for (_, _, pitch), starts in active.items():
        for start, velocity in starts:
            warnings.add("Unclosed notes were ended at the end of the MIDI file.")
            if seconds > start:
                notes.append(Note(pitch, start, seconds, velocity))
    return ImportedSong(notes, tuple(sorted(warnings)))


def read_audio(path: Path) -> ImportedSong:
    try:
        import librosa
        import numpy as np
        import soundfile as sf
    except ImportError as error:
        raise ValueError("Audio support is missing. Install 'bardmidi[audio]'.") from error

    # Use libsndfile directly so unavailable codecs fail rather than invoking a hidden fallback.
    try:
        samples, sample_rate = sf.read(path, dtype="float32", always_2d=True)
    except (sf.LibsndfileError, sf.SoundFileRuntimeError) as error:
        raise ValueError(f"Cannot decode audio: {error}. Try PCM WAV or FLAC.") from error
    if samples.size == 0 or not np.isfinite(samples).all():
        raise ValueError("Audio is empty or contains non-finite samples.")
    mono = samples.mean(axis=1)
    target_rate = 22050
    mono = librosa.resample(mono, orig_sr=sample_rate, target_sr=target_rate)
    hop = 256
    frequencies, voiced, probabilities = librosa.pyin(
        mono,
        sr=target_rate,
        fmin=float(librosa.note_to_hz("C2")),
        fmax=float(librosa.note_to_hz("C7")),
        frame_length=2048,
        hop_length=hop,
    )
    notes = []
    current_pitch = None
    start = 0.0
    duration = len(mono) / target_rate
    for index in range(len(frequencies) + 1):
        time = min(index * hop / target_rate, duration)
        pitch = None
        if index < len(frequencies) and voiced[index] and probabilities[index] >= 0.6:
            frequency = float(frequencies[index])
            if math.isfinite(frequency) and frequency > 0:
                pitch = int(round(float(librosa.hz_to_midi(frequency))))
        if pitch != current_pitch:
            if current_pitch is not None and time > start:
                notes.append(Note(current_pitch, start, time))
            current_pitch, start = pitch, time
    return ImportedSong(
        notes,
        (
            "Audio uses monophonic pYIN pitch estimation, not source separation. "
            "Use an isolated melody or solo instrument; mixed songs, vocals and percussion "
            "can produce missing or incorrect notes.",
        ),
    )


def read_song(path: Path, track: int | None = None) -> ImportedSong:
    if not path.is_file():
        raise ValueError(f"Input file does not exist: {path}")
    extension = path.suffix.lower()
    if extension in {".mid", ".midi"}:
        return read_midi(path, track)
    if extension in AUDIO_EXTENSIONS:
        if track is not None:
            raise ValueError("--track applies only to MIDI files.")
        return read_audio(path)
    raise ValueError("Unsupported input. Use MIDI, WAV, FLAC, OGG or MP3.")
