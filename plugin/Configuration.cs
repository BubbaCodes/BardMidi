using Dalamud.Configuration;

namespace BardMidi;

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;
    public string PythonExecutable { get; set; } = "";
    public List<SavedPlaylist> Playlists { get; set; } = [];
    public bool AnnouncePlaylist { get; set; } = true;
    public bool DarkTheme { get; set; }
    public float WindowOpacity { get; set; } = 0.94f;
}
