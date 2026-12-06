using System;

namespace SharpAstro.AppShell;

/// <summary>
/// The pure, platform-neutral part of <see cref="WindowsCredentialStore"/>: building a vault target name
/// and validating its prefix. Kept apart so it can be tested on any OS.
/// </summary>
internal static class CredentialTargets
{
    internal static string TargetName(string prefix, string key) => $"{prefix}/{key}";

    /// <exception cref="ArgumentException">The prefix is null, blank, or starts or ends with <c>/</c>.</exception>
    internal static void ValidatePrefix(string? targetPrefix)
    {
        if (string.IsNullOrWhiteSpace(targetPrefix) || targetPrefix[0] == '/' || targetPrefix[^1] == '/')
        {
            throw new ArgumentException("The target prefix must not be blank and must not start or end with '/'.", nameof(targetPrefix));
        }
    }
}
