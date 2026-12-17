using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace ChatGPTSwitcher.Core.Credentials;

/// <summary>
/// Encrypts and decrypts credential records using Windows DPAPI (CurrentUser scope).
/// </summary>
public static class DpapiCredentialProtector
{
    private const byte FormatVersion = 1;

    public static byte[] Protect(CredentialRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(record.Blob);

        var userNameBytes = record.UserName is null ? null : Encoding.UTF8.GetBytes(record.UserName);
        var userNameLength = userNameBytes?.Length ?? 0;
        var headerLength = 1 + 1 + (userNameBytes is not null ? 4 : 0) + 4;
        var plaintext = new byte[headerLength + userNameLength + record.Blob.Length];

        try
        {
            var offset = 0;
            plaintext[offset++] = FormatVersion;
            plaintext[offset++] = userNameBytes is not null ? (byte)1 : (byte)0;

            if (userNameBytes is not null)
            {
                BinaryPrimitives.WriteInt32LittleEndian(plaintext.AsSpan(offset, 4), userNameLength);
                offset += 4;
                userNameBytes.CopyTo(plaintext, offset);
                offset += userNameLength;
            }

            BinaryPrimitives.WriteInt32LittleEndian(plaintext.AsSpan(offset, 4), record.Blob.Length);
            offset += 4;
            record.Blob.CopyTo(plaintext, offset);

            return ProtectedData.Protect(plaintext, optionalEntropy: null, DataProtectionScope.CurrentUser);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
            if (userNameBytes is not null)
            {
                CryptographicOperations.ZeroMemory(userNameBytes);
            }
        }
    }

    public static CredentialRecord Unprotect(byte[] encryptedBytes)
    {
        ArgumentNullException.ThrowIfNull(encryptedBytes);

        var plaintext = ProtectedData.Unprotect(encryptedBytes, optionalEntropy: null, DataProtectionScope.CurrentUser);
        try
        {
            if (plaintext.Length < 6 || plaintext[0] != FormatVersion)
            {
                throw new InvalidDataException("Unsupported encrypted credential payload format.");
            }

            var offset = 1;
            var hasUserName = plaintext[offset++] != 0;
            string? userName = null;

            if (hasUserName)
            {
                var userNameLength = BinaryPrimitives.ReadInt32LittleEndian(plaintext.AsSpan(offset, 4));
                offset += 4;
                if (userNameLength < 0 || offset + userNameLength + 4 > plaintext.Length)
                {
                    throw new InvalidDataException("Corrupt encrypted credential payload.");
                }

                userName = Encoding.UTF8.GetString(plaintext, offset, userNameLength);
                offset += userNameLength;
            }

            var blobLength = BinaryPrimitives.ReadInt32LittleEndian(plaintext.AsSpan(offset, 4));
            offset += 4;
            if (blobLength < 0 || offset + blobLength != plaintext.Length)
            {
                throw new InvalidDataException("Corrupt encrypted credential blob length.");
            }

            var blob = new byte[blobLength];
            Buffer.BlockCopy(plaintext, offset, blob, 0, blobLength);
            return new CredentialRecord(blob, userName);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }
}
