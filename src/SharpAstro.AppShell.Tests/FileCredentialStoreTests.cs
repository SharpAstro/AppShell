using System.Runtime.Versioning;
using Shouldly;
using Xunit;

namespace SharpAstro.AppShell.Tests;

/// <summary>The file fallback store; each test works in its own temp folder, deleted in Dispose.</summary>
public sealed class FileCredentialStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "fcs-" + Guid.NewGuid().ToString("N"));
    private readonly string _folder;

    public FileCredentialStoreTests() => _folder = Path.Combine(_root, "Secrets");

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void A_blank_folder_is_an_ArgumentException(string? folder)
        => Should.Throw<ArgumentException>(() => new FileCredentialStore(folder!));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private FileCredentialStore Store() => new(_folder);

    [Fact]
    public void Round_trip_and_folder_created_on_first_write()
    {
        var store = Store();
        Directory.Exists(_folder).ShouldBeFalse();
        store.Set("owm/apiKey", "s3cret");
        Directory.Exists(_folder).ShouldBeTrue();
        store.Get("owm/apiKey").ShouldBe("s3cret");
    }

    [Fact]
    public void Missing_key_Get_is_null_and_delete_succeeds()
    {
        var store = Store();
        store.Get("nope").ShouldBeNull();
        Should.NotThrow(() => store.Set("nope", null));
    }

    [Fact]
    public void Null_removes_a_stored_secret()
    {
        var store = Store();
        store.Set("k", "v");
        store.Set("k", null);
        store.Get("k").ShouldBeNull();
    }

    [Fact]
    public void Overwrite_replaces_the_value_and_leaves_no_temp_file()
    {
        var store = Store();
        store.Set("k", "one");
        store.Set("k", "two");
        store.Get("k").ShouldBe("two");
        Directory.GetFiles(_folder).Length.ShouldBe(1);
    }

    [Fact]
    public void Slash_and_dotdot_keys_map_to_safe_names_inside_the_folder()
    {
        var store = Store();
        store.Set("a/b", "x");
        store.Set("..", "y");
        store.Get("a/b").ShouldBe("x");
        store.Get("..").ShouldBe("y");
        var names = Directory.GetFiles(_folder).Select(Path.GetFileName).Order().ToArray();
        names.ShouldBe(["__.cred", "a_b.cred"]);
        Directory.GetFiles(_root).ShouldBeEmpty();
    }

    [Fact]
    public void Non_ascii_value_round_trips()
    {
        var store = Store();
        const string value = "päss–wörd ✓ 日本語";
        store.Set("k", value);
        store.Get("k").ShouldBe(value);
    }

    [Fact]
    public void Secret_file_is_owner_only_off_Windows()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        Store().Set("k", "v");
        File.GetUnixFileMode(Directory.GetFiles(_folder).Single()).ShouldBe(UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    /// <summary>
    /// Looks at the folder for as long as secrets are written to it: whatever file is there is the owner's alone, the one
    /// that is only just made included.
    /// </summary>
    [Fact]
    public async Task Secret_file_is_owner_only_from_the_moment_it_exists_off_Windows()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        var ct = TestContext.Current.CancellationToken;
        var store = Store();
        store.Set("k", "v");
        using var written = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var modesSeen = LookAtModesUntil(written.Token);

        for (var i = 0; i < 2000; i++)
        {
            store.Set("k", $"secret {i}");
        }
        await written.CancelAsync();

        (await modesSeen).ShouldBe([UnixFileMode.UserRead | UnixFileMode.UserWrite]);
    }

    [UnsupportedOSPlatform("windows")]
    private Task<HashSet<UnixFileMode>> LookAtModesUntil(CancellationToken written) => Task.Run(() =>
    {
        var modes = new HashSet<UnixFileMode>();
        do
        {
            foreach (var file in Directory.GetFiles(_folder))
            {
                try
                {
                    modes.Add(File.GetUnixFileMode(file));
                }
                catch (FileNotFoundException)
                {
                    // Renamed since it was listed.
                }
            }
        }
        while (!written.IsCancellationRequested);
        return modes;
    }, CancellationToken.None);

    [Fact]
    public void Folder_that_it_makes_is_owner_only_off_Windows()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        Store().Set("k", "v");
        File.GetUnixFileMode(_folder).ShouldBe(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    /// <summary>It may be the app's own folder, with more in it than secrets.</summary>
    [Fact]
    public void Folder_that_is_there_already_keeps_its_rights_off_Windows()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        const UnixFileMode Rights = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute;
        Directory.CreateDirectory(_folder, Rights);
        Store().Set("k", "v");
        File.GetUnixFileMode(_folder).ShouldBe(Rights);
    }
}
