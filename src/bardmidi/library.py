import json
import sqlite3
from dataclasses import asdict
from pathlib import Path
from uuid import uuid4

from bardmidi.arrange import Note, arrange, ensemble_parts
from bardmidi.exporter import write_midi
from bardmidi.importers import read_song
from bardmidi.instruments import get_instrument


class SongLibrary:
    def __init__(self, directory: Path):
        self.directory = directory.resolve()

    def _connect(self) -> sqlite3.Connection:
        self.directory.mkdir(parents=True, exist_ok=True)
        connection = sqlite3.connect(self.directory / "library.sqlite3", timeout=10)
        connection.row_factory = sqlite3.Row
        try:
            connection.execute("PRAGMA foreign_keys = ON")
            version = connection.execute("PRAGMA user_version").fetchone()[0]
            if version not in {0, 1, 2}:
                raise ValueError(f"Unsupported song library version: {version}")
            connection.executescript(
                """
                CREATE TABLE IF NOT EXISTS songs (
                    id TEXT PRIMARY KEY,
                    title TEXT NOT NULL,
                    source_notes TEXT NOT NULL,
                    warnings TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS arrangements (
                    id TEXT PRIMARY KEY,
                    song_id TEXT NOT NULL REFERENCES songs(id),
                    instrument_id TEXT NOT NULL,
                    notes TEXT NOT NULL,
                    warnings TEXT NOT NULL,
                    UNIQUE(song_id, instrument_id)
                );
                """
            )
            if version < 2:
                with connection:
                    connection.execute("BEGIN IMMEDIATE")
                    if connection.execute("PRAGMA user_version").fetchone()[0] < 2:
                        connection.execute(
                            "ALTER TABLE songs ADD COLUMN artist TEXT NOT NULL DEFAULT ''"
                        )
                        connection.execute(
                            "ALTER TABLE songs ADD COLUMN duration_seconds REAL NOT NULL DEFAULT 0"
                        )
                        connection.execute(
                            "ALTER TABLE arrangements ADD COLUMN duration_seconds "
                            "REAL NOT NULL DEFAULT 0"
                        )
                        connection.execute("PRAGMA user_version = 2")
        except (sqlite3.Error, ValueError):
            connection.close()
            raise
        return connection

    def _arrangement_info(self, row: sqlite3.Row) -> dict:
        notes = json.loads(row["notes"])
        if not notes:
            raise ValueError("A saved arrangement contains no notes.")
        return {
            "id": row["id"],
            "instrument": get_instrument(row["instrument_id"]).to_dict(),
            "midi_path": str(self.directory / "arrangements" / f"{row['id']}.mid"),
            "note_count": len(notes),
            "duration_seconds": max(row["duration_seconds"], notes[-1]["end"]),
        }

    def songs(self) -> list[dict]:
        connection = self._connect()
        try:
            with connection:
                songs = connection.execute(
                    "SELECT id, title, artist FROM songs ORDER BY title COLLATE NOCASE, id"
                ).fetchall()
                return [
                    {
                        "id": song["id"],
                        "title": song["title"],
                        "artist": song["artist"],
                        "arrangements": [
                            self._arrangement_info(row)
                            for row in connection.execute(
                                "SELECT * FROM arrangements WHERE song_id = ? "
                                "ORDER BY instrument_id",
                                (song["id"],),
                            )
                        ],
                    }
                    for song in songs
                ]
        finally:
            connection.close()

    def import_song(
        self,
        path: Path,
        instrument_id: str,
        title: str | None = None,
        track: int | None = None,
        artist: str = "",
        audio_mode: str = "solo",
        full: bool = False,
    ) -> dict:
        get_instrument(instrument_id)
        title = (path.stem if title is None else title).strip()
        if not title:
            raise ValueError("Song title cannot be empty.")
        source = read_song(path, track, audio_mode)
        song_id = str(uuid4())
        return self._save(
            song_id, instrument_id, source.notes, list(source.warnings), new_title=title,
            artist=artist.strip(), duration=source.duration_seconds, full=full,
        )

    def add_arrangement(self, song_id: str, instrument_id: str, full: bool = False) -> dict:
        get_instrument(instrument_id)
        connection = self._connect()
        try:
            song = connection.execute("SELECT * FROM songs WHERE id = ?", (song_id,)).fetchone()
            if song is None:
                raise ValueError("Song not found in the library.")
            notes = [Note(**note) for note in json.loads(song["source_notes"])]
            warnings = json.loads(song["warnings"])
            duration = song["duration_seconds"]
        finally:
            connection.close()
        return self._save(song_id, instrument_id, notes, warnings, duration=duration, full=full)

    def set_artist(self, song_id: str, artist: str) -> dict:
        connection = self._connect()
        try:
            with connection:
                if connection.execute(
                    "UPDATE songs SET artist = ? WHERE id = ?", (artist.strip(), song_id)
                ).rowcount != 1:
                    raise ValueError("Song not found in the library.")
        finally:
            connection.close()
        return {"song_id": song_id, "artist": artist.strip()}

    def export_parts(self, song_id: str, instrument_ids: list[str], output: Path) -> dict:
        instruments = [get_instrument(value) for value in instrument_ids]
        if not instruments:
            raise ValueError("Choose at least one instrument for ensemble export.")
        connection = self._connect()
        try:
            row = connection.execute("SELECT * FROM songs WHERE id = ?", (song_id,)).fetchone()
            if row is None:
                raise ValueError("Song not found in the library.")
            notes = [Note(**note) for note in json.loads(row["source_notes"])]
        finally:
            connection.close()
        parts = ensemble_parts(notes)
        output = output.resolve() / f"ensemble-{uuid4()}"
        outputs = []
        try:
            for index, part in enumerate(parts):
                instrument = instruments[index % len(instruments)]
                path = output / f"part-{index + 1}-{instrument.id}.mid"
                write_midi(path, arrange(part, duration=row["duration_seconds"]), instrument)
                outputs.append(str(path))
        except (OSError, ValueError):
            for saved in outputs:
                Path(saved).unlink(missing_ok=True)
            raise
        return {
            "outputs": outputs,
            "warnings": ["Parts are timing-compatible MIDI exports, "
                         "not synchronized game playback. "
                         "Assign each part to a separate Bard. Audio parts are estimates, "
                         "not identified original instruments."],
        }

    def _save(
        self,
        song_id: str,
        instrument_id: str,
        source_notes: list[Note],
        warnings: list[str],
        new_title: str | None = None,
        artist: str = "",
        duration: float = 0.0,
        full: bool = False,
    ) -> dict:
        instrument = get_instrument(instrument_id)
        arrangement = arrange(source_notes, full=full, duration=duration)
        source_warnings = warnings
        warnings = [
            *warnings,
            "Arrangement is monophonic with fixed dynamics and octave-adjusted pitches.",
        ]
        if arrangement.dropped_notes:
            warnings.append(
                f"Removed {arrangement.dropped_notes} short, dense or simultaneous notes."
            )
        arrangement_id = str(uuid4())
        output = self.directory / "arrangements" / f"{arrangement_id}.mid"
        connection = self._connect()
        committed = False
        try:
            with connection:
                if new_title is not None:
                    connection.execute(
                        "INSERT INTO songs "
                        "(id, title, source_notes, warnings, artist, duration_seconds) "
                        "VALUES (?, ?, ?, ?, ?, ?)",
                        (
                            song_id,
                            new_title,
                            json.dumps([asdict(note) for note in source_notes], allow_nan=False),
                            json.dumps(source_warnings),
                            artist,
                            arrangement.duration_seconds,
                        ),
                    )
                if connection.execute(
                    "SELECT 1 FROM arrangements WHERE song_id = ? AND instrument_id = ?",
                    (song_id, instrument_id),
                ).fetchone():
                    raise ValueError("This song already has an arrangement for that instrument.")
                connection.execute(
                    "INSERT INTO arrangements "
                    "(id, song_id, instrument_id, notes, warnings, duration_seconds) "
                    "VALUES (?, ?, ?, ?, ?, ?)",
                    (
                        arrangement_id,
                        song_id,
                        instrument_id,
                        json.dumps([asdict(note) for note in arrangement.notes], allow_nan=False),
                        json.dumps(warnings),
                        arrangement.duration_seconds,
                    ),
                )
                write_midi(output, arrangement, instrument)
            committed = True
        finally:
            connection.close()
            if not committed:
                output.unlink(missing_ok=True)
        return {
            "song_id": song_id,
            "arrangement_id": arrangement_id,
            "instrument": instrument.to_dict(),
            "output": str(output),
            "warnings": warnings,
        }

    def playback_plan(self, arrangement_id: str) -> dict:
        connection = self._connect()
        try:
            row = connection.execute(
                "SELECT arrangements.*, songs.title, songs.artist FROM arrangements "
                "JOIN songs ON songs.id = arrangements.song_id WHERE arrangements.id = ?",
                (arrangement_id,),
            ).fetchone()
            if row is None:
                raise ValueError("Arrangement not found in the library.")
            notes = [Note(**note) for note in json.loads(row["notes"])]
            if not notes:
                raise ValueError("A saved arrangement contains no notes.")
            return {
                "arrangement_id": row["id"],
                "song_id": row["song_id"],
                "title": row["title"],
                "artist": row["artist"],
                "duration_seconds": max(row["duration_seconds"], notes[-1].end),
                "instrument": get_instrument(row["instrument_id"]).to_dict(),
                "notes": [asdict(note) for note in notes],
                "warnings": json.loads(row["warnings"]),
            }
        finally:
            connection.close()
