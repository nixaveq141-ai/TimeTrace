using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security.Cryptography;
using System.Text;

namespace TimeTrace.Windows.Security;

public sealed class WindowsCredentialStore
{
    private const uint Generic = 1;
    private const uint PersistLocalMachine = 2;
    private const int NotFound = 1168;
    private const int MaximumCredentialBytes = 2560;

    public void Save(string profileId, string secret)
    {
        var target = Target(profileId);
        ArgumentException.ThrowIfNullOrWhiteSpace(secret);
        if (Encoding.UTF8.GetByteCount(secret) > MaximumCredentialBytes)
        {
            throw new ArgumentException("The credential exceeds the Windows size limit.", nameof(secret));
        }

        var bytes = Encoding.UTF8.GetBytes(secret);
        var pinned = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            var credential = new Credential
            {
                Type = Generic,
                TargetName = target,
                CredentialBlobSize = (uint)bytes.Length,
                CredentialBlob = pinned.AddrOfPinnedObject(),
                Persist = PersistLocalMachine,
                UserName = "TimeTrace"
            };
            if (!CredWriteW(ref credential, 0))
            {
                throw Error("write", Marshal.GetLastPInvokeError());
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
            pinned.Free();
        }
    }

    public string? Read(string profileId)
    {
        if (!CredReadW(Target(profileId), Generic, 0, out var pointer))
        {
            var code = Marshal.GetLastPInvokeError();
            if (code == NotFound)
            {
                return null;
            }

            throw Error("read", code);
        }

        try
        {
            var credential = Marshal.PtrToStructure<Credential>(pointer);
            var bytes = new byte[credential.CredentialBlobSize];
            try
            {
                Marshal.Copy(credential.CredentialBlob, bytes, 0, bytes.Length);
                return Encoding.UTF8.GetString(bytes);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bytes);
                for (var index = 0; index < bytes.Length; index++)
                {
                    Marshal.WriteByte(credential.CredentialBlob, index, 0);
                }
            }
        }
        finally
        {
            CredFree(pointer);
        }
    }

    public bool Delete(string profileId)
    {
        if (CredDeleteW(Target(profileId), Generic, 0))
        {
            return true;
        }

        var code = Marshal.GetLastPInvokeError();
        if (code == NotFound)
        {
            return false;
        }

        throw Error("delete", code);
    }

    private static string Target(string profileId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileId);
        if (profileId.Contains('\0'))
        {
            throw new ArgumentException("The credential profile ID is invalid.", nameof(profileId));
        }

        return $"TimeTrace/{profileId}";
    }

    private static Win32Exception Error(string operation, int code) =>
        new(code, $"Windows Credential Manager failed to {operation} an API credential (error {code}).");

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public uint Flags;
        public uint Type;
        [MarshalAs(UnmanagedType.LPWStr)] public string? TargetName;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Comment;
        public FILETIME LastWritten;
        public uint CredentialBlobSize;
        public nint CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public nint Attributes;
        [MarshalAs(UnmanagedType.LPWStr)] public string? TargetAlias;
        [MarshalAs(UnmanagedType.LPWStr)] public string? UserName;
    }

    [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredWriteW(ref Credential credential, uint flags);

    [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredReadW(string target, uint type, uint flags, out nint credential);

    [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredDeleteW(string target, uint type, uint flags);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern void CredFree(nint credential);
}
