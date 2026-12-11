import json
import subprocess
import sys

import mido
import pytest

from bardmidi.arrange import Note, arrange
from bardmidi.cli import main
from bardmidi.exporter import write_midi
from bardmidi.importers import read_midi
from bardmidi.instruments import get_instrument


def save_source(path):
    midi = mido.MidiFile(ticks_per_beat=480)
    tempo = mido.MidiTrack(
        [
            mido.MetaMessage("set_tempo", tempo=500_000),
            mido.MetaMessage("set_tempo", tempo=1_000_000, time=480),
        ]
    )
    melody = mido.MidiTrack(
        [
            mido.Message("note_on", note=60, velocity=100),
            mido.Message("note_off", note=60, time=480),
            mido.Message("note_on", note=64, velocity=100),
            mido.Message("note_on", note=64, velocity=0, time=480),
        ]
    )
    drums = mido.MidiTrack(
        [
            mido.Message("note_on", note=36, channel=9),
            mido.Message("note_off", note=36, channel=9, time=480),
        ]
    )
    midi.tracks.extend([tempo, melody, drums])
    midi.save(path)


def test_import_honors_tempo_and_track_filter_and_excludes_drums(tmp_path):
    path = tmp_path / "source.mid"
    save_source(path)
    song = read_midi(path, track=1)
    assert [(n.pitch, n.start, n.end) for n in song.notes] == [
        (60, 0, 0.5),
        (64, 0.5, 1.5),
    ]
    assert len(read_midi(path).notes) == 2
    with pytest.raises(ValueError, match="Track"):
        read_midi(path, track=3)


def test_equal_pitches_on_different_tracks_do_not_share_note_offs(tmp_path):
    path = tmp_path / "two-tracks.mid"
    midi = mido.MidiFile(ticks_per_beat=480)
    for duration in [960, 480]:
        midi.tracks.append(
            mido.MidiTrack(
                [
                    mido.Message("note_on", note=60),
                    mido.Message("note_off", note=60, time=duration),
                ]
            )
        )
    midi.save(path)
    assert sorted(n.end for n in read_midi(path).notes) == [0.5, 1.0]


def test_export_persists_playable_timing_and_selected_instrument(tmp_path):
    path = tmp_path / "nested" / "result.mid"
    arrangement = arrange([Note(48, 0.25, 1.25), Note(60, 0.35, 1), Note(84, 0.6, 0.8)])
    write_midi(path, arrangement, get_instrument("flute"))
    midi = mido.MidiFile(path)
    assert midi.type == 0
    assert any(m.type == "track_name" and m.name == "Flute" for m in midi.tracks[0])
    assert any(m.type == "program_change" and m.program == 73 for m in midi.tracks[0])
    assert any(m.type == "text" and m.text == "bardmidi:instrument=flute" for m in midi.tracks[0])
    notes = sorted(read_midi(path).notes, key=lambda n: n.start)
    assert len(notes) == 3
    for expected, actual in zip(arrangement.notes, notes):
        assert actual.pitch == expected.pitch
        assert actual.start == pytest.approx(expected.start, abs=0.00025)
        assert actual.end == pytest.approx(expected.end, abs=0.00025)
    for left, right in zip(notes, notes[1:]):
        assert right.start - left.start >= 0.1 - 1e-9
        assert right.start - left.end >= 0.01 - 1e-9


def test_cli_runs_as_subprocess_and_emits_one_json_response(tmp_path):
    source = tmp_path / "input with spaces.mid"
    target = tmp_path / "output with spaces.mid"
    save_source(source)
    completed = subprocess.run(
        [
            sys.executable,
            "-m",
            "bardmidi",
            "convert",
            str(source),
            "--output",
            str(target),
            "--instrument",
            "harp",
        ],
        capture_output=True,
        text=True,
        check=False,
    )
    assert completed.returncode == 0, completed.stderr
    assert len(completed.stdout.splitlines()) == 1
    response = json.loads(completed.stdout)
    assert response["schema_version"] == 1
    assert response["status"] == "ok"
    assert response["instrument"]["id"] == "harp"
    assert response["profile"]["max_polyphony"] == 1
    assert response["statistics"]["output_notes"] == 2
    assert response["statistics"]["duration_seconds"] == pytest.approx(1.5)
    assert target.is_file()
    assert len(read_midi(target).notes) == 2


def test_cli_instrument_discovery(capsys):
    assert main(["instruments"]) == 0
    response = json.loads(capsys.readouterr().out)
    instruments = response["instruments"]
    assert len({i["id"] for i in instruments}) == 28
    assert {i["id"] for i in instruments} >= {"harp", "piano", "electric-guitar-special"}


@pytest.mark.parametrize("failure", ["missing", "unknown-instrument", "bad-midi", "same-file"])
def test_cli_errors_do_not_create_output_or_destroy_input(tmp_path, capsys, failure):
    source = tmp_path / "source.mid"
    target = tmp_path / "result.mid"
    instrument = "harp"
    if failure != "missing":
        save_source(source)
    if failure == "unknown-instrument":
        instrument = "synthesizer"
    if failure == "bad-midi":
        source.write_bytes(b"not midi")
    if failure == "same-file":
        target = source
    original = source.read_bytes() if source.exists() else None
    exit_code = main(["convert", str(source), "--output", str(target), "--instrument", instrument])
    captured = capsys.readouterr()
    assert exit_code == 2
    response = json.loads(captured.out)
    assert response["status"] == "error"
    assert response["error"]["message"]
    assert captured.err
    if original is not None:
        assert source.read_bytes() == original
    if failure != "same-file":
        assert not target.exists()


def test_cli_invalid_arguments_are_json_errors(capsys):
    assert main(["convert"]) == 2
    assert json.loads(capsys.readouterr().out)["status"] == "error"


def test_failed_export_preserves_existing_output_and_cleans_temporary_file(tmp_path, monkeypatch):
    target = tmp_path / "existing.mid"
    original = b"previous output"
    target.write_bytes(original)

    def fail_save(*args, **kwargs):
        raise OSError("Simulated disk failure")

    monkeypatch.setattr(mido.MidiFile, "save", fail_save)
    with pytest.raises(OSError, match="Simulated disk failure"):
        write_midi(target, arrange([Note(60, 0, 0.5)]), get_instrument("harp"))
    assert target.read_bytes() == original
    assert list(tmp_path.iterdir()) == [target]
