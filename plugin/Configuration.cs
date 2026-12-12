using Dalamud.Configuration;

namespace BardMidi;

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;
    public string PythonExecutable { get; set; } = "";
    public List<SavedPlaylist> Playlists { get; set; } = [];
    public bool AnnouncePlaylist { get; set; } = true;
}
