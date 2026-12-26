using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace SharpAstro.AppShell;

/// <summary>
/// <see cref="ICredentialStore"/> fallback for platforms with no OS vault backend: one file per secret
/// under a folder the app chooses, the owner's alone (<c>0600</c>) from the moment it exists where the OS
/// supports it. This is the same protection level an app's settings JSON already has; a libsecret / macOS-Keychain
/// backend can drop in later behind the same interface. Windows apps prefer <see cref="WindowsCredentialStore"/>.
/// <para>
/// It lives here, taking the folder path rather than an app-specific environment object, so that TianWen
/// and the Drawboard viewer share one non-Windows fallback: the folder and a safe file name are all it needs.
/// The folder is created on first write, for the owner alone too (<c>0700</c>); folders above it that are
/// missing get the usual rights. One that is there already is the app's, and keeps the rights it has.
/// </para>
/// </summary>
public sealed class FileCredentialStore : ICredentialStore
{
    private readonly string folder;

    /// <param name="folder">The folder holding one <c>.cred</c> file per secret; created on first write.</param>
    /// <exception cref="ArgumentException">The folder is null or blank.</exception>
    public FileCredentialStore(string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        this.folder = folder;
    }

    /// <summary>Called with a secret's file once it is made and before anything else is done to it, for a test to look at it then.</summary>
    internal Action<string>? FileMade { get; init; }

    private readonly Lock _gate = new(); // serializes Get/Set against the per-key secret file; Set's write-to-temp-then-rename must not interleave with a concurrent read of the same key

    /// <inheritdoc />
    public string? Get(string key)
    {
        lock (_gate)
        {
            var file = PathFor(key);
            if (!File.Exists(file))
            {
                return null;
            }

            var value = File.ReadAllText(file, Encoding.UTF8);
            return string.IsNullOrEmpty(value) ? null : value;
        }
    }

    /// <inheritdoc />
    public void Set(string key, string? value)
    {
        lock (_gate)
        {
            var file = PathFor(key);

            if (value is null)
            {
                if (File.Exists(file))
                {
                    File.Delete(file);
                }
                return;
            }

            if (OperatingSystem.IsWindows())
            {
                Directory.CreateDirectory(folder);
            }
            else
            {
                Directory.CreateDirectory(folder, OwnerFolder);
            }

            // Write to a temp file (the owner's alone in the call that makes it) then rename, so a
            // reader never sees a half-written or world-readable secret file. The temp name is
            // this write's own: the lock above covers this process only, and a GUI and a server
            // can both store a secret (a fixed name had the second writer fail on the first's).
            var tmp = $"{file}.{Guid.NewGuid():N}.tmp";
            try
            {
                using (var stream = CreateForOwner(tmp))
                {
                    FileMade?.Invoke(tmp);
                    // Changes nothing, but a file system that keeps no such rights says so here, before
                    // the secret is in the file.
                    RestrictToOwner(tmp);
                    var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(value);
                    stream.Write(bytes, 0, bytes.Length);
                }
                File.Move(tmp, file, overwrite: true);
            }
            finally
            {
                File.Delete(tmp);
            }
            RestrictToOwner(file);
        }
    }

    private string PathFor(string key) => Path.Combine(folder, SafeFileName(key) + ".cred");

    // Same mapping as TianWen's IExternal.GetSafeFileName, so its existing secret files keep their names.
    private static string SafeFileName(string name)
    {
        const char ReplacementChar = '_';

        if (name.Trim() == "..")
        {
            return new string(ReplacementChar, 2);
        }

        char[] invalids = Path.GetInvalidFileNameChars();
        return new string([.. name.Select(c => invalids.Contains(c) ? ReplacementChar : c)]);
    }

    private const UnixFileMode OwnerFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode OwnerFolder = OwnerFile | UnixFileMode.UserExecute;

    private static FileStream CreateForOwner(string file)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = OwnerFile;
        }
        return new FileStream(file, options);
    }

    private static void RestrictToOwner(string file)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(file, OwnerFile);
        }
    }
}
