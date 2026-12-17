using System.ComponentModel;
using System.Runtime.InteropServices;
using FILETIME = System.Runtime.InteropServices.ComTypes.FILETIME;

namespace ChatGPTSwitcher.Core.Credentials;

/// <summary>
/// Windows Credential Manager implementation using advapi32 CredReadW/CredWriteW/CredDeleteW P/Invoke.
/// For production use only; automated tests must inject a fake ICredentialStore.
/// </summary>
public sealed class WindowsCredentialStore : ICredentialStore
{
    private const uint CredTypeGeneric = 1;
    private const uint CredPersistLocalMachine = 2;
    private const int ErrorNotFound = 1168;

    public CredentialRecord? Read(string target)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(target);

        if (!CredReadW(target, CredTypeGeneric, 0, out var credPtr))
        {
            var error = Marshal.GetLastWin32Error();
            if (error == ErrorNotFound)
            {
                return null;
            }

            throw new Win32Exception(error, $"Failed to read credential '{target}'.");
        }

        try
        {
            var credential = Marshal.PtrToStructure<NativeCredential>(credPtr);
            var blobSize = checked((int)credential.CredentialBlobSize);
            var blob = new byte[blobSize];
            if (blobSize > 0 && credential.CredentialBlob != IntPtr.Zero)
            {
                Marshal.Copy(credential.CredentialBlob, blob, 0, blobSize);
            }

            var userName = credential.UserName != IntPtr.Zero
                ? Marshal.PtrToStringUni(credential.UserName)
                : null;

            return new CredentialRecord(blob, userName);
        }
        finally
        {
            CredFree(credPtr);
        }
    }

    public void Write(string target, byte[] blob, string? userName = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        ArgumentNullException.ThrowIfNull(blob);

        var targetPtr = IntPtr.Zero;
        var userNamePtr = IntPtr.Zero;
        var blobPtr = IntPtr.Zero;

        try
        {
            targetPtr = Marshal.StringToHGlobalUni(target);
            if (userName is not null)
            {
                userNamePtr = Marshal.StringToHGlobalUni(userName);
            }

            if (blob.Length > 0)
            {
                blobPtr = Marshal.AllocHGlobal(blob.Length);
                Marshal.Copy(blob, 0, blobPtr, blob.Length);
            }

            var credential = new NativeCredential
            {
                Flags = 0,
                Type = CredTypeGeneric,
                TargetName = targetPtr,
                Comment = IntPtr.Zero,
                LastWritten = default,
                CredentialBlobSize = checked((uint)blob.Length),
                CredentialBlob = blobPtr,
                Persist = CredPersistLocalMachine,
                AttributeCount = 0,
                Attributes = IntPtr.Zero,
                TargetAlias = IntPtr.Zero,
                UserName = userNamePtr
            };

            if (!CredWriteW(ref credential, 0))
            {
                var error = Marshal.GetLastWin32Error();
                throw new Win32Exception(error, $"Failed to write credential '{target}'.");
            }
        }
        finally
        {
            if (blobPtr != IntPtr.Zero)
            {
                ZeroNativeMemory(blobPtr, blob.Length);
                Marshal.FreeHGlobal(blobPtr);
            }

            if (userNamePtr != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(userNamePtr);
            }

            if (targetPtr != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(targetPtr);
            }
        }
    }

    public void Delete(string target)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(target);

        if (!CredDeleteW(target, CredTypeGeneric, 0))
        {
            var error = Marshal.GetLastWin32Error();
            if (error == ErrorNotFound)
            {
                return;
            }

            throw new Win32Exception(error, $"Failed to delete credential '{target}'.");
        }
    }

    private static void ZeroNativeMemory(IntPtr ptr, int length)
    {
        if (length > 0)
        {
            var zeros = new byte[length];
            Marshal.Copy(zeros, 0, ptr, length);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NativeCredential
    {
        public uint Flags;
        public uint Type;
        public IntPtr TargetName;
        public IntPtr Comment;
        public FILETIME LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public IntPtr TargetAlias;
        public IntPtr UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredReadW(
        string target,
        uint type,
        uint flags,
        out IntPtr credentialPtr);

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredWriteW(
        ref NativeCredential userCredential,
        uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredDeleteW(
        string target,
        uint type,
        uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredFree", SetLastError = false)]
    private static extern void CredFree(IntPtr buffer);
}
