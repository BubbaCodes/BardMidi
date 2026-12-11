using System.Runtime.InteropServices;

namespace BardMidi;

public static unsafe class SongFilePicker
{
    private const uint InitDialog = 0x0110;
    private const uint CloseWindow = 0x0010;
    private const string Filter =
        "Supported songs (*.mid;*.midi;*.wav;*.flac;*.ogg;*.mp3)\0*.mid;*.midi;*.wav;*.flac;*.ogg;*.mp3\0" +
        "Audio files (*.wav;*.flac;*.ogg;*.mp3)\0*.wav;*.flac;*.ogg;*.mp3\0" +
        "MIDI files (*.mid;*.midi)\0*.mid;*.midi\0\0";

    public static Task<string?> Pick(nint owner, CancellationToken token)
    {
        if (token.IsCancellationRequested)
            return Task.FromCanceled<string?>(token);
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("The native song picker requires Windows.");
        var result = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                token.ThrowIfCancellationRequested();
                var path = Show(owner, token);
                token.ThrowIfCancellationRequested();
                result.TrySetResult(path);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                result.TrySetCanceled(token);
            }
            catch (Exception error)
            {
                result.TrySetException(error);
            }
        }) { IsBackground = true, Name = "BardMidi song picker" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return result.Task;
    }

    private static string? Show(nint owner, CancellationToken token)
    {
        nint window = 0;
        using var cancellation = token.Register(() =>
        {
            var dialog = Volatile.Read(ref window);
            if (dialog != 0)
                PostMessageW(dialog, CloseWindow, 0, 0);
        });
        DialogHook hook = (child, message, _, _) =>
        {
            if (message == InitDialog)
            {
                var dialog = GetParent(child);
                Interlocked.Exchange(ref window, dialog);
                if (token.IsCancellationRequested)
                    PostMessageW(dialog, CloseWindow, 0, 0);
            }
            return 0;
        };
        var buffer = new char[32768];
        fixed (char* file = buffer, filter = Filter, title = "Upload Song - Select audio or MIDI")
        {
            var dialog = new OpenFileName
            {
                Size = (uint)Marshal.SizeOf<OpenFileName>(),
                Owner = owner,
                Filter = filter,
                FilterIndex = 1,
                File = file,
                MaxFile = (uint)buffer.Length,
                Title = title,
                // Explorer layout, existing file/path, no current-directory changes, cancellable hook.
                Flags = 0x00080000 | 0x00001000 | 0x00000800 | 0x00000008 | 0x00000020,
                Hook = Marshal.GetFunctionPointerForDelegate(hook),
            };
            var selected = GetOpenFileNameW(ref dialog) != 0;
            var error = selected ? 0u : CommDlgExtendedError();
            Interlocked.Exchange(ref window, 0);
            GC.KeepAlive(hook);
            token.ThrowIfCancellationRequested();
            if (!selected && error != 0)
                throw new InvalidOperationException($"Windows song picker failed (0x{error:X}).");
            return selected ? new string(file) : null;
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nuint DialogHook(nint window, uint message, nuint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct OpenFileName
    {
        public uint Size;
        public nint Owner;
        public nint Instance;
        public char* Filter;
        public nint CustomFilter;
        public uint MaxCustomFilter;
        public uint FilterIndex;
        public char* File;
        public uint MaxFile;
        public nint FileTitle;
        public uint MaxFileTitle;
        public nint InitialDirectory;
        public char* Title;
        public uint Flags;
        public ushort FileOffset;
        public ushort FileExtension;
        public nint DefaultExtension;
        public nint CustomData;
        public nint Hook;
        public nint TemplateName;
        public nint Reserved;
        public uint ReservedValue;
        public uint FlagsEx;
    }

    [DllImport("comdlg32.dll", ExactSpelling = true)]
    private static extern int GetOpenFileNameW(ref OpenFileName file);

    [DllImport("comdlg32.dll", ExactSpelling = true)]
    private static extern uint CommDlgExtendedError();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetParent(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int PostMessageW(nint window, uint message, nuint wParam, nint lParam);
}
