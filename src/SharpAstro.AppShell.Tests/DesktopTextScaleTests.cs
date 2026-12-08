using Shouldly;
using Xunit;

namespace SharpAstro.AppShell.Tests;

/// <summary>The TextScaleFactor mapping and its failure reasons run against a fake source: no registry read.</summary>
public class DesktopTextScaleTests
{
    private sealed class FakeSource(object? value, string? reason = null, Exception? throws = null) : ITextScaleSource
    {
        public (object? Value, string? Reason) Read() => throws is null ? (value, reason) : throw throws;
    }

    [Theory]
    [InlineData(100, 1.0f)]
    [InlineData(150, 1.5f)]
    [InlineData(225, 2.25f)]
    public void Percent_maps_to_a_factor(int percent, float factor)
    {
        var (f, reason) = TextScaleResolver.Resolve(new FakeSource(percent));
        f.ShouldBe(factor);
        reason.ShouldBeNull();
    }

    [Fact]
    public void Missing_is_one_with_the_sources_reason()
    {
        var (f, reason) = TextScaleResolver.Resolve(new FakeSource(null, "not Windows"));
        f.ShouldBe(1f);
        reason.ShouldBe("not Windows");
    }

    [Fact]
    public void Missing_without_a_reason_still_has_one()
        => TextScaleResolver.Resolve(new FakeSource(null)).Reason.ShouldNotBeNullOrWhiteSpace();

    [Theory]
    [InlineData("150")]
    [InlineData(new byte[] { 150, 0, 0, 0 })]
    public void Wrong_type_is_one_with_a_reason(object value)
    {
        var (f, reason) = TextScaleResolver.Resolve(new FakeSource(value));
        f.ShouldBe(1f);
        reason.ShouldNotBeNullOrWhiteSpace();
    }

    [Theory]
    [InlineData(99)]
    [InlineData(0)]
    [InlineData(226)]
    [InlineData(500)]
    public void Out_of_range_is_refused_with_a_reason_naming_the_value(int percent)
    {
        var (f, reason) = TextScaleResolver.Resolve(new FakeSource(percent));
        f.ShouldBe(1f);
        reason.ShouldNotBeNull().ShouldContain(percent.ToString());
        reason.ShouldContain("refused");
        reason.ShouldContain("100-225");
    }

    [Fact]
    public void Throwing_source_is_one_with_a_reason()
    {
        var (f, reason) = TextScaleResolver.Resolve(new FakeSource(null, throws: new InvalidOperationException("boom")));
        f.ShouldBe(1f);
        reason.ShouldNotBeNull().ShouldContain("boom");
    }

    [Fact]
    public void Registry_source_off_Windows_gives_a_reason_never_throws()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the off-Windows path only exists off Windows");
        var (value, reason) = new RegistryTextScaleSource().Read();
        value.ShouldBeNull();
        reason.ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public void DesktopTextScale_LogOnce_with_a_null_sink_throws_at_once()
        => Should.Throw<ArgumentNullException>(() => DesktopTextScale.LogOnce((Action<string>)null!));

    [Fact]
    public void DesktopTextScale_LogOnce_with_a_null_logger_throws_at_once()
        => Should.Throw<ArgumentNullException>(() => DesktopTextScale.LogOnce((Microsoft.Extensions.Logging.ILogger)null!));
}
