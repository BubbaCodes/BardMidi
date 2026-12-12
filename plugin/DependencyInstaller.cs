using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;

namespace BardMidi;

public sealed record DependencyCheck(bool IsReady, string Details);

public sealed class DependencyInstaller(string directory)
{
    private const string UvUrl =
        "https://github.com/astral-sh/uv/releases/download/0.13.14/uv-x86_64-pc-windows-msvc.zip";
    private const string UvHash =
        "6590eab7ee7abf178b34ac8213e3b9ecff61c79c04a4f84cc381481cd0269113";
    private const string ReadyMarker = "BARDMIDI_DEPENDENCIES_READY";
    private const string VerifyScript =
        "import sys,struct,bardmidi,mido,librosa,numpy,soundfile;" +
        "from importlib.metadata import version;from bardmidi.library import SongLibrary;" +
        "assert sys.version_info >= (3,12), 'Python 3.12+ is required';" +
        "assert struct.calcsize('P') == 8, '64-bit Python is required';" +
        "assert version('bardmidi') == '0.3.0', 'BardMidi engine 0.3.0 is required';" +
        "assert callable(librosa.pyin);print('" + ReadyMarker + "')";

    public static async Task<DependencyCheck> Verify(string python, CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(python) || !File.Exists(python))
            return new DependencyCheck(false, "Python is not configured. Download dependencies or set its full path.");
        var result = await ExternalProcess.Run(python, ["-c", VerifyScript], token).ConfigureAwait(false);
        if (result.ExitCode != 0)
            return new DependencyCheck(false,
                $"Dependencies are not ready: {(string.IsNullOrWhiteSpace(result.Error) ? result.Output : result.Error)}");
        if (result.Output.Trim() != ReadyMarker)
            throw new InvalidOperationException("Dependency verification returned an unexpected response.");
        return new DependencyCheck(true, "Python, the BardMidi engine and all audio dependencies are verified.");
    }

    public async Task<string> Install(CancellationToken token)
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitOperatingSystem)
            throw new PlatformNotSupportedException("Automatic setup requires 64-bit Windows.");
        var root = Path.GetFullPath(directory);
        var environmentPath = Path.Combine(root, "engine");
        var python = Path.Combine(environmentPath, "Scripts", "python.exe");
        var existing = await Verify(python, token).ConfigureAwait(false);
        if (existing.IsReady)
            return python;
        Directory.CreateDirectory(root);
        var staging = Path.Combine(root, $"download-{Guid.NewGuid():N}");
        Directory.CreateDirectory(staging);
        try
        {
            using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("BardMidi/0.3.0");
            var archivePath = Path.Combine(staging, "uv.zip");
            await Download(http, UvUrl, archivePath, UvHash, token).ConfigureAwait(false);
            var engineWheel = Path.Combine(staging, "bardmidi-0.3.0-py3-none-any.whl");
            await using (var source = typeof(DependencyInstaller).Assembly
                .GetManifestResourceStream("BardMidi.Engine.whl")
                ?? throw new InvalidOperationException("The plugin is missing its bundled conversion engine."))
            await using (var destination = File.Create(engineWheel))
                await source.CopyToAsync(destination, token).ConfigureAwait(false);
            var uv = Path.Combine(staging, "uv.exe");
            using (var archive = ZipFile.OpenRead(archivePath))
            {
                var executable = archive.GetEntry("uv.exe")
                    ?? throw new InvalidOperationException("The verified bootstrap archive has no uv.exe.");
                executable.ExtractToFile(uv);
            }
            var environment = new Dictionary<string, string>
            {
                ["UV_PYTHON_INSTALL_DIR"] = Path.Combine(root, "python"),
                ["UV_PYTHON_BIN_DIR"] = Path.Combine(root, "bin"),
                ["UV_CACHE_DIR"] = Path.Combine(root, "cache"),
                ["UV_NO_PROGRESS"] = "1",
            };
            var runtime = await ExternalProcess.Run(uv,
                ["python", "install", "3.12", "--no-bin", "--no-registry"], token, environment)
                .ConfigureAwait(false);
            runtime.EnsureSuccess("Downloading isolated Python");
            if (!File.Exists(python))
            {
                var venv = await ExternalProcess.Run(uv,
                    ["venv", "--python", "3.12", "--managed-python", "--allow-existing", environmentPath],
                    token, environment).ConfigureAwait(false);
                venv.EnsureSuccess("Creating the engine environment");
            }
            var packages = await ExternalProcess.Run(uv,
                ["pip", "install", "--python", python,
                    $"bardmidi[audio] @ {new Uri(engineWheel).AbsoluteUri}"],
                token, environment).ConfigureAwait(false);
            packages.EnsureSuccess("Installing conversion dependencies");
            var check = await Verify(python, token).ConfigureAwait(false);
            if (!check.IsReady)
                throw new InvalidOperationException(check.Details);
            return python;
        }
        finally
        {
            Directory.Delete(staging, recursive: true);
        }
    }

    private static async Task Download(
        HttpClient http, string url, string path, string expectedHash, CancellationToken token)
    {
        await using (var source = await http.GetStreamAsync(url, token).ConfigureAwait(false))
        await using (var destination = File.Create(path))
            await source.CopyToAsync(destination, token).ConfigureAwait(false);
        await using var saved = File.OpenRead(path);
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(saved, token).ConfigureAwait(false));
        if (!hash.Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
            throw new CryptographicException("Dependency download checksum failed. No bootstrap was executed.");
    }
}
