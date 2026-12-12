import json
import sqlite3
from pathlib import Path

import mido
import pytest

from bardmidi.cli import main
from bardmidi.importers import read_midi
from bardmidi.library import SongLibrary


def source_file(tmp_path):
    source = tmp_path / "source.mid"
    midi = mido.MidiFile(ticks_per_beat=480)
    midi.tracks.append(
        mido.MidiTrack(
            [
                mido.Message("note_on", note=24),
                mido.Message("note_off", note=24, time=480),
                mido.Message("note_on", note=28),
                mido.Message("note_off", note=28, time=480),
            ]
        )
    )
    midi.save(source)
    return source


def test_library_persists_songs_and_rearranges_without_original(tmp_path):
    directory = tmp_path / "library with spaces"
    library = SongLibrary(directory)
    assert library.songs() == []
    source = source_file(tmp_path)
    created = library.import_song(source, "harp", title="Original melody")
    source.unlink()
    reopened = SongLibrary(directory)
    added = reopened.add_arrangement(created["song_id"], "flute")
    songs = reopened.songs()
    assert len(songs) == 1
    assert songs[0]["title"] == "Original melody"
    assert {a["instrument"]["id"] for a in songs[0]["arrangements"]} == {"harp", "flute"}
    for saved in [created, added]:
        plan = reopened.playback_plan(saved["arrangement_id"])
        assert plan["instrument"]["id"] == saved["instrument"]["id"]
        assert [n["pitch"] for n in plan["notes"]] == [48, 52]
        assert [n.pitch for n in read_midi(Path(saved["output"])).notes] == [
            48,
            52,
        ]
    with sqlite3.connect(directory / "library.sqlite3") as connection:
        original = json.loads(connection.execute("SELECT source_notes FROM songs").fetchone()[0])
    assert [n["pitch"] for n in original] == [24, 28]


def test_duplicate_instrument_is_rejected_without_extra_files(tmp_path):
    library = SongLibrary(tmp_path / "library")
    created = library.import_song(source_file(tmp_path), "piano")
    before = list((library.directory / "arrangements").iterdir())
    with pytest.raises(ValueError, match="already has"):
        library.add_arrangement(created["song_id"], "piano")
    assert list((library.directory / "arrangements").iterdir()) == before
    assert len(library.songs()[0]["arrangements"]) == 1


def test_export_failure_rolls_back_library_entry(tmp_path, monkeypatch):
    library = SongLibrary(tmp_path / "library")
    source = source_file(tmp_path)

    def fail_write(*args):
        raise OSError("Disk full")

    monkeypatch.setattr("bardmidi.library.write_midi", fail_write)
    with pytest.raises(OSError, match="Disk full"):
        library.import_song(source, "harp")
    assert library.songs() == []


def test_library_cli_round_trip_and_missing_arrangement(tmp_path, capsys):
    directory = str(tmp_path / "library")
    prefix = ["library", "--directory", directory]
    assert (
        main(
            [
                *prefix,
                "import",
                str(source_file(tmp_path)),
                "--instrument",
                "harp",
                "--title",
                "Test",
            ]
        )
        == 0
    )
    imported = json.loads(capsys.readouterr().out)
    assert main([*prefix, "arrange", imported["song_id"], "--instrument", "violin"]) == 0
    added = json.loads(capsys.readouterr().out)
    assert main([*prefix, "plan", added["arrangement_id"]]) == 0
    plan = json.loads(capsys.readouterr().out)
    assert plan["schema_version"] == 1
    assert plan["instrument"]["id"] == "violin"
    assert plan["notes"][0] == {"pitch": 48, "start": 0.0, "end": 0.49, "velocity": 96}
    assert main([*prefix, "list"]) == 0
    assert len(json.loads(capsys.readouterr().out)["songs"][0]["arrangements"]) == 2
    assert main([*prefix, "plan", "missing"]) == 2
    assert json.loads(capsys.readouterr().out)["status"] == "error"


def test_future_library_version_is_not_overwritten(tmp_path):
    directory = tmp_path / "library"
    directory.mkdir()
    with sqlite3.connect(directory / "library.sqlite3") as connection:
        connection.execute("PRAGMA user_version = 999")
    with pytest.raises(ValueError, match="Unsupported song library version"):
        SongLibrary(directory).songs()
    with sqlite3.connect(directory / "library.sqlite3") as connection:
        assert connection.execute("PRAGMA user_version").fetchone()[0] == 999


def test_artist_duration_and_ensemble_exports_survive_reopening(tmp_path):
    source = source_file(tmp_path)
    midi = mido.MidiFile(source)
    midi.tracks[0].append(mido.MetaMessage("end_of_track", time=960))
    midi.save(source)
    directory = tmp_path / "library"
    created = SongLibrary(directory).import_song(source, "harp", artist="Original artist")
    library = SongLibrary(directory)
    library.set_artist(created["song_id"], "Updated artist")
    plan = library.playback_plan(created["arrangement_id"])
    assert plan["artist"] == "Updated artist"
    assert plan["duration_seconds"] == 2
    assert library.songs()[0]["arrangements"][0]["duration_seconds"] == 2
    assert mido.MidiFile(created["output"]).length == pytest.approx(2)
    source.unlink()
    parts = library.export_parts(created["song_id"], ["flute"], tmp_path / "exports")
    assert len(parts["outputs"]) == 1
    assert mido.MidiFile(parts["outputs"][0]).length == pytest.approx(2)


def test_v1_library_migrates_without_losing_existing_songs(tmp_path):
    directory = tmp_path / "legacy"
    directory.mkdir()
    with sqlite3.connect(directory / "library.sqlite3") as connection:
        connection.executescript("""
            CREATE TABLE songs(id TEXT PRIMARY KEY, title TEXT NOT NULL,
                source_notes TEXT NOT NULL, warnings TEXT NOT NULL);
            CREATE TABLE arrangements(id TEXT PRIMARY KEY, song_id TEXT REFERENCES songs(id),
                instrument_id TEXT, notes TEXT, warnings TEXT, UNIQUE(song_id, instrument_id));
            INSERT INTO songs VALUES ('old', 'Legacy', '[]', '[]');
            PRAGMA user_version = 1;
        """)
    assert SongLibrary(directory).songs() == [
        {"id": "old", "title": "Legacy", "artist": "", "arrangements": []}
    ]
    assert SongLibrary(directory).songs()[0]["title"] == "Legacy"
