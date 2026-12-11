using System.Diagnostics;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState;
using Dalamud.Game.Command;
using Dalamud.Interface;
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

    private readonly Configuration configuration;
    private readonly EngineClient engine;
    private readonly DependencyInstaller dependencies;
    private readonly GamePerformanceClient game;
    private readonly PlaybackController playback;
    private bool open = true;
    private SongInfo[] songs = [];
    private InstrumentInfo[] instruments = [];
    private string? selectedSong;
    private string? selectedArrangement;
    private int targetInstrument;
    private string importPath = "";
    private string importTitle = "";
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

    public Plugin()
    {
        configuration = Interface.GetPluginConfig() as Configuration ?? new Configuration();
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
        if (operation != null || playback.IsActive)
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
            playback.Update(Now);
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
            playback.Stop(message, error: true);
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
        playback.Stop(reason);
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
        ImGui.SetNextWindowSize(new Vector2(740, 650), ImGuiCond.FirstUseEver);
        var visible = ImGui.Begin("BardMidi", ref open);
        try
        {
            if (visible)
                DrawContents();
        }
        finally
        {
            ImGui.End();
        }
    }

    private void DrawContents()
    {
        ImGui.TextWrapped("Prototype: native playback needs live testing. Use the expanded Performance keyboard.");
        if (game.BlockReason is { } reason)
            ImGui.TextWrapped(reason);
        var busy = operation != null || playback.IsActive;
        ImGui.BeginDisabled(busy);
        if (ImGui.Button("Download All Dependencies"))
            Guard(DownloadDependencies);
        ImGui.SameLine();
        if (ImGui.Button("Upload Song"))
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
            var python = configuration.PythonExecutable;
            if (ImGui.InputText("Python executable", ref python, 1024))
            {
                configuration.PythonExecutable = python;
                dependencyCheck = new DependencyCheck(false, "Python path changed. Save settings to verify it.");
            }
            ImGui.TextWrapped(@"Use the full path to BardMidi\.venv\Scripts\python.exe.");
            if (ImGui.Button("Save settings and refresh"))
                Guard(() => { Interface.SavePluginConfig(configuration); Refresh(); });
        }
        if (ImGui.Button("Refresh library"))
            Guard(Refresh);
        ImGui.EndDisabled();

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
        if (ImGui.Button("Play Song"))
            Guard(PlaySelected);
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button("Stop / Cancel"))
            Guard(() => Stop("Stopped by player."));
        ImGui.TextWrapped(operation != null ? operationDescription : playback.Status);
        if (!string.IsNullOrEmpty(message))
            ImGui.TextWrapped(message);

        ImGui.Separator();
        ImGui.BeginDisabled(busy || instruments.Length == 0);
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
        if (ImGui.Button("Add arrangement to selected song"))
            Guard(() => ChangeLibrary(import: false));
        ImGui.EndDisabled();
        if (alreadyExists)
            ImGui.TextUnformatted("This song already has an arrangement for the target instrument.");
        if (revealImport)
        {
            ImGui.SetNextItemOpen(true);
            revealImport = false;
        }
        if (ImGui.CollapsingHeader("Import a song"))
        {
            ImGui.InputText("Audio or MIDI path", ref importPath, 2048);
            ImGui.InputText("Title (optional)", ref importTitle, 256);
            ImGui.InputText("MIDI track (optional, zero-based)", ref trackText, 16);
            if (ImGui.Button("Import and arrange"))
                Guard(() => ChangeLibrary(import: true));
        }
        ImGui.EndDisabled();
        if (warnings.Length > 0 && ImGui.CollapsingHeader("Arrangement warnings"))
            foreach (var warning in warnings)
                ImGui.TextWrapped(warning);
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
