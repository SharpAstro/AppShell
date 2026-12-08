using System.Runtime.InteropServices;
using Shouldly;
using Xunit;

namespace SharpAstro.AppShell.Tests;

/// <summary>Real hidden window and thread: an integration test, out of the default run. Waits are on events with a deadline.</summary>
[Trait("Category", "Integration")]
public partial class DesktopSettingsWindowTests
{
    private sealed class Accent : IAccentSource
    {
        public byte First = 1;
        public (byte[]? Bytes, string? Reason) Read() { var b = new byte[32]; b[0] = First; return (b, null); }
    }

    private sealed class Mode : IAppModeSource
    {
        public (object? Value, string? Reason) Read() => (1, null);
    }

    private sealed class Text : ITextScaleSource
    {
        public (object? Value, string? Reason) Read() => (100, null);
    }

    [LibraryImport("user32.dll", EntryPoint = "SendMessageW")]
    private static partial nint SendMessage(nint hwnd, uint msg, nint wParam, nint lParam);

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task Setting_change_sent_to_the_watcher_window_raises_Changed_and_dispose_ends_the_thread()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "needs a Windows desktop to host the hidden window");

        var accent = new Accent();
        var core = new DesktopSettingsCore(accent, new Mode(), new Text());
        var raised = new TaskCompletionSource<DesktopSettingsChange>(TaskCreationOptions.RunContinuationsAsynchronously);
        core.Changed += (_, e) => raised.TrySetResult(e.Changed);

        var window = DesktopSettingsWindow.Start(core, out var reason);
        window.ShouldNotBeNull(reason);
        try
        {
            window.Handle.ShouldNotBe((nint)0);
            window.ThreadAlive.ShouldBeTrue();

            accent.First = 2;
            var p = Marshal.StringToHGlobalUni("ImmersiveColorSet");
            try
            {
                SendMessage(window.Handle, DesktopSettingsCore.WmSettingChange, 0, p);
            }
            finally
            {
                Marshal.FreeHGlobal(p);
            }

            var done = await Task.WhenAny(raised.Task, Task.Delay(TimeSpan.FromSeconds(10)));
            done.ShouldBe(raised.Task);
            raised.Task.Result.ShouldBe(DesktopSettingsChange.Accent);
        }
        finally
        {
            window.Dispose();
        }

        window.ThreadAlive.ShouldBeFalse();
        Should.NotThrow(window.Dispose);
    }
}
