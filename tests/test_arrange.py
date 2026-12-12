import math

import pytest

from bardmidi.arrange import (
    MAX_PITCH,
    MIN_DURATION,
    MIN_ONSET_INTERVAL,
    MIN_PITCH,
    RELEASE_GAP,
    Note,
    arrange,
    ensemble_parts,
)


def test_arrangement_reduces_polyphony_density_and_short_notes():
    result = arrange(
        [
            Note(60, 0, 1),
            Note(72, 0, 1),
            Note(74, 0.04, 0.4),
            Note(76, 0.2, 0.7),
            Note(77, 0.5, 0.51),
            Note(79, 0.8, 1.2),
        ]
    )
    assert [note.pitch for note in result.notes] == [72, 76, 79]
    assert result.dropped_notes == 3
    for note in result.notes:
        assert MIN_PITCH <= note.pitch <= MAX_PITCH
        assert note.end - note.start >= MIN_DURATION - 1e-9
        assert note.velocity == 96
    for left, right in zip(result.notes, result.notes[1:]):
        assert right.start - left.start >= MIN_ONSET_INTERVAL
        assert right.start - left.end >= RELEASE_GAP - 1e-9


def test_octave_shift_preserves_intervals_and_timing():
    result = arrange([Note(24, 0.3, 0.7), Note(28, 1.2, 1.7)])
    assert result.octave_shift == 2
    assert result.folded_notes == 0
    assert [(n.pitch, n.start, n.end) for n in result.notes] == [
        (48, 0.3, 0.7),
        (52, 1.2, 1.7),
    ]


def test_wide_range_is_folded_without_changing_pitch_classes():
    source = [Note(pitch, float(i), i + 0.2) for i, pitch in enumerate([0, 61, 127])]
    result = arrange(source)
    assert result.folded_notes > 0
    assert all(MIN_PITCH <= note.pitch <= MAX_PITCH for note in result.notes)
    assert [n.pitch % 12 for n in result.notes] == [n.pitch % 12 for n in source]


def test_boundary_durations_and_onsets_are_retained():
    result = arrange([Note(48, 0, 0.05), Note(84, 0.1, 0.15)])
    assert len(result.notes) == 2
    assert result.octave_shift == 0


@pytest.mark.parametrize("notes", [[], [Note(60, 0, 0.01)]])
def test_unusable_songs_are_explicit_errors(notes):
    with pytest.raises(ValueError):
        arrange(notes)


@pytest.mark.parametrize(
    "pitch,start,end",
    [(128, 0, 1), (60, -1, 1), (60, 1, 1), (60, 0, math.nan), (60, 0, math.inf)],
)
def test_invalid_notes_are_rejected(pitch, start, end):
    with pytest.raises(ValueError):
        Note(pitch, start, end)


def test_full_reduction_resumes_underlying_voice_instead_of_cutting_it_off():
    result = arrange([Note(60, 0, 2), Note(67, 0.5, 1)], full=True, duration=3)
    assert [(note.pitch, note.start, note.end) for note in result.notes] == [
        (60, 0, 0.49), (67, 0.5, 0.99), (60, 1, 2),
    ]
    assert result.duration_seconds == 3


def test_ensemble_retains_overlapping_notes_as_independently_playable_parts():
    source = [Note(60, 0, 1), Note(64, 0, 1), Note(67, 0, 1), Note(72, 1.2, 2)]
    parts = ensemble_parts(source)
    assert len(parts) == 3
    assert sorted(note.pitch for part in parts for note in part) == [60, 64, 67, 72]
    for part in parts:
        assert arrange(part).dropped_notes == 0


def test_full_reduction_does_not_merge_repeated_attacks_of_the_same_pitch():
    result = arrange([Note(60, 0, 0.5), Note(60, 0.5, 1)], full=True)
    assert [(note.start, note.end) for note in result.notes] == [(0, 0.49), (0.5, 1)]
