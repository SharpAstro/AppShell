using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;

namespace SharpAstro.AppShell;

/// <summary>Where the raw TextScaleFactor value comes from: the value, or the reason there is none. A test fakes it.</summary>
internal interface ITextScaleSource
{
    (object? Value, string? Reason) Read();
}

/// <summary>The Windows registry's TextScaleFactor; a reason, never an exception, elsewhere or when it cannot be read.</summary>
internal sealed class RegistryTextScaleSource : ITextScaleSource
{
    private const string KeyPath = @"Software\Microsoft\Accessibility";

    public (object? Value, string? Reason) Read()
    {
        if (!OperatingSystem.IsWindows())
        {
            return (null, "the desktop publishes no text scale here (not Windows)");
        }
        try
        {
            return ReadWindows();
        }
        catch (Exception ex)
        {
            return (null, $"the text scale could not be read ({ex.GetType().Name}: {ex.Message})");
        }
    }

    [SupportedOSPlatform("windows")]
    private static (object? Value, string? Reason) ReadWindows()
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(KeyPath);
        return key?.GetValue("TextScaleFactor") is { } value
            ? (value, null)
            : (null, @"HKCU Software\Microsoft\Accessibility\TextScaleFactor has no value (Text size is at its default)");
    }
}

/// <summary>Turns a source's answer into a factor or a reason. No static constructor, so a test calling it reads no registry.</summary>
internal static class TextScaleResolver
{
    internal const int MinPercent = 100;
    internal const int MaxPercent = 225;

    /// <summary>
    /// A DWORD percent 100-225 becomes n/100. Anything else is refused, not clamped: factor 1.0 with a reason naming the
    /// value (a missing value, another type, a number outside 100-225, or a throwing source).
    /// </summary>
    internal static (float Factor, string? Reason) Resolve(ITextScaleSource source)
    {
        try
        {
            var (value, reason) = source.Read();
            if (value is null)
            {
                return (1f, reason ?? "no text scale value");
            }
            if (value is not int n)
            {
                return (1f, $"the text scale value is a {value.GetType().Name}, expected a DWORD");
            }
            return n is >= MinPercent and <= MaxPercent
                ? (n / 100f, null)
                : (1f, $"the text scale value is {n}, outside {MinPercent}-{MaxPercent}; refused, not clamped");
        }
        catch (Exception ex)
        {
            return (1f, $"the text scale could not be read ({ex.GetType().Name}: {ex.Message})");
        }
    }
}

/// <summary>
/// The desktop's Text size setting (Settings, Accessibility), opt-in: nothing here applies it. An app multiplies its own
/// base font size by <see cref="Factor"/>. The latest <see cref="DesktopSettings"/> snapshot: read on first use
/// (touch it at startup, e.g. with <see cref="LogOnce(Action{string})"/>), and it follows changes made in Windows
/// settings live when the app feeds <see cref="DesktopSettings.OnWindowMessage"/> (e.g. from
/// SDL_SetWindowsMessageHook).
/// <see cref="Factor"/> is 1.0 to 2.25 (Windows publishes 100-225 percent);
/// where none is published, or the value is outside that range (refused, not clamped), it is 1.0 and
/// <see cref="Reason"/> says why.
/// </summary>
public static class DesktopTextScale
{
    private static int _logged;

    /// <summary>The desktop's text scale factor, 1.0-2.25, the latest reading; 1.0 when none is published.</summary>
    public static float Factor => DesktopSettings.Current.Factor;

    /// <summary>Why the factor is the 1.0 fallback; null when the desktop published one.</summary>
    public static string? Reason => DesktopSettings.Current.TextScaleReason;

    /// <summary>Says once, why there is no desktop text scale; nothing when there is one.</summary>
    /// <param name="log">Where the line goes (an app's own log).</param>
    public static void LogOnce(Action<string> log)
    {
        LogSink.Require(log);
        var reason = DesktopSettings.Current.TextScaleReason;
        if (reason is not null && Interlocked.Exchange(ref _logged, 1) == 0)
        {
            log($"no desktop text scale: {reason}");
        }
    }

    /// <summary>Says once, why there is no desktop text scale; nothing when there is one.</summary>
    /// <param name="logger">The logger the line goes to, at information level.</param>
    public static void LogOnce(ILogger logger)
    {
        LogOnce(LogSink.From(logger));
    }
}
