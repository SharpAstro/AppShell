using System.Runtime.InteropServices;

namespace SharpAstro.AppShell;

/// <summary>Which desktop settings a <see cref="DesktopSettings.Changed"/> event says changed.</summary>
[Flags]
public enum DesktopSettingsChange
{
    /// <summary>Nothing changed; never raised.</summary>
    None = 0,

    /// <summary>The accent ramp (or the reason there is none) changed.</summary>
    Accent = 1,

    /// <summary>The light/dark app mode (or its reason) changed.</summary>
    Mode = 2,

    /// <summary>The Text size factor (or its reason) changed.</summary>
    TextScale = 4,
}

/// <summary>Arguments of <see cref="DesktopSettings.Changed"/>.</summary>
/// <param name="Changed">What changed; never <see cref="DesktopSettingsChange.None"/>.</param>
public sealed record DesktopSettingsChangedEventArgs(DesktopSettingsChange Changed);

/// <summary>One immutable reading of accent, mode and text scale, with the reason for each fallback.</summary>
internal sealed record DesktopSnapshot(
    AccentRamp? Ramp,
    string? AccentReason,
    AppMode Mode,
    string? ModeReason,
    float Factor,
    string? TextScaleReason);

/// <summary>
/// The testable core of <see cref="DesktopSettings"/>: built over three sources, so a test injects fakes and no
/// registry is read. Holds one immutable <see cref="DesktopSnapshot"/>, swapped atomically; reads take no lock.
/// </summary>
internal sealed class DesktopSettingsCore
{
    internal const uint WmSettingChange = 0x001A;
    internal const uint WmDwmColorizationColorChanged = 0x0320;
    internal const string ImmersiveColorSet = "ImmersiveColorSet";

    // Text size changes arrive as WM_SETTINGCHANGE with wParam SPI_SETNONCLIENTMETRICS (0x2A, lParam may be null) and
    // with lParam "WindowMetrics"; Windows never sends "TextScaleFactor". Captured on Windows 11 Pro 26300 win-arm64,
    // 2026-12-09 (issue #16): Text size 100->125 sends a burst of seven WM_SETTINGCHANGE, among them wParam 0x2A with a
    // null lParam and with "WindowMetrics". The registry already reads the new value at the first message; the
    // compare-and-swap makes the burst raise once. Mode and accent both arrive as "ImmersiveColorSet";
    // WM_DWMCOLORIZATIONCOLORCHANGED (0x0320) covers the accent only.
    internal const nint SpiSetNonClientMetrics = 0x2A;
    internal const string WindowMetrics = "WindowMetrics";

    private readonly IAccentSource _accent;
    private readonly IAppModeSource _mode;
    private readonly ITextScaleSource _text;
    private readonly object _writers = new();
    private DesktopSnapshot _current;

    internal DesktopSettingsCore(IAccentSource accent, IAppModeSource mode, ITextScaleSource text)
    {
        _accent = accent;
        _mode = mode;
        _text = text;
        _current = ReadAll();
    }

    /// <summary>
    /// Raised synchronously on the caller's thread, once per message that changed something, outside the writer lock.
    /// </summary>
    internal event EventHandler<DesktopSettingsChangedEventArgs>? Changed;

    /// <summary>The latest snapshot.</summary>
    internal DesktopSnapshot Current => Volatile.Read(ref _current);

    private DesktopSnapshot ReadAll()
    {
        var (ramp, accentReason) = AccentResolver.Resolve(_accent);
        var (mode, modeReason) = AppModeResolver.Resolve(_mode);
        var (factor, textReason) = TextScaleResolver.Resolve(_text);
        return new DesktopSnapshot(ramp, accentReason, mode, modeReason, factor, textReason);
    }

    /// <summary>
    /// The one rule for which messages may need a read: WM_DWMCOLORIZATIONCOLORCHANGED, and WM_SETTINGCHANGE with a
    /// non-zero lParam or wParam SPI_SETNONCLIENTMETRICS. Every other message is dropped without touching a source,
    /// by <see cref="DesktopSettings.OnWindowMessage"/> before the core is made and by
    /// <see cref="OnWindowMessage"/>.
    /// </summary>
    internal static bool MayNeedRead(uint msg, nint wParam, nint lParam)
        => msg == WmDwmColorizationColorChanged
            || (msg == WmSettingChange && (lParam != 0 || wParam == SpiSetNonClientMetrics));

    /// <summary>
    /// The areas one message asks to re-read, OR-ed: WM_DWMCOLORIZATIONCOLORCHANGED adds Accent; for WM_SETTINGCHANGE,
    /// wParam SPI_SETNONCLIENTMETRICS adds TextScale, and a non-zero lParam is read as a string as well and adds its
    /// own ("ImmersiveColorSet": Accent and Mode; "WindowMetrics": TextScale).
    /// </summary>
    internal static DesktopSettingsChange AreasOf(uint msg, nint wParam, nint lParam)
    {
        if (!MayNeedRead(msg, wParam, lParam))
        {
            return DesktopSettingsChange.None;
        }
        if (msg == WmDwmColorizationColorChanged)
        {
            return DesktopSettingsChange.Accent;
        }

        var areas = wParam == SpiSetNonClientMetrics ? DesktopSettingsChange.TextScale : DesktopSettingsChange.None;
        if (lParam != 0)
        {
            switch (Marshal.PtrToStringUni(lParam))
            {
                case ImmersiveColorSet:
                    areas |= DesktopSettingsChange.Accent | DesktopSettingsChange.Mode;
                    break;
                case WindowMetrics:
                    areas |= DesktopSettingsChange.TextScale;
                    break;
            }
        }
        return areas;
    }

    /// <summary>Handles one window message; lParam may be 0 and is only read as a string when it is not.</summary>
    internal DesktopSettingsChange OnWindowMessage(uint msg, nint wParam, nint lParam)
    {
        var areas = AreasOf(msg, wParam, lParam);
        if (areas == DesktopSettingsChange.None)
        {
            return DesktopSettingsChange.None;
        }

        DesktopSettingsChange changed;
        DesktopSnapshot next;
        // Writers are serialized: read, compute, swap and the decision to raise happen under one lock, so two threads
        // feeding one broadcast raise one event and never lose each other's area. Reads stay lock-free.
        lock (_writers)
        {
            var old = Current;
            next = old;
            if (areas.HasFlag(DesktopSettingsChange.Accent))
            {
                var (ramp, reason) = AccentResolver.Resolve(_accent);
                next = next with { Ramp = ramp, AccentReason = reason };
            }
            if (areas.HasFlag(DesktopSettingsChange.Mode))
            {
                var (mode, reason) = AppModeResolver.Resolve(_mode);
                next = next with { Mode = mode, ModeReason = reason };
            }
            if (areas.HasFlag(DesktopSettingsChange.TextScale))
            {
                var (factor, reason) = TextScaleResolver.Resolve(_text);
                next = next with { Factor = factor, TextScaleReason = reason };
            }

            changed = DesktopSettingsChange.None;
            if (!Equals(old.Ramp, next.Ramp) || old.AccentReason != next.AccentReason)
            {
                changed |= DesktopSettingsChange.Accent;
            }
            if (old.Mode != next.Mode || old.ModeReason != next.ModeReason)
            {
                changed |= DesktopSettingsChange.Mode;
            }
            if (old.Factor != next.Factor || old.TextScaleReason != next.TextScaleReason)
            {
                changed |= DesktopSettingsChange.TextScale;
            }
            if (changed == DesktopSettingsChange.None)
            {
                return changed;
            }

            Volatile.Write(ref _current, next);
        }

        Changed?.Invoke(this, new DesktopSettingsChangedEventArgs(changed));
        return changed;
    }
}

/// <summary>
/// Follows desktop setting changes live. An app's message loop feeds <see cref="OnWindowMessage"/> (with SDL3:
/// <c>SDL_SetWindowsMessageHook</c>, passing the MSG's message, wParam and lParam); it re-reads only the affected
/// settings, swaps one immutable snapshot that <see cref="DesktopAccent"/>, <see cref="DesktopAppearance"/> and
/// <see cref="DesktopTextScale"/> read, and raises <see cref="Changed"/> once, naming what changed. Handled:
/// WM_SETTINGCHANGE (0x001A) with lParam "ImmersiveColorSet" (light/dark mode and accent) or "WindowMetrics" / wParam
/// SPI_SETNONCLIENTMETRICS (Text size), and WM_DWMCOLORIZATIONCOLORCHANGED (0x0320) (accent). Nothing polls;
/// without the feed the values stay those read at first use.
/// </summary>
public static class DesktopSettings
{
    private static readonly Lazy<DesktopSettingsCore> Core = new(CreateCore);

    /// <summary>Raised synchronously on the thread that fed the message, once per message that changed something.</summary>
    public static event EventHandler<DesktopSettingsChangedEventArgs>? Changed;

    internal static DesktopSnapshot Current => Core.Value.Current;

    private static DesktopSettingsCore CreateCore()
    {
        var core = new DesktopSettingsCore(new RegistryAccentSource(), new RegistryAppModeSource(), new RegistryTextScaleSource());
        core.Changed += (_, e) => Changed?.Invoke(null, e);
        return core;
    }

    /// <summary>
    /// For apps with no message hook: starts a hidden, never-shown top-level window on its own thread that blocks in
    /// GetMessage and feeds WM_SETTINGCHANGE and WM_DWMCOLORIZATIONCOLORCHANGED to <see cref="OnWindowMessage"/>.
    /// <see cref="Changed"/> is then raised on that watcher thread, not the UI thread; do not Dispose from inside a
    /// Changed handler (it would join its own thread until the deadline). Dispose the result to stop it;
    /// it posts WM_CLOSE and joins the thread with a deadline, and is idempotent. Off Windows, or if the window cannot
    /// be made, it returns a no-op watcher whose <see cref="DesktopSettingsWatcher.Reason"/> says why.
    /// </summary>
    public static DesktopSettingsWatcher StartWatching()
    {
        if (!OperatingSystem.IsWindows())
        {
            return new DesktopSettingsWatcher(null, "not Windows: there is no desktop settings broadcast to watch");
        }
        return StartWatchingWindows();
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static DesktopSettingsWatcher StartWatchingWindows()
    {
        try
        {
            var window = DesktopSettingsWindow.Start(Core.Value, out var reason);
            return new DesktopSettingsWatcher(window, reason);
        }
        catch (Exception ex)
        {
            return new DesktopSettingsWatcher(null, ex.Message);
        }
    }

    /// <summary>
    /// Feeds one window message. Any other message, and a WM_SETTINGCHANGE with a zero lParam and a wParam other than
    /// SPI_SETNONCLIENTMETRICS (0x2A, which Windows sends with a null lParam for Text size), is ignored without a
    /// read; the first WM_SETTINGCHANGE with any string still takes the first reading, as first use does.
    /// </summary>
    /// <param name="msg">The message id.</param>
    /// <param name="wParam">The message's wParam.</param>
    /// <param name="lParam">The message's lParam; for WM_SETTINGCHANGE a pointer to a UTF-16 string, or 0.</param>
    public static void OnWindowMessage(uint msg, nint wParam, nint lParam)
    {
        Feed(msg, wParam, lParam, static () => Core.Value);
    }

    /// <summary>
    /// <see cref="OnWindowMessage"/> over a given core: <paramref name="core"/> is called only for a message
    /// <see cref="DesktopSettingsCore.MayNeedRead"/> lets through, so a test proves the filter with a fake and never
    /// touches the real registry.
    /// </summary>
    internal static void Feed(uint msg, nint wParam, nint lParam, Func<DesktopSettingsCore> core)
    {
        if (!DesktopSettingsCore.MayNeedRead(msg, wParam, lParam))
        {
            return;
        }
        core().OnWindowMessage(msg, wParam, lParam);
    }
}
