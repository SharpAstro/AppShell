using System.Runtime.InteropServices;
using Shouldly;
using Xunit;

namespace SharpAstro.AppShell.Tests;

/// <summary>The DesktopSettings core against fake sources and hand-built messages: no window, no registry, nothing waits.</summary>
public class DesktopSettingsTests
{
    private sealed class Accent(byte first) : IAccentSource
    {
        public byte First = first;
        public int Reads;
        public (byte[]? Bytes, string? Reason) Read()
        {
            Reads++;
            var b = new byte[32];
            b[0] = First;
            return (b, null);
        }
    }

    private sealed class Mode(int value) : IAppModeSource
    {
        public int Value = value;
        public int Reads;
        public (object? Value, string? Reason) Read() { Reads++; return (Value, null); }
    }

    private sealed class Text(int percent) : ITextScaleSource
    {
        public int Percent = percent;
        public int Reads;
        public (object? Value, string? Reason) Read() { Reads++; return (Percent, null); }
    }

    private static (DesktopSettingsCore Core, Accent A, Mode M, Text T, List<DesktopSettingsChange> Raised) Make()
    {
        var a = new Accent(1);
        var m = new Mode(1);
        var t = new Text(100);
        var core = new DesktopSettingsCore(a, m, t);
        var raised = new List<DesktopSettingsChange>();
        core.Changed += (_, e) => raised.Add(e.Changed);
        return (core, a, m, t, raised);
    }

    private static DesktopSettingsChange Send(DesktopSettingsCore core, uint msg, string? lParam, nint wParam = 0)
    {
        var p = lParam is null ? 0 : Marshal.StringToHGlobalUni(lParam);
        try
        {
            return core.OnWindowMessage(msg, wParam, p);
        }
        finally
        {
            if (p != 0) Marshal.FreeHGlobal(p);
        }
    }

    [Fact]
    public void Text_scale_message_rereads_and_raises_once()
    {
        var (core, a, m, t, raised) = Make();
        t.Percent = 150;
        Send(core, DesktopSettingsCore.WmSettingChange, "WindowMetrics");
        raised.ShouldBe([DesktopSettingsChange.TextScale]);
        core.Current.Factor.ShouldBe(1.5f);
        a.Reads.ShouldBe(1);
        m.Reads.ShouldBe(1);
        t.Reads.ShouldBe(2);
    }

    [Fact]
    public void Immersive_color_set_raises_mode()
    {
        var (core, _, m, _, raised) = Make();
        m.Value = 0;
        Send(core, DesktopSettingsCore.WmSettingChange, "ImmersiveColorSet");
        raised.ShouldBe([DesktopSettingsChange.Mode]);
        core.Current.Mode.ShouldBe(AppMode.Dark);
    }

    [Fact]
    public void Immersive_color_set_raises_accent()
    {
        var (core, a, _, _, raised) = Make();
        a.First = 9;
        Send(core, DesktopSettingsCore.WmSettingChange, "ImmersiveColorSet");
        raised.ShouldBe([DesktopSettingsChange.Accent]);
        core.Current.Ramp!.Light3.R.ShouldBe((byte)9);
    }

    [Fact]
    public void Immersive_color_set_raises_both_in_one_event()
    {
        var (core, a, m, _, raised) = Make();
        a.First = 9;
        m.Value = 0;
        Send(core, DesktopSettingsCore.WmSettingChange, "ImmersiveColorSet");
        raised.ShouldBe([DesktopSettingsChange.Accent | DesktopSettingsChange.Mode]);
    }

    [Fact]
    public void Dwm_colorization_raises_accent_and_rereads_only_it()
    {
        var (core, a, m, t, raised) = Make();
        a.First = 7;
        core.OnWindowMessage(DesktopSettingsCore.WmDwmColorizationColorChanged, 0, 0);
        raised.ShouldBe([DesktopSettingsChange.Accent]);
        m.Reads.ShouldBe(1);
        t.Reads.ShouldBe(1);
    }

    [Fact]
    public void Unchanged_reread_raises_nothing()
    {
        var (core, a, _, _, raised) = Make();
        Send(core, DesktopSettingsCore.WmSettingChange, "ImmersiveColorSet").ShouldBe(DesktopSettingsChange.None);
        Send(core, DesktopSettingsCore.WmSettingChange, "WindowMetrics").ShouldBe(DesktopSettingsChange.None);
        core.OnWindowMessage(DesktopSettingsCore.WmDwmColorizationColorChanged, 0, 0);
        raised.ShouldBeEmpty();
        a.Reads.ShouldBe(3);
    }

    private const uint W = DesktopSettingsCore.WmSettingChange;

    // Issue #16, first capture (100 -> 125): the null-lParam 0x2A first, WindowMetrics fifth.
    private static readonly (string? LParam, nint WParam)[] Burst100To125 =
    [
        (null, 0x2A), ("WindowsThemeElement", 0), ("", 0x1023), ("", 0x18), ("WindowMetrics", 0x2A), ("", 0xD), ("", 0x22),
    ];

    // Issue #16, second capture (125 -> 100): another order, WindowMetrics last.
    private static readonly (string? LParam, nint WParam)[] Burst125To100 =
    [
        (null, 0x2A), ("WindowsThemeElement", 0), ("", 0x1023), ("", 0x22), ("", 0xD), ("", 0x18), ("WindowMetrics", 0x2A),
    ];

    private static void ShouldRaiseTextScaleOnce((string? LParam, nint WParam)[] burst, int fromPercent, int toPercent)
    {
        var (core, _, _, t, raised) = Make();
        if (fromPercent != t.Percent)
        {
            t.Percent = fromPercent;
            Send(core, W, "WindowMetrics", 0x2A);
            raised.Clear();
        }
        t.Percent = toPercent;
        foreach (var (l, w) in burst) Send(core, W, l, w);
        raised.ShouldBe([DesktopSettingsChange.TextScale]);
        core.Current.Factor.ShouldBe(toPercent / 100f);
        foreach (var (l, w) in burst) Send(core, W, l, w);
        raised.Count.ShouldBe(1);
    }

    [Fact]
    public void Issue16_first_capture_100_to_125_raises_text_scale_once_then_nothing()
        => ShouldRaiseTextScaleOnce(Burst100To125, 100, 125);

    [Fact]
    public void Issue16_second_capture_125_to_100_raises_text_scale_once_then_nothing()
        => ShouldRaiseTextScaleOnce(Burst125To100, 125, 100);

    [Fact]
    public void Issue16_bursts_do_not_depend_on_message_order()
    {
        // WindowMetrics first, then the rest; and the null-lParam 0x2A message removed.
        ShouldRaiseTextScaleOnce([.. Burst125To100.Reverse()], 125, 100);
        ShouldRaiseTextScaleOnce([.. Burst125To100.Where(m => m.LParam is not null)], 125, 100);
        ShouldRaiseTextScaleOnce([.. Burst100To125.Reverse()], 100, 125);
        ShouldRaiseTextScaleOnce([.. Burst100To125.Where(m => m.LParam is not null)], 100, 125);
    }

    [Fact]
    public void Spi_setnonclientmetrics_with_null_lparam_raises_text_scale()
    {
        var (core, _, _, t, raised) = Make();
        t.Percent = 125;
        Send(core, DesktopSettingsCore.WmSettingChange, null, 0x2A).ShouldBe(DesktopSettingsChange.TextScale);
        raised.ShouldBe([DesktopSettingsChange.TextScale]);
    }

    [Fact]
    public void Window_metrics_with_zero_wparam_raises_text_scale()
    {
        var (core, _, _, t, _) = Make();
        t.Percent = 150;
        Send(core, DesktopSettingsCore.WmSettingChange, "WindowMetrics", 0).ShouldBe(DesktopSettingsChange.TextScale);
    }

    [Fact]
    public void Spi_setnonclientmetrics_with_immersive_color_set_raises_all_three()
    {
        // R1.4: wParam 0x2A adds TextScale and the lParam string still adds Accent and Mode, OR-ed.
        var (core, a, m, t, raised) = Make();
        a.First = 9;
        m.Value = 0;
        t.Percent = 125;
        Send(core, W, "ImmersiveColorSet", 0x2A)
            .ShouldBe(DesktopSettingsChange.Accent | DesktopSettingsChange.Mode | DesktopSettingsChange.TextScale);
        raised.ShouldBe([DesktopSettingsChange.Accent | DesktopSettingsChange.Mode | DesktopSettingsChange.TextScale]);
        (a.Reads, m.Reads, t.Reads).ShouldBe((2, 2, 2));
    }

    // The public DesktopSettings.OnWindowMessage filter, through Feed with a fake core: the factory is the only way
    // to the core, so a dropped message is one that never called it (and so never touched Core.Value).
    public static TheoryData<uint, nint, string?, bool> FilterCases => new()
    {
        { DesktopSettingsCore.WmDwmColorizationColorChanged, 0, null, true },
        { DesktopSettingsCore.WmSettingChange, 0, "ImmersiveColorSet", true },
        { DesktopSettingsCore.WmSettingChange, 0, "WindowMetrics", true },
        { DesktopSettingsCore.WmSettingChange, 0, "", true },
        { DesktopSettingsCore.WmSettingChange, 0x2A, null, true },
        { DesktopSettingsCore.WmSettingChange, 0x2A, "WindowMetrics", true },
        { DesktopSettingsCore.WmSettingChange, 0, null, false },
        { DesktopSettingsCore.WmSettingChange, 0x18, null, false },
        { 0x0010 /* WM_CLOSE */, 0x2A, "WindowMetrics", false },
        { 0x0000 /* WM_NULL */, 0, null, false },
        { 0x0111 /* WM_COMMAND */, 0, "ImmersiveColorSet", false },
    };

    [Theory]
    [MemberData(nameof(FilterCases))]
    public void Public_filter_drops_every_other_message_before_the_core_is_touched(
        uint msg, nint wParam, string? lParam, bool reachesCore)
    {
        var (core, _, _, _, _) = Make();
        var made = 0;
        var p = lParam is null ? 0 : Marshal.StringToHGlobalUni(lParam);
        try
        {
            DesktopSettings.Feed(msg, wParam, p, () => { made++; return core; });
            DesktopSettingsCore.MayNeedRead(msg, wParam, p).ShouldBe(reachesCore);
        }
        finally
        {
            if (p != 0) Marshal.FreeHGlobal(p);
        }
        made.ShouldBe(reachesCore ? 1 : 0);
    }

    [Fact]
    public void Zero_lparam_with_another_wparam_reads_nothing()
    {
        var (core, a, m, t, raised) = Make();
        t.Percent = 125;
        Send(core, DesktopSettingsCore.WmSettingChange, null, 0x18).ShouldBe(DesktopSettingsChange.None);
        raised.ShouldBeEmpty();
        (a.Reads, m.Reads, t.Reads).ShouldBe((1, 1, 1));
    }

    [Fact]
    public void Unrelated_messages_read_nothing()
    {
        var (core, a, m, t, raised) = Make();
        Send(core, DesktopSettingsCore.WmSettingChange, "Environment");
        Send(core, DesktopSettingsCore.WmSettingChange, null);
        Send(core, 0x0001, "ImmersiveColorSet");
        raised.ShouldBeEmpty();
        (a.Reads, m.Reads, t.Reads).ShouldBe((1, 1, 1));
    }

    [Fact]
    public void Two_threads_feeding_one_broadcast_raise_one_event()
    {
        for (var i = 0; i < 200; i++)
        {
            var (core, a, _, _, _) = Make();
            var count = 0;
            core.Changed += (_, _) => Interlocked.Increment(ref count);
            a.First = (byte)(i + 2);
            var tasks = new[]
            {
                Task.Run(() => Send(core, DesktopSettingsCore.WmSettingChange, "ImmersiveColorSet")),
                Task.Run(() => Send(core, DesktopSettingsCore.WmSettingChange, "ImmersiveColorSet")),
            };
            Task.WaitAll(tasks);
            count.ShouldBe(1);
        }
    }

    [Fact]
    public void Two_threads_feeding_different_areas_lose_neither_update()
    {
        for (var i = 0; i < 200; i++)
        {
            var (core, a, _, t, _) = Make();
            var seen = 0;
            core.Changed += (_, e) => Interlocked.Or(ref seen, (int)e.Changed);
            a.First = 9;
            t.Percent = 150;
            Task.WaitAll(
                Task.Run(() => Send(core, DesktopSettingsCore.WmSettingChange, "ImmersiveColorSet")),
                Task.Run(() => Send(core, DesktopSettingsCore.WmSettingChange, "WindowMetrics")));
            core.Current.Factor.ShouldBe(1.5f);
            core.Current.Ramp.ShouldNotBeNull().Light3.R.ShouldBe((byte)9);
            seen.ShouldBe((int)(DesktopSettingsChange.Accent | DesktopSettingsChange.TextScale));
        }
    }
}
