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
    duration_seconds: float = 0.0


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
    return ImportedSong(notes, tuple(sorted(warnings)), seconds)


def _segments(
    frames: list[int | None], step: float, duration: float, onsets: set[int] | None = None
) -> list[Note]:
    # Bridge brief detector dropouts, not musical rests; suppress isolated pitch glitches.
    frames = frames.copy()
    index = 0
    while index < len(frames):
        end = index + 1
        while end < len(frames) and frames[end] == frames[index]:
            end += 1
        if (
            index > 0 and end < len(frames) and (end - index) * step <= 0.06
            and frames[index - 1] == frames[end] and frames[end] is not None
        ):
            frames[index:end] = [frames[end]] * (end - index)
        index = end
    notes = []
    start = 0
    for end in range(1, len(frames) + 1):
        if (
            end == len(frames) or frames[end] != frames[start]
            or onsets is not None and end in onsets and (end - start) * step >= 0.1
        ):
            finish = min(end * step, duration)
            if frames[start] is not None and finish - start * step >= 0.05:
                notes.append(Note(frames[start], start * step, finish))
            start = end
    return notes


def read_audio(path: Path, mode: str = "solo") -> ImportedSong:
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
    # Opposite-phase stereo channels can cancel when averaged.
    mono = samples[:, int(np.argmax(np.mean(samples ** 2, axis=0)))]
    target_rate = 22050
    mono = librosa.resample(mono, orig_sr=sample_rate, target_sr=target_rate)
    hop = 256
    duration = len(mono) / target_rate
    detected_onsets = librosa.onset.onset_detect(
        y=mono, sr=target_rate, hop_length=hop, backtrack=True,
    )
    window = int(target_rate * 0.05)
    onsets = set()
    for index in detected_onsets:
        sample = int(index) * hop
        before = mono[max(0, sample - window):sample]
        after = mono[sample:sample + window]
        if before.size and after.size and np.mean(after ** 2) > np.mean(before ** 2) * 1.6:
            onsets.add(int(index))
    energy = librosa.feature.rms(y=mono, frame_length=512, hop_length=hop)[0]
    energy_floor = max(float(energy.max()) * 0.03, 1e-5)
    if mode == "mixed":
        harmonic = librosa.effects.harmonic(mono)
        pitches, magnitudes = librosa.piptrack(
            y=harmonic, sr=target_rate, n_fft=4096, hop_length=hop,
            fmin=float(librosa.note_to_hz("C2")), fmax=float(librosa.note_to_hz("C7")),
            threshold=0.15,
        )
        frames_by_pitch: dict[int, list[int | None]] = {}
        count = pitches.shape[1]
        for index in range(count):
            if index >= len(energy) or energy[index] < energy_floor:
                continue
            maximum = float(magnitudes[:, index].max())
            if maximum <= 0.01:
                continue
            candidates = sorted(
                ((float(pitches[bin_index, index]), float(magnitudes[bin_index, index]))
                 for bin_index in np.flatnonzero(magnitudes[:, index] >= maximum * 0.3)),
                key=lambda item: item[0],
            )
            fundamentals = []
            for frequency, strength in candidates:
                if frequency <= 0:
                    continue
                if any(
                    2 <= round(frequency / lower) <= 6
                    and abs(frequency / lower - round(frequency / lower)) < 0.035
                    and strength <= lower_strength
                    for lower, lower_strength in fundamentals
                ):
                    continue
                fundamentals.append((frequency, strength))
                pitch = int(round(float(librosa.hz_to_midi(frequency))))
                frames_by_pitch.setdefault(pitch, [None] * count)[index] = pitch
        notes = [
            note for frames in frames_by_pitch.values()
            for note in _segments(frames, hop / target_rate, duration, onsets)
        ]
        return ImportedSong(notes, (
            "Mixed audio uses harmonic spectral peak estimation, not trained source separation. "
            "Overtones may be mistaken for notes and overlapping instruments may be missed. "
            "Use a prepared multitrack MIDI or isolated stems for accurate ensemble parts.",
        ), duration)
    if mode != "solo":
        raise ValueError("Audio mode must be solo or mixed.")
    frequencies, voiced, probabilities = librosa.pyin(
        mono,
        sr=target_rate,
        fmin=float(librosa.note_to_hz("C2")),
        fmax=float(librosa.note_to_hz("C7")),
        frame_length=2048,
        hop_length=hop,
    )
    frames = []
    for index in range(len(frequencies)):
        pitch = None
        if (
            voiced[index] and probabilities[index] >= 0.25
            and index < len(energy) and energy[index] >= energy_floor
        ):
            frequency = float(frequencies[index])
            if math.isfinite(frequency) and frequency > 0:
                pitch = int(round(float(librosa.hz_to_midi(frequency))))
        frames.append(pitch)
    notes = _segments(frames, hop / target_rate, duration, onsets)
    return ImportedSong(
        notes,
        (
            "Audio uses monophonic pYIN pitch estimation, not source separation. "
            "Use an isolated melody or solo instrument; mixed songs, vocals and percussion "
            "can produce missing or incorrect notes.",
        ),
        duration,
    )


def read_song(path: Path, track: int | None = None, audio_mode: str = "solo") -> ImportedSong:
    if not path.is_file():
        raise ValueError(f"Input file does not exist: {path}")
    extension = path.suffix.lower()
    if extension in {".mid", ".midi"}:
        return read_midi(path, track)
    if extension in AUDIO_EXTENSIONS:
        if track is not None:
            raise ValueError("--track applies only to MIDI files.")
        song = read_audio(path, audio_mode)
        covered = 0.0
        end = 0.0
        for note in sorted(song.notes, key=lambda note: note.start):
            covered += max(0, note.end - max(end, note.start))
            end = max(end, note.end)
        if song.duration_seconds and covered / song.duration_seconds < 0.6:
            song = ImportedSong(song.notes, (*song.warnings,
                f"Detected pitched notes cover only {covered:.1f} of "
                f"{song.duration_seconds:.1f} seconds. Missing notes cannot be restored "
                "by arranging; try mixed mode, isolated stems or a prepared MIDI."
            ), song.duration_seconds)
        return song
    raise ValueError("Unsupported input. Use MIDI, WAV, FLAC, OGG or MP3.")
