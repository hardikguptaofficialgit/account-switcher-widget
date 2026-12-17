namespace ChatGPTSwitcher.Core.Credentials;

/// <summary>
/// Represents a generic credential payload and optional user name read from a credential store.
/// </summary>
public sealed record CredentialRecord(byte[] Blob, string? UserName);

/// <summary>
/// Abstraction for reading, writing, and deleting generic credentials by target name.
/// </summary>
public interface ICredentialStore
{
    CredentialRecord? Read(string target);
    void Write(string target, byte[] blob, string? userName = null);
    void Delete(string target);
}
