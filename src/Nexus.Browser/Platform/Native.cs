using System.Runtime.InteropServices;

namespace Nexus.Browser.Platform;

internal static partial class Native
{
    public const int WM_NCHITTEST = 0x84, WM_NCMOUSELEAVE = 0x2A2,
        WM_NCLBUTTONDOWN = 0xA1, WM_NCLBUTTONUP = 0xA2;
    public const int HTMAXBUTTON = 9;

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int SetCurrentProcessExplicitAppUserModelID(string appId);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool AllowSetForegroundWindow(int processId);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetForegroundWindow(IntPtr window);

    [LibraryImport("user32.dll")]
    private static partial short GetAsyncKeyState(int virtualKey);

    /// <summary>Also true for a key pressed and released since the last check, so a quick tap is not missed.</summary>
    public static bool IsKeyDown(int virtualKey) => GetAsyncKeyState(virtualKey) != 0;

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetricsForDpi(int index, uint dpi);

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(IntPtr window);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(IntPtr window, int attribute, in int value, int size);

    [LibraryImport("shell32.dll")]
    private static partial int SHGetKnownFolderPath(in Guid id, uint flags, IntPtr token, out IntPtr path);

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile, TotalVirtual, AvailableVirtual, AvailableExtended;
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalMemoryStatusEx(ref MemoryStatus status);

    /// <summary>Physical memory in use, percent.</summary>
    public static uint MemoryLoad()
    {
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref status) ? status.Load : 0;
    }

    public static void SetDarkFrame(IntPtr window, bool dark) =>
        DwmSetWindowAttribute(window, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, dark ? 1 : 0, sizeof(int));

    /// <summary>How far a maximized window extends past the top of the screen, in WPF units.</summary>
    public static double MaximizedOverhang(IntPtr window)
    {
        var dpi = GetDpiForWindow(window);
        if (dpi == 0) return 8;
        return (GetSystemMetricsForDpi(33 /* SM_CYFRAME */, dpi) + GetSystemMetricsForDpi(92 /* SM_CXPADDEDBORDER */, dpi)) * 96.0 / dpi;
    }

    public static string DownloadsFolder()
    {
        var id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        var result = SHGetKnownFolderPath(id, 0, IntPtr.Zero, out var pointer);
        try
        {
            if (result == 0 && Marshal.PtrToStringUni(pointer) is { } path) return path;
        }
        finally { Marshal.FreeCoTaskMem(pointer); }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }
}
