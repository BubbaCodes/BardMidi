using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace BardMidi;

public enum ButtonTone { Pink, Teal, Violet, Gold, Red }

public sealed class BardMidiTheme : IDisposable
{
    private readonly ImRaii.ColorDisposable colors;
    private readonly ImRaii.StyleDisposable spacing;

    public BardMidiTheme(bool dark)
    {
        var background = dark ? Rgb(0x242031) : Rgb(0xF5EFF7);
        var surface = dark ? Rgb(0x353044) : Rgb(0xE8DEEE);
        var hover = dark ? Rgb(0x51405E) : Rgb(0xEAC4DC);
        var selected = dark ? Rgb(0x80500A) : Rgb(0xFFCD66);
        colors = ImRaii.PushColor(ImGuiCol.Text, dark ? Rgb(0xFAF4FC) : Rgb(0x251E32))
            .Push(ImGuiCol.TextDisabled, dark ? Rgb(0xB8ADCA) : Rgb(0x686071))
            .Push(ImGuiCol.WindowBg, background)
            .Push(ImGuiCol.ChildBg, background)
            .Push(ImGuiCol.PopupBg, dark ? Rgb(0x2E283D) : Rgb(0xFCF7FF))
            .Push(ImGuiCol.Border, dark ? Rgb(0x76627D) : Rgb(0xBDA9C4))
            .Push(ImGuiCol.FrameBg, surface)
            .Push(ImGuiCol.FrameBgHovered, hover)
            .Push(ImGuiCol.FrameBgActive, selected)
            .Push(ImGuiCol.TitleBg, surface)
            .Push(ImGuiCol.TitleBgActive, dark ? Rgb(0x55304B) : Rgb(0xEAC4DC))
            .Push(ImGuiCol.TitleBgCollapsed, surface)
            .Push(ImGuiCol.Button, Accent(dark, ButtonTone.Violet))
            .Push(ImGuiCol.ButtonHovered, hover)
            .Push(ImGuiCol.ButtonActive, selected)
            .Push(ImGuiCol.Header, selected)
            .Push(ImGuiCol.HeaderHovered, dark ? Rgb(0x965E0D) : Rgb(0xFFDE91))
            .Push(ImGuiCol.HeaderActive, dark ? Rgb(0x74430B) : Rgb(0xF9B642))
            .Push(ImGuiCol.CheckMark, dark ? Rgb(0xFFE099) : Rgb(0x754500))
            .Push(ImGuiCol.SliderGrab, dark ? Rgb(0xEDA9CB) : Rgb(0xA3326A))
            .Push(ImGuiCol.SliderGrabActive, dark ? Rgb(0xFFD57B) : Rgb(0x78440B))
            .Push(ImGuiCol.Separator, dark ? Rgb(0x85688C) : Rgb(0xB399BE))
            .Push(ImGuiCol.ScrollbarBg, background)
            .Push(ImGuiCol.ScrollbarGrab, dark ? Rgb(0x86648D) : Rgb(0xB99BC4))
            .Push(ImGuiCol.ScrollbarGrabHovered, hover)
            .Push(ImGuiCol.ScrollbarGrabActive, selected)
            .Push(ImGuiCol.TableHeaderBg, surface)
            .Push(ImGuiCol.TableRowBg, new Vector4(0, 0, 0, 0))
            .Push(ImGuiCol.TableRowBgAlt, dark ? new Vector4(1, 1, 1, 0.035f) : new Vector4(0.3f, 0.1f, 0.4f, 0.035f))
            .Push(ImGuiCol.TableBorderStrong, dark ? Rgb(0x76627D) : Rgb(0xBDA9C4))
            .Push(ImGuiCol.TableBorderLight, dark ? Rgb(0x4F435E) : Rgb(0xD6C8DC))
            .Push(ImGuiCol.TextSelectedBg, selected);
        var scale = ImGuiHelpers.GlobalScale;
        spacing = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(20, 18) * scale)
            .Push(ImGuiStyleVar.FramePadding, new Vector2(12, 7) * scale)
            .Push(ImGuiStyleVar.ItemSpacing, new Vector2(12, 9) * scale)
            .Push(ImGuiStyleVar.ItemInnerSpacing, new Vector2(8, 6) * scale)
            .Push(ImGuiStyleVar.CellPadding, new Vector2(10, 7) * scale)
            .Push(ImGuiStyleVar.IndentSpacing, 20 * scale)
            .Push(ImGuiStyleVar.WindowRounding, 10 * scale)
            .Push(ImGuiStyleVar.FrameRounding, 6 * scale)
            .Push(ImGuiStyleVar.TabRounding, 6 * scale);
    }

    public static Vector4 Rgb(int rgb) =>
        new(((rgb >> 16) & 255) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f, 1);

    private static Vector4 Accent(bool dark, ButtonTone tone) => Rgb((dark, tone) switch
    {
        (true, ButtonTone.Pink) => 0x743653,
        (true, ButtonTone.Teal) => 0x225C57,
        (true, ButtonTone.Violet) => 0x514272,
        (true, ButtonTone.Gold) => 0x765016,
        (true, ButtonTone.Red) => 0x7A363C,
        (false, ButtonTone.Pink) => 0xEFB0CC,
        (false, ButtonTone.Teal) => 0xA5DDD0,
        (false, ButtonTone.Violet) => 0xD6C5EF,
        (false, ButtonTone.Gold) => 0xF5D48A,
        _ => 0xF1B6B4,
    });

    public static bool Button(string label, bool dark, ButtonTone tone, bool small = false)
    {
        var color = Accent(dark, tone);
        using var scoped = ImRaii.PushColor(ImGuiCol.Button, color)
            .Push(ImGuiCol.ButtonHovered, Vector4.Lerp(color, Rgb(0xFFFFFF), 0.12f))
            .Push(ImGuiCol.ButtonActive, Vector4.Lerp(color, dark ? Rgb(0xFFFFFF) : Rgb(0x251E32), 0.12f));
        return small ? ImGui.SmallButton(label) : ImGui.Button(label);
    }

    public static ImRaii.ColorDisposable Tab(bool dark, bool playlist)
    {
        var color = Accent(dark, playlist ? ButtonTone.Teal : ButtonTone.Pink);
        return ImRaii.PushColor(ImGuiCol.Tab, color)
            .Push(ImGuiCol.TabHovered, Vector4.Lerp(color, Rgb(0xFFFFFF), 0.1f))
            .Push(ImGuiCol.TabActive, dark ? Rgb(0x80500A) : Rgb(0xFFCD66))
            .Push(ImGuiCol.TabUnfocused, color)
            .Push(ImGuiCol.TabUnfocusedActive, dark ? Rgb(0x70470B) : Rgb(0xEDD098));
    }

    public void Dispose()
    {
        spacing.Dispose();
        colors.Dispose();
    }
}
