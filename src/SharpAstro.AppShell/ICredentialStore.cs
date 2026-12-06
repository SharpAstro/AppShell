namespace SharpAstro.AppShell;

/// <summary>
/// Stores small secrets (API keys, tokens) outside an app's own settings files, in the OS credential
/// vault. <see cref="WindowsCredentialStore"/> is the Windows backend; a libsecret (Linux) or Keychain
/// (macOS) backend can drop in behind the same interface.
/// <para>
/// It is for small secrets, not for bulk data: a vault entry holds a few kilobytes at most.
/// </para>
/// <para>
/// Keys are free-form strings; a convention such as <c>{ownerId}/{settingKey}</c> (built by
/// <see cref="KeyFor"/>) keeps one owner's secrets together and lets a secret survive a change of the
/// thing it belongs to, as long as the owner id is stable.
/// </para>
/// </summary>
public interface ICredentialStore
{
    /// <summary>Returns the stored secret for <paramref name="key"/>, or <c>null</c> if none is set.</summary>
    string? Get(string key);

    /// <summary>
    /// Stores the secret for <paramref name="key"/> when <paramref name="value"/> is non-null,
    /// or removes it when <paramref name="value"/> is <c>null</c> (removing a missing key succeeds).
    /// </summary>
    void Set(string key, string? value);

    /// <summary>Builds a credential key from an owner id and a setting key (the storage convention).</summary>
    static string KeyFor(string ownerId, string settingKey) => $"{ownerId}/{settingKey}";
}
