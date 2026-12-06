using System.Diagnostics;
using Shouldly;
using Xunit;

namespace SharpAstro.AppShell.Tests;

/// <summary>
/// The Windows Credential Manager backend. Target-name building and prefix validation are pure;
/// the vault tests write the real per-user vault under a unique Guid prefix (deleted in finally)
/// and run on Windows only, out of CI's default run (<c>Category=Integration</c>).
/// </summary>
public class WindowsCredentialStoreTests
{
    [Fact]
    public void TargetName_is_prefix_slash_key()
        => CredentialTargets.TargetName("TianWen", "openweathermap/apiKey").ShouldBe("TianWen/openweathermap/apiKey");

    [Fact]
    public void KeyFor_joins_owner_and_setting() => ICredentialStore.KeyFor("owm", "apiKey").ShouldBe("owm/apiKey");

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("/App")]
    [InlineData("App/")]
    public void A_bad_prefix_is_an_ArgumentException(string? prefix)
    {
        Should.Throw<ArgumentException>(() => CredentialTargets.ValidatePrefix(prefix));
    }

    [Fact]
    public void A_prefix_with_an_inner_slash_is_accepted()
    {
        Should.NotThrow(() => CredentialTargets.ValidatePrefix("Org/App"));
    }

    [Fact]
    [Trait("Category", "Integration")]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void Set_then_Get_round_trips_and_null_removes()
    {
        if (!OperatingSystem.IsWindows()) return;

        var store = new WindowsCredentialStore(Guid.NewGuid().ToString("N"));
        try
        {
            store.Get("k").ShouldBeNull();
            store.Set("k", "s3cret ünï");
            store.Get("k").ShouldBe("s3cret ünï");
            store.Set("k", null);
            store.Get("k").ShouldBeNull();
        }
        finally
        {
            store.Set("k", null);
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void Deleting_a_missing_key_succeeds()
    {
        if (!OperatingSystem.IsWindows()) return;

        var store = new WindowsCredentialStore(Guid.NewGuid().ToString("N"));
        Record.Exception(() => store.Set("missing", null)).ShouldBeNull();
    }

    [Fact]
    [Trait("Category", "Integration")]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void Set_overwrites_an_existing_value()
    {
        if (!OperatingSystem.IsWindows()) return;

        var store = new WindowsCredentialStore(Guid.NewGuid().ToString("N"));
        try
        {
            store.Set("k", "one");
            store.Set("k", "two");
            store.Get("k").ShouldBe("two");
        }
        finally
        {
            store.Set("k", null);
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void A_blob_written_by_cmdkey_reads_back()
    {
        if (!OperatingSystem.IsWindows()) return;

        var prefix = Guid.NewGuid().ToString("N");
        var target = CredentialTargets.TargetName(prefix, "k");
        try
        {
            RunCmdkey($"/generic:{target} /user:x /pass:hunter2").ShouldBe(0);
            // cmdkey stores the password as UTF-16 text, which is what the store reads.
            new WindowsCredentialStore(prefix).Get("k").ShouldBe("hunter2");
        }
        finally
        {
            RunCmdkey($"/delete:{target}");
        }
    }

    private static int RunCmdkey(string args)
    {
        using var process = Process.Start(new ProcessStartInfo("cmdkey.exe", args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        // cmdkey prints a line or two; read it so a full pipe cannot stall the child, then wait with a deadline.
        process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        if (!process.WaitForExit(TimeSpan.FromSeconds(30)))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException("cmdkey.exe did not exit in 30 s.");
        }
        return process.ExitCode;
    }
}
