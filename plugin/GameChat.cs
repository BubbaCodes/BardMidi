using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace BardMidi;

public static unsafe class GameChat
{
    public static void Say(string command)
    {
        if (!command.StartsWith("/say ", StringComparison.Ordinal) ||
            command.Any(char.IsControl) || System.Text.Encoding.UTF8.GetByteCount(command) > 450)
            throw new InvalidOperationException("Invalid playlist say announcement.");
        var module = UIModule.Instance();
        if (module == null)
            throw new InvalidOperationException("The game's chat interface is not ready.");
        var text = Utf8String.FromString(command);
        try { module->ProcessChatBoxEntry(text); }
        finally { text->Dtor(true); }
    }
}
