using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace SharpAstro.AppShell;

/// <summary>
/// What <see cref="DesktopSettings.StartWatching"/> returns: disposing it stops the hidden window and joins its
/// thread. Off Windows (or if the window could not be made) it is a no-op and <see cref="Reason"/> says why.
/// </summary>
public sealed class DesktopSettingsWatcher : IDisposable
{
    private readonly DesktopSettingsWindow? _window;
    private int _disposed;

    internal DesktopSettingsWatcher(DesktopSettingsWindow? window, string? reason)
    {
        _window = window;
        Reason = reason;
    }

    /// <summary>Why nothing is being watched; null while the watcher window runs.</summary>
    public string? Reason { get; }

    /// <summary>Whether the hidden window is running.</summary>
    public bool IsRunning => _window is not null && Volatile.Read(ref _disposed) == 0;

    /// <summary>
    /// Stops the window and joins its thread with a deadline. Idempotent. Do not call it from inside a
    /// <see cref="DesktopSettings.Changed"/> handler: that runs on the watcher thread, which would join itself.
    /// </summary>
    public void Dispose()
    {
        Volatile.Write(ref _disposed, 1);
        // _window is only ever set on Windows; the guard tells the platform analyzer so.
        if (OperatingSystem.IsWindows())
        {
            _window?.Dispose();
        }
    }
}

/// <summary>
/// A never-shown top-level window on its own thread, blocking in GetMessage (never polling), that forwards
/// WM_SETTINGCHANGE and WM_DWMCOLORIZATIONCOLORCHANGED to a <see cref="DesktopSettingsCore"/>. A top-level window,
/// not a message-only one: message-only (HWND_MESSAGE) windows receive no broadcasts. Changed is raised on this thread.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe partial class DesktopSettingsWindow : IDisposable
{
    private const uint WmClose = 0x0010;
    private const uint WmDestroy = 0x0002;
    private static readonly TimeSpan StartDeadline = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan StopDeadline = TimeSpan.FromSeconds(5);

    private static readonly ConcurrentDictionary<nint, DesktopSettingsCore> Targets = new();

    private readonly DesktopSettingsCore _core;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new(false);
    private nint _hwnd;
    private string? _failure;
    private int _disposed;

    private DesktopSettingsWindow(DesktopSettingsCore core)
    {
        _core = core;
        _thread = new Thread(Run) { IsBackground = true, Name = "AppShell DesktopSettings window" };
    }

    /// <summary>The window's HWND (for tests that send it messages).</summary>
    internal nint Handle => _hwnd;

    /// <summary>Whether the watcher thread is still alive.</summary>
    internal bool ThreadAlive => _thread.IsAlive;

    /// <summary>Starts the window over <paramref name="core"/>; returns once it exists, or null and a reason.</summary>
    internal static DesktopSettingsWindow? Start(DesktopSettingsCore core, out string? reason)
    {
        var w = new DesktopSettingsWindow(core);
        w._thread.Start();
        if (!w._ready.Wait(StartDeadline))
        {
            // The thread may still make its window later; mark it disposed so it closes itself at once.
            Interlocked.Exchange(ref w._disposed, 1);
            if (w._hwnd != 0)
            {
                PostMessageW(w._hwnd, WmClose, 0, 0);
            }
            reason = "the watcher window did not start in time";
            return null;
        }
        if (w._hwnd == 0)
        {
            reason = w._failure ?? "the watcher window could not be created";
            return null;
        }
        reason = null;
        return w;
    }

    private void Run()
    {
        var className = "SharpAstro.AppShell.Settings." + Guid.NewGuid().ToString("N");
        var registered = false;
        var hInstance = GetModuleHandleW(null);
        try
        {
            fixed (char* name = className)
            {
                var wc = new WndClassEx
                {
                    cbSize = (uint)sizeof(WndClassEx),
                    lpfnWndProc = (nint)(delegate* unmanaged<nint, uint, nint, nint, nint>)&WndProc,
                    hInstance = hInstance,
                    lpszClassName = name,
                };
                if (RegisterClassExW(in wc) == 0)
                {
                    _failure = "RegisterClassExW failed (" + Marshal.GetLastWin32Error() + ")";
                    return;
                }
                registered = true;

                // A plain top-level window, never shown.
                var hwnd = CreateWindowExW(0, name, name, 0, 0, 0, 0, 0, 0, 0, hInstance, 0);
                if (hwnd == 0)
                {
                    _failure = "CreateWindowExW failed (" + Marshal.GetLastWin32Error() + ")";
                    UnregisterClassW(name, hInstance);
                    return;
                }
                Targets[hwnd] = _core;
                Volatile.Write(ref _hwnd, hwnd);
            }
        }
        finally
        {
            _ready.Set();
        }
        if (_hwnd == 0)
        {
            return;
        }
        if (Volatile.Read(ref _disposed) != 0)
        {
            // Start gave up waiting before the window existed: close it now, the loop below then ends.
            PostMessageW(_hwnd, WmClose, 0, 0);
        }

        try
        {
            // Blocks in GetMessage: no polling. Returns 0 on WM_QUIT, -1 on error.
            while (GetMessageW(out var msg, 0, 0, 0) > 0)
            {
                DispatchMessageW(in msg);
            }
        }
        finally
        {
            Targets.TryRemove(_hwnd, out _);
            if (registered)
            {
                fixed (char* name = className)
                {
                    UnregisterClassW(name, hInstance);
                }
            }
        }
    }

    [UnmanagedCallersOnly]
    private static nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        try
        {
            if (msg == DesktopSettingsCore.WmSettingChange || msg == DesktopSettingsCore.WmDwmColorizationColorChanged)
            {
                if (Targets.TryGetValue(hwnd, out var core))
                {
                    core.OnWindowMessage(msg, wParam, lParam);
                }
            }
            else if (msg == WmClose)
            {
                DestroyWindow(hwnd);
                return 0;
            }
            else if (msg == WmDestroy)
            {
                PostQuitMessage(0);
                return 0;
            }
        }
        catch (Exception)
        {
            // An exception must not unwind into native code; a subscriber's failure costs only its own update.
        }
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    /// <summary>Posts WM_CLOSE and joins the thread with a deadline. Idempotent.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }
        if (_hwnd != 0)
        {
            PostMessageW(_hwnd, WmClose, 0, 0);
        }
        _thread.Join(StopDeadline);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WndClassEx
    {
        public uint cbSize;
        public uint style;
        public nint lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public nint hInstance;
        public nint hIcon;
        public nint hCursor;
        public nint hbrBackground;
        public char* lpszMenuName;
        public char* lpszClassName;
        public nint hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public nint hwnd;
        public uint message;
        public nuint wParam;
        public nint lParam;
        public uint time;
        public int x;
        public int y;
    }

    // LibraryImport, not DllImport: source-generated marshalling, AOT-clean.
    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint GetModuleHandleW(string? name);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial ushort RegisterClassExW(in WndClassEx wc);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnregisterClassW(char* name, nint hInstance);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nint CreateWindowExW(uint exStyle, char* className, char* windowName, uint style,
        int x, int y, int w, int h, nint parent, nint menu, nint hInstance, nint param);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    private static partial nint DefWindowProcW(nint hwnd, uint msg, nint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    private static partial int GetMessageW(out Msg msg, nint hwnd, uint min, uint max);

    [LibraryImport("user32.dll")]
    private static partial nint DispatchMessageW(in Msg msg);

    [LibraryImport("user32.dll")]
    private static partial void PostQuitMessage(int code);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessageW(nint hwnd, uint msg, nint wParam, nint lParam);
}
