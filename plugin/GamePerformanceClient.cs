using Dalamud.Game;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;

namespace BardMidi;

public sealed unsafe class GamePerformanceClient(
    IObjectTable objects, IClientState clientState, ICondition conditions, IGameGui gui, IDataManager data)
    : IPerformanceClient
{
    private uint ownedInstrument;
    private int? ownedPitch;

    public string? BlockReason
    {
        get
        {
            if (!clientState.IsLoggedIn || objects.LocalPlayer is not { } player)
                return "Log in on a Bard to play songs.";
            if (player.ClassJob.RowId != 23)
                return "You must be on Bard. BardMidi will not change your job or gear.";
            if (player.CurrentHp == 0 || clientState.IsPvP ||
                conditions[ConditionFlag.InCombat] || conditions[ConditionFlag.Mounted] ||
                conditions[ConditionFlag.BetweenAreas] || conditions[ConditionFlag.BetweenAreas51] ||
                conditions[ConditionFlag.WatchingCutscene] ||
                conditions[ConditionFlag.WatchingCutscene78] ||
                conditions[ConditionFlag.OccupiedInCutSceneEvent])
                return "Performance requires an alive, unmounted Bard outside combat, PvP and cutscenes.";
            return null;
        }
    }

    public uint CurrentInstrument
    {
        get
        {
            if (objects.LocalPlayer is not { } player)
                return 0;
            var character = (Character*)player.Address;
            return character->Mode == CharacterModes.Performance ? character->ModeParam : 0u;
        }
    }

    private AtkUnitBase* Keyboard => (AtkUnitBase*)gui.GetAddonByName("PerformanceModeWide").Address;

    public bool KeyboardReady => Keyboard != null && Keyboard->IsVisible;

    public uint ResolveInstrument(InstrumentInfo instrument)
    {
        var sheet = data.GetExcelSheet<Perform>(ClientLanguage.English);
        foreach (var row in sheet)
            if (row.RowId != 0 &&
                string.Equals(row.Instrument.ToString(), instrument.Name, StringComparison.OrdinalIgnoreCase))
                return row.RowId;
        throw new InvalidOperationException(
            $"'{instrument.Name}' was not found in the current game's Performance instrument data.");
    }

    public void RequestInstrument(uint instrument)
    {
        if (BlockReason is { } reason)
            throw new InvalidOperationException(reason);
        var module = RaptureHotbarModule.Instance();
        if (module == null || !module->ModuleReady)
            throw new InvalidOperationException("The game's action interface is not ready.");
        // A temporary action descriptor never replaces or saves any player hotbar slot.
        var action = new RaptureHotbarModule.HotbarSlot
        {
            CommandType = RaptureHotbarModule.HotbarSlotType.PerformanceInstrument,
            CommandId = instrument,
        };
        module->ExecuteSlot(&action);
    }

    public void NoteOn(int pitch)
    {
        if (BlockReason is { } reason)
            throw new InvalidOperationException(reason);
        ownedInstrument = CurrentInstrument;
        if (ownedInstrument == 0)
            throw new InvalidOperationException("The character is not in Performance mode.");
        ownedPitch = pitch;
        SendKey(pitch, 1);
    }

    public void NoteOff(int pitch)
    {
        if (ownedPitch is null)
            return;
        if (ownedPitch != pitch)
            throw new InvalidOperationException("BardMidi does not own this note.");
        ownedPitch = null;
        // Changing instruments destroys the old voice; never release a key on a new instrument.
        if (CurrentInstrument == ownedInstrument && KeyboardReady)
            SendKey(pitch, 2);
    }

    private void SendKey(int pitch, int action)
    {
        if (pitch is < 48 or > 84)
            throw new ArgumentOutOfRangeException(nameof(pitch));
        var keyboard = Keyboard;
        if (keyboard == null || !keyboard->IsVisible)
            throw new InvalidOperationException("Enable the expanded Performance keyboard to play songs.");
        var values = stackalloc AtkValue[2];
        values[0] = new AtkValue { Type = AtkValueType.Int, Int = action };
        values[1] = new AtkValue { Type = AtkValueType.UInt, UInt = (uint)(pitch - 48) };
        keyboard->FireCallback(2, values, true);
    }
}
