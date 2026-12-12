# BardMidi

A local Python song-to-MIDI converter with a standalone C#/.NET Dalamud player
prototype. It does not depend on another music plugin or modify DPSCheckBuddy.

## What works

- Read MIDI, WAV, FLAC, OGG and MP3 files; select one of the 28 Bard sounds.
- Convert to one monophonic part in MIDI notes **48-84 inclusive (C3-C6 using
  middle C = C4)**, preserving the input timeline and tempo changes in seconds.
- Move pitches by octaves, prefer the highest note at simultaneous onsets, drop
  overly dense notes, and interrupt held notes at later accepted onsets.
- Write standard type-0 MIDI with an instrument track name, stable instrument ID
  text event, approximate General MIDI preview program, and fixed velocity.
- Keep a persistent song library with multiple named-instrument arrangements.
- Browse songs and arrangements in a Dalamud window; press **Play Song** to start.
- Check Bard eligibility, request the selected instrument, wait for confirmation,
  and schedule note playback on the game's framework thread.
- Return versioned JSON to the plugin; all processing stays on your machine.
- Improve solo pitch continuity, suppress silence artifacts, and offer approximate
  mixed-audio polyphonic extraction. Preserve the full source duration in MIDI
  and playback, including trailing rests.
- Optionally resume underlying voices in single-instrument melody gaps, or export
  separate playable ensemble MIDI parts. A single Bard still cannot play chords.
- Save named playlists with ordered song/arrangement selections and creation times.
  Filter by name, local creation date/time and instrument arrangement.
- Pause/resume playlists, view elapsed/estimated total/remaining time, and optionally
  announce song/artist and a farewell before the last song in `/say`.

**Release:** the custom feed installs the 0.3.1 prerelease, with the unchanged
0.3.0 conversion engine. After updating the
plugin, click **Download All Dependencies** to upgrade the private conversion
engine, and reimport original audio to use the improved transcription.

**UI update:** BardMidi opens when a logged-in Bard
equips or switches a Performance instrument. Closing it keeps it closed until
the instrument changes again; no song starts automatically. Other jobs and
putting away the instrument do not open the window.

The window defaults to a light lavender theme with a **Dark theme** toggle and
**Window opacity** slider (65-100%, default 94%). Both settings persist across
reloads. Text and controls remain opaque. Action buttons use pink, teal, violet,
gold and red; library/playlist tabs have distinct colors and active tabs/selected
rows use a contrasting gold highlight. Scaled padding, rounded controls and
indented settings/import sections leave breathing room around content. Styles
are scoped to BardMidi and do not change other Dalamud windows.

An original pink harp with gold musical notes appears in the window header.
The 512px `icon.png` is included in the plugin ZIP for local window rendering,
and its manifest/custom-feed `IconUrl` supplies the Dalamud plugin-list icon
for custom-repository installs. The theme and automatic-open behavior need in-game visual
validation.

**Status:** Python conversion, persistence, the playback state machine, and
C#-to-Python integration are tested. The plugin builds against Dalamud API 15.
**The native game adapter has not been validated in-game.** A successful build
does not verify instrument actions or keyboard callbacks against a running client.

Solo audio transcription uses librosa pYIN, a **monophonic pitch estimator** with
brief-dropout repair and energy-qualified onset detection. Mixed mode uses harmonic
spectral peaks, not an AI stem separator or accurate full-band transcriber.
Sparse detection is explicitly warned about; preserving duration does not invent
missing notes. Solo melodies work best. Mixed songs and
vocals can produce poor results; isolated percussion may produce no usable notes.
An existing MIDI melody track is more reliable. MP3 support depends on libsndfile's
installed codecs; use PCM WAV or FLAC if decoding fails. First audio conversion may
take longer while numerical routines compile. Long recordings can use significant
CPU and memory.

## Install through Dalamud

1. Enter `/xlsettings`, open **Experimental**, and add this URL under
   **Custom Plugin Repositories**:

   ```text
   https://raw.githubusercontent.com/BubbaCodes/BardMidi/main/repo.json
   ```

2. Enable the repository and save. Enter `/xlplugins`, search for **BardMidi**,
   and install it. If the list was already open, refresh or reopen it.
3. Enter `/bardmidi` to open the song library.
4. Click **Download All Dependencies** in BardMidi. Wait for the checkmark
   confirming Python, the MIDI engine and audio packages are verified.

The custom feed installs the plugin; **Download All Dependencies** then installs
the conversion environment. No existing system Python or administrator access is
required on 64-bit Windows. An internet connection and disk space for Python and
the audio packages (several hundred MB) are required.
This remains a prototype/prerelease with unverified native game playback.
It is a third-party custom repository, not the official Dalamud plugin listing.
The installed Dalamud version must support **API 15**.

The feed pins its download links to a specific release asset because GitHub's
`releases/latest` endpoint excludes prereleases. When publishing a new plugin
version, update the feed's assembly version and all three download links to match
the new packaged manifest and release asset.

### Dependency setup behavior

The setup button downloads a pinned, SHA-256-verified `uv` bootstrap from
Astral's GitHub releases and uses it to install an isolated Python 3.12 runtime,
the BardMidi engine and its audio dependencies. The 0.3.0 plugin
embeds its matching **0.3.0 engine wheel**, so setup upgrades an existing private
0.2.0 engine instead of downloading the old release. Trust the plugin package
source: the bundled wheel has the same trust boundary as the plugin DLL.
The published 0.2.1 plugin still downloads its SHA-256-pinned 0.2.0 engine.
Python/packages are stored under the plugin configuration directory's
`dependencies\` folder. System PATH, the Windows Python registry and other
Python environments are not modified.

The checkmark is based on actually importing the engine, MIDI/audio packages and
pYIN entry point, not just downloading files. It is rechecked when loading the
library or saving an engine path, and cleared if the Python path is edited.
**Stop / Cancel** cancels setup; a failed or incomplete setup shows an error and
does not display the checkmark. The button can be retried after fixing an error.
Downloads come from GitHub/Python package indexes; songs are never uploaded.

For an existing environment, enter its full Python executable path under
**Engine settings** and **Save settings and refresh**. Automatic setup always
uses its own isolated environment, not the manually configured one.

## Manual/development setup (Windows PowerShell, Python 3.12+)

```powershell
python -m venv .venv
.\.venv\Scripts\python.exe -m pip install -e ".[audio,dev]"
.\.venv\Scripts\bardmidi.exe instruments
.\.venv\Scripts\bardmidi.exe convert "C:\Music\solo.wav" --instrument harp --output ".\output\solo.mid"
.\.venv\Scripts\bardmidi.exe convert "C:\Music\song.mid" --track 1 --instrument flute --output ".\output\flute.mid"
.\.venv\Scripts\bardmidi.exe convert "C:\Music\mix.wav" --audio-mode mixed --full --instrument harp --output ".\output\mix.mid"
.\.venv\Scripts\python.exe -m pytest
.\.venv\Scripts\python.exe -m ruff check .
```

For MIDI-only installs, use `pip install -e .` without the audio extra.
`--track` is a zero-based MIDI file track index, not a channel or program number.
Without it, all pitched tracks are combined. General MIDI channel 10 percussion
is excluded. MIDI sustain, expression, pitch bends and dynamics are not reproduced.
Type-2 and SMPTE-timed MIDI files are rejected.

The converter creates output directories and **replaces an existing output file**
atomically after successful conversion. It refuses to overwrite the input itself.
Retain your originals: conversion intentionally loses harmony and expressiveness.

## Bard profile

The `ffxiv-single-bard-v1` profile uses a conservative **100 ms minimum onset
spacing (10 notes/second)**, **50 ms minimum note duration**, and **10 ms release
gap** before the next note. These are engineering defaults, not measured universal
game limits. Actual playback depends on frame rate, latency, instrument envelopes
and the playback implementation. This has **not been validated in-game**.
No chords, ensemble splitting or arpeggiation are implemented.
Electric Guitar: Power Chords is a game
timbre, not permission to emit overlapping MIDI notes.

All sounds share the same logical keyboard range. The GM programs are only rough
previews, especially the five guitar sounds and percussion; they do not encode
Dalamud action IDs or make another MIDI player choose an FFXIV instrument.

Catalog and keyboard reference:
[Performance Actions](https://ffxiv.consolegameswiki.com/wiki/Performance_Actions).
Guitar preset reference:
[official FFXIV blog](https://na.finalfantasyxiv.com/blog/003175.html).

## Song library

The library stores original **transcribed notes**, titles, arrangement notes and
warnings in `library.sqlite3`, plus exported MIDI files in `arrangements\`.
Adding another instrument uses the saved source notes, not an already reduced MIDI
or the original audio, so the input file may be moved after import. It does not
keep a copy of the recording. Back up the entire library directory together.
One arrangement per instrument per song is allowed; duplicate additions report an
error rather than replacing an existing arrangement.

All current instruments use the same keyboard/profile constraints. New instrument
arrangements change the assigned sound and MIDI preview program; they do not
currently invent new orchestration or instrument-specific musical voicings.

```powershell
.\.venv\Scripts\bardmidi.exe library --directory ".\library" import "C:\Music\solo.wav" --title "My melody" --instrument harp
.\.venv\Scripts\bardmidi.exe library --directory ".\library" list
.\.venv\Scripts\bardmidi.exe library --directory ".\library" arrange SONG_ID --instrument flute
.\.venv\Scripts\bardmidi.exe library --directory ".\library" plan ARRANGEMENT_ID
```

`list` returns `songs`, each with `id`, `title`, `artist`, and `arrangements`. Each arrangement
has `id`, `instrument`, `midi_path`, `note_count`, and `duration_seconds`.
`import` and `arrange` return `song_id`, `arrangement_id`, `instrument`, `output`
and `warnings`. `plan` returns `song_id`, `arrangement_id`, `title`, `artist`,
`duration_seconds`, `instrument`,
`notes` (`pitch`, `start`, `end`, `velocity`, times in seconds), and `warnings`.
All responses include the same `schema_version` and `status` envelope below.
The plugin consumes the persisted note plan; it does not need a third-party MIDI
player, MIDI loopback device, or OS keyboard injection.

Import accepts `--artist`, `--audio-mode solo|mixed`, and `--full`. Arranging accepts
`--full`; it reduces overlapping voices to one line, resuming an underlying note
when an interrupting note ends. It cannot preserve all simultaneous parts.
Existing arrangements are not silently regenerated: reimport the original song
to use improved audio transcription, or add a new instrument arrangement for
the existing stored source notes.

`library ... artist SONG_ID "Artist name"` edits artist metadata. Artist names
are user-supplied; the converter does not infer authorship from audio.
`library ... export-parts SONG_ID --instruments harp flute --output ".\ensemble"`
exports independently playable MIDI voices into a unique subdirectory, cycling
through the selected instruments. Import each output to play a single part.
These are not identified original instrumental stems or synchronized multiplayer
playback. Full chords require separate Bards; accurate multitrack MIDI is preferable.
The SQLite version-2 migration retains existing songs and arrangements.

## Dalamud player prototype

### Build and load for development

Install the engine into its virtual environment as shown above and install the
Dalamud development assemblies. From the project root:

```powershell
.\.venv\Scripts\python.exe -m pip wheel . --no-deps --wheel-dir .\dist
dotnet build .\plugin\BardMidi.csproj -c Release
dotnet test .\plugin.Tests\BardMidi.Tests.csproj
```

The .NET tests include a real Python-engine round trip. They use
`.venv\Scripts\python.exe` by default; set `BARDMIDI_TEST_PYTHON` to an absolute
Python executable path to override this.

Add the full path to `plugin\bin\Release\BardMidi.dll` under Dalamud's
**Dev Plugin Locations**, load the plugin, then enter `/bardmidi`.
This is an alternative to the custom-repository install above, for local development.
Do not load both a dev copy and the installed copy of BardMidi at the same time.

### Use

1. Click **Download All Dependencies** and wait for its verification checkmark,
   or configure an existing Python engine under **Engine settings**.
   Local development builds attempt to discover the project's `.venv` automatically.
2. Click **Upload Song** to open the native Windows file picker. Select a MIDI,
   WAV, FLAC, OGG or MP3 file; **Import a song** opens with the selected path and
   filename-derived title. Choose a **Target instrument**, adjust the optional
   title/MIDI track if needed, then press **Import and arrange** to convert and
   save it. A new selection resets the previous track selection. Cancelling the
   picker leaves the previous import fields unchanged. Manual path entry remains
   available. "Upload" means choosing a local file, not sending it to a server.
3. Select a song in the table. The other column lists all its available instrument
   arrangements. Choose its **Song arrangement** for playback.
4. To add another sound, choose a **Target instrument** and press
   **Add arrangement to selected song**. The first arrangement is retained.
5. Switch your character to **Bard** yourself and unlock Performance. In the
   keyboard's gear settings > **Keyboard Controls**, enable
   **Assign all notes to keyboard** (three octaves, not compact mode).
6. Press **Play Song**. Selecting a table row alone never starts playback.
   The plugin puts away the old Performance instrument if necessary, requests the
   selected arrangement's instrument, and waits for the character's instrument
   state and keyboard to be ready before starting the song clock. A matching
   instrument is not re-equipped. No weapon, tool, gearset, or job is changed.
7. **Stop / Cancel** releases BardMidi's held note or cancels an engine operation.

The in-game library lives in the plugin configuration directory under `songs\`.
To use the CLI with the same library, pass that full folder as `--directory`.
Importing is available on other jobs; only in-game playback requires Bard.
Audio transcription runs out of process, never on the game UI/framework thread.
Songs do not auto-repeat or resume after interruption.

### Playlists

Open **Playlist**, click **New playlist**, enter a name and **Create playlist**.
Add saved song/instrument arrangements with the dropdown (or add the current
library selection). Duplicate songs are allowed. **Remove** and **Move up**
edit playback order; changes and chosen names are saved immediately in plugin
configuration, separate from the Python song library. Multiple named playlists
survive reloads; creation timestamps are retained on rename.

Filter by playlist name, instrument arrangement, and optional local creation bounds
in `yyyy-MM-dd HH:mm` format. An instrument filter matches playlists containing
at least one entry for that instrument. A missing arrangement is shown explicitly
and blocks playback. Editing the active playlist is disabled, including while paused.

**Play playlist** validates every plan before starting, then switches instruments
between songs as necessary. **Pause playlist** releases the held note and freezes
the clock; **Resume playlist** continues from the same score position, reattacking
a held note. It does not restart the song. Safety interruptions stop the whole
playlist and never automatically resume it. **Stop playlist / Cancel** also
cancels pending loading.

Elapsed time includes setup/chat delays and excludes pauses. Total and remaining
time include estimated setup and chat gaps; game instrument-switch latency is
variable, so these are estimates, not exact wall-clock promises.

Automatic `/say` is enabled by default and can be disabled before playing.
Each song is announced as `Now playing: Title - Artist` (`Unknown artist` if empty).
Before the final song (also for a one-song playlist), it sends:
`This will be my last song. Thank you everyone for taking the time to listen.
May the Twelve be with you.`
The farewell and final title are separate announcements, at least five seconds
apart. The spacing limit persists across stop/start; metadata is sanitized and
UTF-8-length-limited to a single `/say` command. No chat is sent while paused or
after stopping. Native `/say` delivery and playlist transitions need live validation.

### How other transcription projects do it

- [Spotify Basic Pitch](https://github.com/spotify/basic-pitch) estimates multiple
  pitches with a trained model and onset/frame/contour outputs. Its documentation
  says it works best on one instrument at a time. Its current packaged TensorFlow
  dependencies are not directly compatible with our Python 3.12 runtime; it is
  not installed here. A future isolated worker or ONNX integration could return
  the same `Note` events to our arranger without changing Dalamud playback.
- [Magenta Onsets and Frames](https://magenta.withgoogle.com/onsets-frames)
  separately models onsets and active frames for polyphonic **solo piano**.
  It is not a general mixed-song source separator.
- The compatible improvement here keeps librosa and our existing out-of-process
  JSON boundary. Mixed mode is a heuristic, not equivalent to either trained
  model. Preparing isolated stems or using authored multitrack MIDI remains the
  more reliable path to full-song/ensemble arrangements.

Playback stops on job changes, logout, zone changes, combat, mounting, death,
PvP/cutscenes, manual instrument changes or closing Performance. Instrument setup
has a five-second timeout; engine operations have a ten-minute timeout. Errors are
shown in the window and unexpected errors are logged to `/xllog`. Warnings remain
visible under **Arrangement warnings**. If the framework falls behind the score,
playback stops instead of bursting missed notes. Note release and onset spacing
are also limited against the actual frame clock.

### Native adapter limitations / live verification

The adapter uses the installed FFXIVClientStructs types for Performance hotbar
actions, the character's Performance instrument state, and expanded-keyboard
callbacks. It resolves instrument names from the English `Perform` game sheet,
not from GM program numbers. It uses no copied game-structure offsets, custom
signature scans, network packet injection, or other music plugin.

Those interfaces are **patch-sensitive**. Unit tests use a fake game adapter:
they verify switching order, readiness/timeouts, Bard/safety checks and note
scheduling, **not the native game's behavior**. Live testing must confirm entering
Performance from a normal Bard stance, exiting an existing instrument through the
zero-instrument action, switching between instruments, all guitar presets,
expanded-keyboard pitch mapping, note release and interruptions. If the current
client rejects an instrument action or exposes a different preset state, the
player times out rather than playing on an unconfirmed instrument. Compact mode
is not supported. Do not treat this prototype as verified playback yet.

## Engine integration / JSON contract v1

Dalamud loads **C#/.NET assemblies, not Python plugins**. Keep this engine external
to the plugin; the C# client starts Python with `-m bardmidi` as a child process.
The engine is not yet bundled as a standalone executable.

Commands `instruments`, `convert`, and `library` emit exactly one JSON object on stdout
followed by a newline. Conversion diagnostics also go to stderr. Exit code `0`
means the requested operation succeeded (and mutations were persisted); exit code
`2` means a handled input/conversion/library error.
`--help` and `--version` are human-readable exceptions. Unexpected programming
errors can produce a traceback and a nonzero exit; a caller must handle that too.

Instrument listing: `{ "schema_version": 1, "status": "ok", "instruments": [...] }`.
Each instrument contains `id`, `name`, `family`, and zero-based `gm_program`.
Conversion success also contains:

```json
{
  "schema_version": 1,
  "status": "ok",
  "output": "C:\\Music\\bard.mid",
  "instrument": {"id": "harp", "name": "Harp", "family": "strings", "gm_program": 46},
  "profile": {
    "id": "ffxiv-single-bard-v1",
    "min_pitch": 48,
    "max_pitch": 84,
    "max_polyphony": 1,
    "min_note_duration_seconds": 0.05,
    "min_onset_interval_seconds": 0.1,
    "release_gap_seconds": 0.01
  },
  "statistics": {
    "source_notes": 12,
    "output_notes": 9,
    "dropped_notes": 3,
    "octave_shift": -1,
    "folded_notes": 0,
    "duration_seconds": 6.5
  },
  "warnings": ["Short, simultaneous or overly dense notes were removed."]
}
```

`octave_shift` is the global shift in octaves. `folded_notes` counts retained notes
requiring further octave folding. Output durations include leading silence.
Failure shape:
`{"schema_version":1,"status":"error","error":{"code":"conversion_failed","message":"..."}}`.

A plugin should pass arguments with `ProcessStartInfo.ArgumentList` (no shell),
capture stdout and stderr **concurrently**, check exit code and `schema_version`,
and surface warnings/errors in its UI. Cancel by terminating only its own converter
process tree. Never interpret `gm_program` as a game instrument/action ID; maintain
a separately verified mapping from `instrument.id` in a game adapter.
The stable engine boundary lets Python conversion evolve without coupling it to
Dalamud APIs or game memory layouts.

## Use responsibly

Convert only recordings you own or are authorized to process. Conversion does not
grant in-game performance rights: Square Enix's Performance rules restrict
third-party music, and its plugin/third-party-tool rules still apply. Review the
current official rules before use. This project neither bypasses those rules nor
claims approval from Square Enix or Dalamud.
