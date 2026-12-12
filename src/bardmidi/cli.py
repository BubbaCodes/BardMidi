import argparse
import json
import sqlite3
import sys
from pathlib import Path

from bardmidi import __version__
from bardmidi.arrange import (
    MAX_PITCH,
    MIN_DURATION,
    MIN_ONSET_INTERVAL,
    MIN_PITCH,
    RELEASE_GAP,
    arrange,
)
from bardmidi.exporter import write_midi
from bardmidi.importers import read_song
from bardmidi.instruments import INSTRUMENTS, get_instrument
from bardmidi.library import SongLibrary


class CliError(ValueError):
    pass


class Parser(argparse.ArgumentParser):
    def error(self, message: str) -> None:
        raise CliError(message)


def make_parser() -> argparse.ArgumentParser:
    parser = Parser(description="Convert a local song into a single-Bard MIDI arrangement.")
    parser.add_argument("--version", action="version", version=__version__)
    commands = parser.add_subparsers(dest="command", required=True, parser_class=Parser)
    commands.add_parser("instruments", help="List supported game instruments as JSON.")
    convert = commands.add_parser("convert", help="Convert an audio or MIDI file.")
    convert.add_argument("input", type=Path)
    convert.add_argument("--output", type=Path, required=True)
    convert.add_argument("--instrument", required=True, help="ID from 'bardmidi instruments'.")
    convert.add_argument("--track", type=int, help="Select one zero-based MIDI track.")
    convert.add_argument("--audio-mode", choices=["solo", "mixed"], default="solo")
    convert.add_argument(
        "--full", action="store_true", help="Resume underlying parts in melody gaps."
    )
    library = commands.add_parser("library", help="Manage saved songs and instrument arrangements.")
    library.add_argument("--directory", type=Path, required=True, help="Persistent library folder.")
    library_commands = library.add_subparsers(
        dest="library_command", required=True, parser_class=Parser
    )
    library_commands.add_parser("list")
    add = library_commands.add_parser("import")
    add.add_argument("input", type=Path)
    add.add_argument("--title")
    add.add_argument("--instrument", required=True)
    add.add_argument("--track", type=int)
    add.add_argument("--artist", default="")
    add.add_argument("--audio-mode", choices=["solo", "mixed"], default="solo")
    add.add_argument("--full", action="store_true")
    arrangement = library_commands.add_parser("arrange")
    arrangement.add_argument("song_id")
    arrangement.add_argument("--instrument", required=True)
    arrangement.add_argument("--full", action="store_true")
    artist = library_commands.add_parser("artist")
    artist.add_argument("song_id")
    artist.add_argument("artist")
    parts = library_commands.add_parser("export-parts")
    parts.add_argument("song_id")
    parts.add_argument("--instruments", nargs="+", required=True)
    parts.add_argument("--output", type=Path, required=True)
    plan = library_commands.add_parser("plan")
    plan.add_argument("arrangement_id")
    return parser


def main(argv: list[str] | None = None) -> int:
    try:
        args = make_parser().parse_args(argv)
        if args.command == "instruments":
            result = {
                "schema_version": 1,
                "status": "ok",
                "instruments": [instrument.to_dict() for instrument in INSTRUMENTS],
            }
        elif args.command == "library":
            library = SongLibrary(args.directory)
            match args.library_command:
                case "list":
                    payload = {"songs": library.songs()}
                case "import":
                    payload = library.import_song(
                        args.input.resolve(), args.instrument, args.title, args.track,
                        args.artist, args.audio_mode, args.full,
                    )
                case "arrange":
                    payload = library.add_arrangement(args.song_id, args.instrument, args.full)
                case "artist":
                    payload = library.set_artist(args.song_id, args.artist)
                case "export-parts":
                    payload = library.export_parts(args.song_id, args.instruments, args.output)
                case "plan":
                    payload = library.playback_plan(args.arrangement_id)
                case _:
                    raise CliError("Unsupported library command.")
            result = {"schema_version": 1, "status": "ok", **payload}
        else:
            source = args.input.resolve()
            output = args.output.resolve()
            if output.suffix.lower() not in {".mid", ".midi"}:
                raise CliError("Output must have a .mid or .midi extension.")
            if source == output or (
                source.exists() and output.exists() and source.samefile(output)
            ):
                raise CliError("Input and output must be different files.")
            instrument = get_instrument(args.instrument)
            song = read_song(source, args.track, args.audio_mode)
            arrangement = arrange(song.notes, full=args.full, duration=song.duration_seconds)
            write_midi(output, arrangement, instrument)
            warnings = list(song.warnings)
            warnings.append(
                "General MIDI timbres are preview approximations, not FFXIV instrument samples."
            )
            if arrangement.dropped_notes:
                warnings.append("Short, simultaneous or overly dense notes were removed.")
            if arrangement.octave_shift or arrangement.folded_notes:
                warnings.append("Pitches were moved by octaves to fit the Bard keyboard.")
            result = {
                "schema_version": 1,
                "status": "ok",
                "output": str(output),
                "instrument": instrument.to_dict(),
                "profile": {
                    "id": "ffxiv-single-bard-v1",
                    "min_pitch": MIN_PITCH,
                    "max_pitch": MAX_PITCH,
                    "max_polyphony": 1,
                    "min_note_duration_seconds": MIN_DURATION,
                    "min_onset_interval_seconds": MIN_ONSET_INTERVAL,
                    "release_gap_seconds": RELEASE_GAP,
                },
                "statistics": {
                    "source_notes": arrangement.source_notes,
                    "output_notes": len(arrangement.notes),
                    "dropped_notes": arrangement.dropped_notes,
                    "octave_shift": arrangement.octave_shift,
                    "folded_notes": arrangement.folded_notes,
                    "duration_seconds": arrangement.duration_seconds,
                },
                "warnings": warnings,
            }
    except (ValueError, OSError, EOFError, KeyError, sqlite3.Error) as error:
        print(
            json.dumps(
                {
                    "schema_version": 1,
                    "status": "error",
                    "error": {"code": "conversion_failed", "message": str(error)},
                }
            )
        )
        print(f"bardmidi: {error}", file=sys.stderr)
        return 2
    print(json.dumps(result))
    return 0
