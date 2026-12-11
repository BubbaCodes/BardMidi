import json
import sqlite3
from dataclasses import asdict
from pathlib import Path
from uuid import uuid4

from bardmidi.arrange import Note, arrange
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
            if version not in {0, 1}:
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
                PRAGMA user_version = 1;
                """
            )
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
            "duration_seconds": notes[-1]["end"],
        }

    def songs(self) -> list[dict]:
        connection = self._connect()
        try:
            with connection:
                songs = connection.execute(
                    "SELECT id, title FROM songs ORDER BY title COLLATE NOCASE, id"
                ).fetchall()
                return [
                    {
                        "id": song["id"],
                        "title": song["title"],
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
    ) -> dict:
        get_instrument(instrument_id)
        title = (path.stem if title is None else title).strip()
        if not title:
            raise ValueError("Song title cannot be empty.")
        source = read_song(path, track)
        song_id = str(uuid4())
        return self._save(
            song_id, instrument_id, source.notes, list(source.warnings), new_title=title
        )

    def add_arrangement(self, song_id: str, instrument_id: str) -> dict:
        get_instrument(instrument_id)
        connection = self._connect()
        try:
            song = connection.execute("SELECT * FROM songs WHERE id = ?", (song_id,)).fetchone()
            if song is None:
                raise ValueError("Song not found in the library.")
            notes = [Note(**note) for note in json.loads(song["source_notes"])]
            warnings = json.loads(song["warnings"])
        finally:
            connection.close()
        return self._save(song_id, instrument_id, notes, warnings)

    def _save(
        self,
        song_id: str,
        instrument_id: str,
        source_notes: list[Note],
        warnings: list[str],
        new_title: str | None = None,
    ) -> dict:
        instrument = get_instrument(instrument_id)
        arrangement = arrange(source_notes)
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
                        "INSERT INTO songs VALUES (?, ?, ?, ?)",
                        (
                            song_id,
                            new_title,
                            json.dumps([asdict(note) for note in source_notes], allow_nan=False),
                            json.dumps(source_warnings),
                        ),
                    )
                if connection.execute(
                    "SELECT 1 FROM arrangements WHERE song_id = ? AND instrument_id = ?",
                    (song_id, instrument_id),
                ).fetchone():
                    raise ValueError("This song already has an arrangement for that instrument.")
                connection.execute(
                    "INSERT INTO arrangements VALUES (?, ?, ?, ?, ?)",
                    (
                        arrangement_id,
                        song_id,
                        instrument_id,
                        json.dumps([asdict(note) for note in arrangement.notes], allow_nan=False),
                        json.dumps(warnings),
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
                "SELECT arrangements.*, songs.title FROM arrangements "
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
                "instrument": get_instrument(row["instrument_id"]).to_dict(),
                "notes": [asdict(note) for note in notes],
                "warnings": json.loads(row["warnings"]),
            }
        finally:
            connection.close()
