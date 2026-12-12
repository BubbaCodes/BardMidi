using System.Diagnostics;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState;
using Dalamud.Game.Command;
using Dalamud.Interface;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace BardMidi;

public sealed class Plugin : IDalamudPlugin
{
    [PluginService] private static IDalamudPluginInterface Interface { get; set; } = null!;
    [PluginService] private static ICommandManager Commands { get; set; } = null!;
    [PluginService] private static IFramework Framework { get; set; } = null!;
    [PluginService] private static IObjectTable Objects { get; set; } = null!;
    [PluginService] private static IClientState ClientState { get; set; } = null!;
    [PluginService] private static ICondition Conditions { get; set; } = null!;
    [PluginService] private static IGameGui GameGui { get; set; } = null!;
    [PluginService] private static IDataManager Data { get; set; } = null!;
    [PluginService] private static IPluginLog Log { get; set; } = null!;
    [PluginService] private static ITextureProvider Textures { get; set; } = null!;

    private readonly Configuration configuration;
    private readonly EngineClient engine;
    private readonly DependencyInstaller dependencies;
    private readonly GamePerformanceClient game;
    private readonly PlaybackController playback;
    private readonly PlaylistController playlist;
    private readonly ISharedImmediateTexture icon;
    private readonly PerformanceWindowTrigger windowTrigger = new();
    private bool iconErrorReported;
    private bool open = true;
    private SongInfo[] songs = [];
    private InstrumentInfo[] instruments = [];
    private string? selectedSong;
    private string? selectedArrangement;
    private int targetInstrument;
    private string importPath = "";
    private string importTitle = "";
    private string importArtist = "";
    private bool mixedAudio;
    private bool fullArrangement = true;
    private string artistEdit = "";
    private string? selectedPlaylist;
    private string? playingPlaylist;
    private string playlistName = "";
    private string playlistFilter = "";
    private string createdFrom = "";
    private string createdTo = "";
    private int playlistInstrument;
    private string trackText = "";
    private string message = "";
    private string[] warnings = [];
    private Task<Action>? operation;
    private CancellationTokenSource? operationCancellation;
    private string operationDescription = "";
    private string cancellationMessage = "";
    private bool revealImport;
    private DependencyCheck dependencyCheck = new(false,
        "Download dependencies, or configure an existing engine in Engine settings.");

    private SongInfo? Song => songs.FirstOrDefault(song => song.Id == selectedSong);
    private ArrangementInfo? Arrangement =>
        Song?.Arrangements.FirstOrDefault(arrangement => arrangement.Id == selectedArrangement);
    private SavedPlaylist? SelectedPlaylist =>
        configuration.Playlists.FirstOrDefault(value => value.Id == selectedPlaylist);

    public Plugin()
    {
        configuration = Interface.GetPluginConfig() as Configuration ?? new Configuration();
        if (!float.IsFinite(configuration.WindowOpacity) ||
            configuration.WindowOpacity is < 0.65f or > 1f)
        {
            Log.Warning("Invalid BardMidi window opacity; restoring the default.");
            configuration.WindowOpacity = 0.94f;
        }
        var directoryPath = Interface.AssemblyLocation.DirectoryName
                            ?? throw new InvalidOperationException("The plugin installation directory is missing.");
        icon = Textures.GetFromFile(Path.Combine(directoryPath, "icon.png"));
        if (string.IsNullOrWhiteSpace(configuration.PythonExecutable))
        {
            for (var directory = Interface.AssemblyLocation.Directory; directory != null; directory = directory.Parent)
            {
                var candidate = Path.Combine(directory.FullName, ".venv", "Scripts", "python.exe");
                if (!File.Exists(candidate))
                    continue;
                configuration.PythonExecutable = candidate;
                break;
            }
        }
        engine = new EngineClient(Path.Combine(Interface.GetPluginConfigDirectory(), "songs"));
        dependencies = new DependencyInstaller(
            Path.Combine(Interface.GetPluginConfigDirectory(), "dependencies"));
        game = new GamePerformanceClient(Objects, ClientState, Conditions, GameGui, Data);
        playback = new PlaybackController(game);
        playlist = new PlaylistController(playback, game, GameChat.Say);
        Commands.AddHandler("/bardmidi", new CommandInfo((_, _) => Toggle())
        {
            HelpMessage = "Open the BardMidi song library.",
        });
        Framework.Update += Update;
        Interface.UiBuilder.Draw += Draw;
        Interface.UiBuilder.OpenMainUi += Toggle;
        Interface.UiBuilder.OpenConfigUi += Toggle;
        ClientState.ZoneInit += OnZoneInit;
        ClientState.Logout += OnLogout;
        if (File.Exists(configuration.PythonExecutable))
            Refresh();
    }

    private static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
    private void Toggle() => open = !open;

    private void BeginOperation(string description, Func<CancellationToken, Task<Action>> work,
        string cancelled = "Operation cancelled or timed out. Refresh the library before retrying.")
    {
        if (operation != null || playback.IsActive || playlist.IsActive)
            throw new InvalidOperationException("Stop playback or wait for the current operation first.");
        message = "";
        warnings = [];
        operationDescription = description;
        cancellationMessage = cancelled;
        operationCancellation = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        var token = operationCancellation.Token;
        operation = Task.Run(() => work(token));
    }

    private void Refresh()
    {
        var python = configuration.PythonExecutable;
        BeginOperation("Loading song library...", async token =>
        {
            var available = engine.Run<InstrumentsResponse>(python, ["instruments"], token);
            var library = engine.Library<LibraryResponse>(python, ["list"], token);
            var check = DependencyInstaller.Verify(python, token);
            await Task.WhenAll(available, library, check).ConfigureAwait(false);
            var instrumentResult = await available.ConfigureAwait(false);
            var libraryResult = await library.ConfigureAwait(false);
            var dependencyResult = await check.ConfigureAwait(false);
            if (instrumentResult.Instruments is not { Length: > 0 } || libraryResult.Songs is null)
                throw new InvalidOperationException("The engine returned an invalid song library.");
            return () =>
            {
                instruments = instrumentResult.Instruments;
                targetInstrument = Math.Clamp(targetInstrument, 0, instruments.Length - 1);
                songs = libraryResult.Songs;
                dependencyCheck = dependencyResult;
                NormalizeSelection();
                message = $"Loaded {songs.Length} songs.";
            };
        });
    }

    private void DownloadDependencies()
    {
        dependencyCheck = new DependencyCheck(false, "Downloading and verifying dependencies...");
        BeginOperation("Downloading Python, the MIDI engine and audio packages. This may take several minutes...",
            async token =>
            {
                var python = await dependencies.Install(token).ConfigureAwait(false);
                return () =>
                {
                    configuration.PythonExecutable = python;
                    Interface.SavePluginConfig(configuration);
                    dependencyCheck = new DependencyCheck(true, "All conversion dependencies are verified.");
                    Refresh();
                };
            }, "Dependency setup cancelled or timed out. Press Download All Dependencies to retry.");
    }

    private void UploadSong()
    {
        var owner = Process.GetCurrentProcess().MainWindowHandle;
        BeginOperation("Choose an audio or MIDI file in the Windows song picker...", async token =>
        {
            var path = await SongFilePicker.Pick(owner, token).ConfigureAwait(false);
            return () =>
            {
                if (path == null)
                {
                    message = "Song selection cancelled.";
                    return;
                }
                importPath = path;
                importTitle = Path.GetFileNameWithoutExtension(path);
                trackText = "";
                revealImport = true;
                message = "Song selected. Choose the target instrument, then press Import and arrange.";
            };
        }, "Song selection cancelled.");
    }

    private void NormalizeSelection()
    {
        var song = Song ?? songs.FirstOrDefault();
        selectedSong = song?.Id;
        if (song?.Arrangements.All(arrangement => arrangement.Id != selectedArrangement) != false)
            selectedArrangement = song?.Arrangements.FirstOrDefault()?.Id;
        artistEdit = song?.Artist ?? "";
    }

    private void ChangeLibrary(bool import)
    {
        var python = configuration.PythonExecutable;
        var arguments = new List<string>();
        if (import)
        {
            if (string.IsNullOrWhiteSpace(importPath))
                throw new InvalidOperationException("Enter a local audio or MIDI file path.");
            arguments.AddRange(["import", importPath]);
            if (!string.IsNullOrWhiteSpace(importTitle))
                arguments.AddRange(["--title", importTitle]);
            arguments.AddRange(["--artist", importArtist, "--audio-mode", mixedAudio ? "mixed" : "solo"]);
            if (!string.IsNullOrWhiteSpace(trackText))
            {
                if (!int.TryParse(trackText, out var track) || track < 0)
                    throw new InvalidOperationException("MIDI track must be a nonnegative, zero-based index.");
                arguments.AddRange(["--track", track.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
            }
        }
        else
            arguments.AddRange(["arrange", Song?.Id ?? throw new InvalidOperationException("Select a song.")]);
        arguments.AddRange(["--instrument", instruments[targetInstrument].Id]);
        if (fullArrangement)
            arguments.Add("--full");
        BeginOperation(import ? "Importing and arranging song..." : "Creating instrument arrangement...", async token =>
        {
            var result = await engine.Library<EngineResponse>(python, arguments, token).ConfigureAwait(false);
            var library = await engine.Library<LibraryResponse>(python, ["list"], token).ConfigureAwait(false);
            return () =>
            {
                songs = library.Songs;
                warnings = result.Warnings;
                NormalizeSelection();
                message = import ? "Song saved to the library." : "Instrument arrangement saved.";
            };
        });
    }

    private void PlaySelected()
    {
        var arrangement = Arrangement ?? throw new InvalidOperationException("Select an arrangement.");
        if (game.BlockReason is { } reason)
            throw new InvalidOperationException(reason);
        var python = configuration.PythonExecutable;
        BeginOperation("Loading selected arrangement...", async token =>
        {
            var plan = await engine.Library<PlaybackPlan>(python, ["plan", arrangement.Id], token)
                .ConfigureAwait(false);
            if (plan.ArrangementId != arrangement.Id || plan.Instrument.Id != arrangement.Instrument.Id)
                throw new InvalidOperationException("The engine returned a different arrangement.");
            return () =>
            {
                warnings = plan.Warnings;
                playback.Start(plan, game.ResolveInstrument(plan.Instrument), Now);
            };
        });
    }

    private void Update(IFramework framework)
    {
        try
        {
            var bard = ClientState.IsLoggedIn && Objects.LocalPlayer is { } local &&
                       local.ClassJob.RowId == 23;
            if (windowTrigger.Observe(bard, bard ? game.CurrentInstrument : 0))
                open = true;
            if (operation is { IsCompleted: true } completed)
            {
                var cancelled = operationCancellation!.IsCancellationRequested;
                operation = null;
                operationCancellation.Dispose();
                operationCancellation = null;
                var apply = completed.GetAwaiter().GetResult();
                if (!cancelled)
                    apply();
                else
                    message = cancellationMessage;
            }
            playlist.Update(Now);
        }
        catch (OperationCanceledException)
        {
            message = cancellationMessage;
            if (!dependencyCheck.IsReady)
                dependencyCheck = new DependencyCheck(false,
                    "Dependencies are not verified. Download them or save an existing engine path to verify it.");
        }
        catch (Exception error)
        {
            Report(error);
        }
    }

    private void Report(Exception error)
    {
        Log.Error(error, "BardMidi operation failed");
        message = $"{error.Message} See /xllog for details.";
        if (!dependencyCheck.IsReady)
            dependencyCheck = new DependencyCheck(false,
                "Dependencies are not verified. Fix the error below and retry setup.");
        try
        {
            playlist.Stop(message, error: true);
        }
        catch (Exception releaseError)
        {
            Log.Error(releaseError, "BardMidi could not release its held note");
            message += " Close Performance manually; note release also failed.";
        }
    }

    private void Stop(string reason)
    {
        operationCancellation?.Cancel();
        playlist.Stop(reason);
    }

    private void OnZoneInit(ZoneInitEventArgs args) => Guard(() => Stop("Stopped after changing zones."));
    private void OnLogout(int type, int code) => Guard(() => Stop("Stopped after logout."));

    private void Guard(Action action)
    {
        try { action(); }
        catch (Exception error) { Report(error); }
    }

    private void Draw()
    {
        if (!open)
            return;
        using var theme = new BardMidiTheme(configuration.DarkTheme);
        var scale = ImGuiHelpers.GlobalScale;
        ImGui.SetNextWindowSize(new Vector2(820, 760) * scale, ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSizeConstraints(new Vector2(760, 520) * scale, new Vector2(float.MaxValue));
        ImGui.SetNextWindowBgAlpha(configuration.WindowOpacity);
        var visible = ImGui.Begin("BardMidi", ref open);
        ImGui.PushItemWidth(Math.Max(220 * scale, ImGui.GetContentRegionAvail().X * 0.52f));
        try
        {
            if (visible)
                DrawContents();
        }
        finally
        {
            ImGui.PopItemWidth();
            ImGui.End();
        }
    }

    private void DrawContents()
    {
        DrawBranding();
        ImGui.TextWrapped("Prototype: native playback needs live testing. Use the expanded Performance keyboard.");
        if (game.BlockReason is { } reason)
            ImGui.TextWrapped(reason);
        var busy = operation != null || playback.IsActive || playlist.IsActive;
        ImGui.BeginDisabled(busy);
        if (Button("Download All Dependencies", ButtonTone.Gold))
            Guard(DownloadDependencies);
        ImGui.SameLine();
        if (Button("Upload Song", ButtonTone.Pink))
            Guard(UploadSong);
        if (dependencyCheck.IsReady)
        {
            using (Interface.UiBuilder.IconFontHandle.Push())
                ImGui.TextUnformatted(FontAwesomeIcon.Check.ToIconString());
            ImGui.SameLine();
        }
        ImGui.TextWrapped(dependencyCheck.Details);
        if (ImGui.CollapsingHeader("Engine settings"))
        {
            using var indent = ImRaii.PushIndent(12 * ImGuiHelpers.GlobalScale);
            var python = configuration.PythonExecutable;
            if (ImGui.InputText("Python executable", ref python, 1024))
            {
                configuration.PythonExecutable = python;
                dependencyCheck = new DependencyCheck(false, "Python path changed. Save settings to verify it.");
            }
            ImGui.TextWrapped(@"Use the full path to BardMidi\.venv\Scripts\python.exe.");
            if (Button("Save settings and refresh", ButtonTone.Teal))
                Guard(() => { Interface.SavePluginConfig(configuration); Refresh(); });
        }
        if (Button("Refresh library", ButtonTone.Violet))
            Guard(Refresh);
        ImGui.EndDisabled();

        if (ImGui.BeginTabBar("BardMidi tabs"))
        {
            using (BardMidiTheme.Tab(configuration.DarkTheme, playlist: false))
            {
                if (ImGui.BeginTabItem("Song library"))
                {
                    DrawLibrary(busy);
                    ImGui.EndTabItem();
                }
            }
            using (BardMidiTheme.Tab(configuration.DarkTheme, playlist: true))
            {
                if (ImGui.BeginTabItem("Playlist"))
                {
                    DrawPlaylist(busy);
                    ImGui.EndTabItem();
                }
            }
            ImGui.EndTabBar();
        }
        if (!string.IsNullOrEmpty(message))
            ImGui.TextWrapped(message);
        if (operation != null)
            ImGui.TextWrapped(operationDescription);
        if (warnings.Length > 0 && ImGui.CollapsingHeader("Arrangement warnings"))
        {
            using var indent = ImRaii.PushIndent(12 * ImGuiHelpers.GlobalScale);
            foreach (var warning in warnings)
                ImGui.TextWrapped(warning);
        }
    }

    private bool Button(string label, ButtonTone tone, bool small = false) =>
        BardMidiTheme.Button(label, configuration.DarkTheme, tone, small);

    private void DrawBranding()
    {
        var size = new Vector2(58) * ImGuiHelpers.GlobalScale;
        if (icon.TryGetWrap(out var wrap, out var error) && wrap != null)
            ImGui.Image(wrap.Handle, size);
        else
        {
            ImGui.Dummy(size);
            if (error != null && !iconErrorReported)
            {
                Log.Error(error, "BardMidi could not load its harp icon");
                message = "The harp icon could not load. See /xllog for details.";
                iconErrorReported = true;
            }
        }
        ImGui.SameLine();
        ImGui.BeginGroup();
        ImGui.TextColored(configuration.DarkTheme ? BardMidiTheme.Rgb(0xF4A3CC) : BardMidiTheme.Rgb(0x9A3264),
            "BardMidi");
        ImGui.TextUnformatted("Your songs, arrangements and performances");
        ImGui.EndGroup();
        var dark = configuration.DarkTheme;
        if (ImGui.Checkbox("Dark theme", ref dark))
            Guard(() => { configuration.DarkTheme = dark; Interface.SavePluginConfig(configuration); });
        ImGui.SameLine();
        ImGui.SetNextItemWidth(180 * ImGuiHelpers.GlobalScale);
        var opacity = configuration.WindowOpacity * 100;
        if (ImGui.SliderFloat("Window opacity", ref opacity, 65, 100, "%.0f%%", ImGuiSliderFlags.AlwaysClamp))
            configuration.WindowOpacity = Math.Clamp(opacity / 100, 0.65f, 1f);
        if (ImGui.IsItemDeactivatedAfterEdit())
            Guard(() => Interface.SavePluginConfig(configuration));
        ImGui.Separator();
    }

    private void DrawLibrary(bool busy)
    {
        if (ImGui.BeginTable("Songs", 2, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg |
                                               ImGuiTableFlags.ScrollY, new Vector2(0, 200)))
        {
            ImGui.TableSetupColumn("Song");
            ImGui.TableSetupColumn("Available arrangements");
            ImGui.TableHeadersRow();
            foreach (var song in songs)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                if (ImGui.Selectable($"{song.Title}##{song.Id}", selectedSong == song.Id))
                {
                    selectedSong = song.Id;
                    NormalizeSelection();
                }
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(string.Join(", ", song.Arrangements.Select(a => a.Instrument.Name)));
            }
            ImGui.EndTable();
        }
        if (songs.Length == 0)
            ImGui.TextUnformatted("No songs yet. Import a local audio or MIDI file below.");
        if (Song is { } selected)
        {
            ImGui.TextUnformatted($"Artist: {(selected.Artist.Length == 0 ? "Unknown artist" : selected.Artist)}");
            ImGui.BeginDisabled(busy || !dependencyCheck.IsReady);
            ImGui.InputText("Artist", ref artistEdit, 256);
            if (Button("Save artist", ButtonTone.Teal))
                Guard(SaveArtist);
            ImGui.EndDisabled();
            if (ImGui.BeginCombo("Song arrangement", Arrangement?.Instrument.Name ?? "Select arrangement"))
            {
                foreach (var arrangement in selected.Arrangements)
                    if (ImGui.Selectable($"{arrangement.Instrument.Name}##{arrangement.Id}",
                            selectedArrangement == arrangement.Id))
                        selectedArrangement = arrangement.Id;
                ImGui.EndCombo();
            }
            if (Arrangement is { } detail)
                ImGui.TextUnformatted($"{detail.NoteCount} notes / {detail.DurationSeconds:F1} seconds");
        }
        ImGui.BeginDisabled(busy || Arrangement == null || game.BlockReason != null);
        if (Button("Play Song", ButtonTone.Teal))
            Guard(PlaySelected);
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (Button("Stop / Cancel", ButtonTone.Red))
            Guard(() => Stop("Stopped by player."));
        ImGui.TextWrapped(operation != null ? operationDescription : playback.Status);

        ImGui.Separator();
        ImGui.BeginDisabled(busy || instruments.Length == 0 || !dependencyCheck.IsReady);
        if (ImGui.BeginCombo("Target instrument",
                instruments.Length == 0 ? "Load engine first" : instruments[targetInstrument].Name))
        {
            for (var i = 0; i < instruments.Length; i++)
                if (ImGui.Selectable(instruments[i].Name, targetInstrument == i))
                    targetInstrument = i;
            ImGui.EndCombo();
        }
        var alreadyExists = instruments.Length > 0 &&
                            Song?.Arrangements.Any(a => a.Instrument.Id == instruments[targetInstrument].Id) == true;
        ImGui.BeginDisabled(Song == null || alreadyExists);
        if (Button("Add arrangement to selected song", ButtonTone.Violet))
            Guard(() => ChangeLibrary(import: false));
        ImGui.EndDisabled();
        if (alreadyExists)
            ImGui.TextUnformatted("This song already has an arrangement for the target instrument.");
        ImGui.Checkbox("Full-duration single-instrument reduction", ref fullArrangement);
        ImGui.TextWrapped("Keeps underlying notes in melody gaps; simultaneous notes still need separate Bards.");
        ImGui.BeginDisabled(Song == null);
        if (Button("Export ensemble MIDI parts", ButtonTone.Gold))
            Guard(ExportParts);
        ImGui.EndDisabled();
        if (revealImport)
        {
            ImGui.SetNextItemOpen(true);
            revealImport = false;
        }
        if (ImGui.CollapsingHeader("Import a song"))
        {
            using var indent = ImRaii.PushIndent(12 * ImGuiHelpers.GlobalScale);
            ImGui.InputText("Audio or MIDI path", ref importPath, 2048);
            ImGui.InputText("Title (optional)", ref importTitle, 256);
            ImGui.InputText("Artist (optional)", ref importArtist, 256);
            ImGui.Checkbox("Mixed audio (approximate polyphonic extraction)", ref mixedAudio);
            ImGui.InputText("MIDI track (optional, zero-based)", ref trackText, 16);
            if (Button("Import and arrange", ButtonTone.Pink))
                Guard(() => ChangeLibrary(import: true));
        }
        ImGui.EndDisabled();
    }

    private void SaveArtist()
    {
        var id = Song?.Id ?? throw new InvalidOperationException("Select a song.");
        var artist = artistEdit;
        var python = configuration.PythonExecutable;
        BeginOperation("Saving artist...", async token =>
        {
            await engine.Library<EngineResponse>(python, ["artist", id, artist], token).ConfigureAwait(false);
            return Refresh;
        });
    }

    private void ExportParts()
    {
        var id = Song?.Id ?? throw new InvalidOperationException("Select a song.");
        var instrument = instruments[targetInstrument].Id;
        var output = Path.Combine(Interface.GetPluginConfigDirectory(), "ensemble");
        var python = configuration.PythonExecutable;
        BeginOperation("Exporting separate ensemble parts...", async token =>
        {
            var result = await engine.Library<PartsResponse>(python,
                ["export-parts", id, "--instruments", instrument, "--output", output], token)
                .ConfigureAwait(false);
            return () =>
            {
                warnings = result.Warnings;
                message = $"Exported {result.Outputs.Length} MIDI parts to {output}. " +
                          "Import individual parts for separate Bards; this player runs one part.";
            };
        });
    }

    private void PlayPlaylist()
    {
        var saved = SelectedPlaylist ?? throw new InvalidOperationException("Select a playlist.");
        var ids = saved.ArrangementIds.ToArray();
        if (ids.Length == 0)
            throw new InvalidOperationException("Add arrangements to the playlist first.");
        if (game.BlockReason is { } reason)
            throw new InvalidOperationException(reason);
        var python = configuration.PythonExecutable;
        var announce = configuration.AnnouncePlaylist;
        BeginOperation("Loading and validating playlist...", async token =>
        {
            var plans = new List<PlaybackPlan>();
            foreach (var id in ids)
            {
                var plan = await engine.Library<PlaybackPlan>(python, ["plan", id], token)
                    .ConfigureAwait(false);
                if (plan.ArrangementId != id)
                    throw new InvalidOperationException("The engine returned a different playlist arrangement.");
                PlaybackController.Validate(plan);
                plans.Add(plan);
            }
            return () =>
            {
                playlist.Start(plans.Select(plan =>
                    new PlaylistTrack(plan, game.ResolveInstrument(plan.Instrument))).ToArray(), announce, Now);
                playingPlaylist = saved.Id;
            };
        });
    }

    private void SavePlaylistName()
    {
        selectedPlaylist = SavedPlaylist.Save(configuration.Playlists, SelectedPlaylist, playlistName).Id;
        Interface.SavePluginConfig(configuration);
    }

    private static string Timer(double seconds) =>
        TimeSpan.FromSeconds(Math.Max(0, seconds)).ToString(@"hh\:mm\:ss");

    private void DrawPlaylist(bool busy)
    {
        var all = songs.SelectMany(song => song.Arrangements.Select(arrangement =>
            (Song: song, Arrangement: arrangement))).ToDictionary(item => item.Arrangement.Id);
        ImGui.InputText("Filter playlist name", ref playlistFilter, 256);
        ImGui.InputText("Created from (yyyy-MM-dd HH:mm)", ref createdFrom, 32);
        ImGui.InputText("Created to (yyyy-MM-dd HH:mm)", ref createdTo, 32);
        var from = DateTime.MinValue;
        var to = DateTime.MaxValue;
        var valid = (createdFrom.Length == 0 || DateTime.TryParseExact(createdFrom,
            "yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out from)) &&
                    (createdTo.Length == 0 || DateTime.TryParseExact(createdTo,
                        "yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.None, out to)) && from <= to;
        if (!valid)
            ImGui.TextWrapped("Enter valid local date/time bounds; the start must not be after the end.");
        playlistInstrument = Math.Clamp(playlistInstrument, 0, instruments.Length);
        if (ImGui.BeginCombo("Filter instrument arrangement",
                playlistInstrument == 0 ? "Any instrument" : instruments[playlistInstrument - 1].Name))
        {
            if (ImGui.Selectable("Any instrument", playlistInstrument == 0))
                playlistInstrument = 0;
            for (var index = 0; index < instruments.Length; index++)
                if (ImGui.Selectable(instruments[index].Name, playlistInstrument == index + 1))
                    playlistInstrument = index + 1;
            ImGui.EndCombo();
        }
        var matchingArrangements = playlistInstrument == 0 ? null : all.Values
            .Where(entry => entry.Arrangement.Instrument.Id == instruments[playlistInstrument - 1].Id)
            .Select(entry => entry.Arrangement.Id).ToHashSet();
        ImGui.BeginDisabled(busy);
        if (valid)
            foreach (var saved in configuration.Playlists.OrderByDescending(value => value.CreatedAt))
            {
                if (!saved.Matches(playlistFilter, from, to, matchingArrangements))
                    continue;
                if (ImGui.Selectable($"{saved.Name} ({saved.CreatedAt.LocalDateTime:g})##{saved.Id}",
                        selectedPlaylist == saved.Id))
                {
                    selectedPlaylist = saved.Id;
                    playlistName = saved.Name;
                }
            }
        if (Button("New playlist", ButtonTone.Pink))
        {
            selectedPlaylist = null;
            playlistName = "";
        }
        ImGui.InputText("Playlist name", ref playlistName, 256);
        if (Button(SelectedPlaylist == null ? "Create playlist" : "Save playlist name", ButtonTone.Teal))
            Guard(SavePlaylistName);
        ImGui.EndDisabled();
        if (SelectedPlaylist is { } selected)
        {
            ImGui.TextUnformatted($"Created: {selected.CreatedAt.LocalDateTime:yyyy-MM-dd HH:mm:ss}");
            ImGui.BeginDisabled(busy);
            ImGui.BeginDisabled(Arrangement == null);
            if (Button("Add selected song arrangement", ButtonTone.Violet))
                Guard(() =>
                {
                    selected.ArrangementIds.Add(Arrangement!.Id);
                    Interface.SavePluginConfig(configuration);
                });
            ImGui.EndDisabled();
            if (ImGui.BeginCombo("Add song / arrangement", "Choose from saved songs"))
            {
                foreach (var entry in all.Values)
                    if (ImGui.Selectable($"{entry.Song.Title} - {entry.Arrangement.Instrument.Name}##add{entry.Arrangement.Id}"))
                        Guard(() =>
                        {
                            selected.ArrangementIds.Add(entry.Arrangement.Id);
                            Interface.SavePluginConfig(configuration);
                        });
                ImGui.EndCombo();
            }
            for (var index = 0; index < selected.ArrangementIds.Count; index++)
            {
                var found = all.TryGetValue(selected.ArrangementIds[index], out var entry);
                ImGui.TextUnformatted(found
                    ? $"{index + 1}. {entry.Song.Title} - {entry.Song.Artist} / {entry.Arrangement.Instrument.Name}"
                    : $"{index + 1}. Missing arrangement - remove this entry before playing.");
                ImGui.SameLine();
                if (Button($"Remove##entry{index}", ButtonTone.Red, small: true))
                {
                    selected.ArrangementIds.RemoveAt(index);
                    Interface.SavePluginConfig(configuration);
                    break;
                }
                if (index > 0)
                {
                    ImGui.SameLine();
                    if (Button($"Move up##entry{index}", ButtonTone.Violet, small: true))
                    {
                        (selected.ArrangementIds[index - 1], selected.ArrangementIds[index]) =
                            (selected.ArrangementIds[index], selected.ArrangementIds[index - 1]);
                        Interface.SavePluginConfig(configuration);
                        break;
                    }
                }
            }
            var announce = configuration.AnnouncePlaylist;
            if (ImGui.Checkbox("Automatically announce songs in /say", ref announce))
                Guard(() => { configuration.AnnouncePlaylist = announce; Interface.SavePluginConfig(configuration); });
            ImGui.EndDisabled();
            var duration = selected.ArrangementIds.Sum(id =>
                all.TryGetValue(id, out var entry) ? entry.Arrangement.DurationSeconds : 0);
            var current = playingPlaylist == selected.Id;
            var estimate = current ? playlist.TotalSeconds : duration + selected.ArrangementIds.Count * 0.2 +
                (configuration.AnnouncePlaylist && selected.ArrangementIds.Count > 0
                    ? 5 + selected.ArrangementIds.SkipLast(1).Sum(id =>
                        all.TryGetValue(id, out var entry) ? Math.Max(0, 4.8 - entry.Arrangement.DurationSeconds) : 0)
                    : 0);
            ImGui.TextUnformatted($"Music: {Timer(duration)} / Estimated playlist: {Timer(estimate)}");
            ImGui.TextUnformatted($"Elapsed: {Timer(current ? playlist.Elapsed(Now) : 0)} / " +
                                  $"Remaining: {Timer(current ? playlist.Remaining(Now) : estimate)}");
            ImGui.TextWrapped("Elapsed time includes setup/chat gaps and excludes pauses. " +
                              "Total and remaining are estimates: instrument switches may take longer. " +
                              "Announcements are spaced at least five seconds apart.");
            ImGui.BeginDisabled(busy || game.BlockReason != null ||
                                !dependencyCheck.IsReady ||
                                selected.ArrangementIds.Count == 0 || selected.ArrangementIds.Any(id => !all.ContainsKey(id)));
            if (Button("Play playlist", ButtonTone.Teal))
                Guard(PlayPlaylist);
            ImGui.EndDisabled();
        }
        ImGui.BeginDisabled(!playlist.IsActive);
        if (Button(playlist.IsPaused ? "Resume playlist" : "Pause playlist", ButtonTone.Gold))
            Guard(() => { if (playlist.IsPaused) playlist.Resume(Now); else playlist.Pause(Now); });
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (Button("Stop playlist / Cancel", ButtonTone.Red))
            Guard(() => Stop("Playlist stopped by player."));
        ImGui.TextWrapped(playlist.Status);
    }

    public void Dispose()
    {
        Interface.UiBuilder.Draw -= Draw;
        Interface.UiBuilder.OpenMainUi -= Toggle;
        Interface.UiBuilder.OpenConfigUi -= Toggle;
        Framework.Update -= Update;
        ClientState.ZoneInit -= OnZoneInit;
        ClientState.Logout -= OnLogout;
        Commands.RemoveHandler("/bardmidi");
        Guard(() => Stop("Plugin unloaded."));
        operationCancellation?.Dispose();
        if (operation is { } pending)
            _ = pending.ContinueWith(task =>
            {
                if (task.Exception is { } error)
                    Log.Error(error, "BardMidi engine operation failed during unload");
            }, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
    }
}
