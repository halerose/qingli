using System.Runtime.InteropServices;

namespace PurgeWin.Services;

internal sealed class UpdateCredentials(string target)
{
    internal const string CreateTokenPage = "https://github.com/settings/personal-access-tokens/new"
        + "?name=Qingli%20updates&target_name=halerose&contents=read";
    internal const int MaxTokenLength = 256;
    private const int GenericCredential = 1; // CRED_TYPE_GENERIC
    private const int PersistOnThisDevice = 2; // CRED_PERSIST_LOCAL_MACHINE, for the current user
    private const int NotFound = 1168; // ERROR_NOT_FOUND

    internal string? Load()
    {
        if (!CredReadW(target, GenericCredential, 0, out var pointer))
        {
            if (Marshal.GetLastPInvokeError() == NotFound) return null;
            throw new UpdateException(UpdateError.CredentialStore);
        }

        try
        {
            var credential = Marshal.PtrToStructure<Credential>(pointer);
            uint bytes = credential.CredentialBlobSize;
            if (credential.CredentialBlob == IntPtr.Zero || bytes == 0) return null;
            if (bytes % sizeof(char) != 0 || bytes > MaxTokenLength * sizeof(char))
                throw new UpdateException(UpdateError.CredentialStore);
            int byteCount = (int)bytes;
            try
            {
                return Marshal.PtrToStringUni(credential.CredentialBlob, byteCount / sizeof(char));
            }
            finally { Marshal.Copy(new byte[byteCount], 0, credential.CredentialBlob, byteCount); }
        }
        finally { CredFree(pointer); }
    }

    internal void Save(string token)
    {
        var credential = new Credential
        {
            Type = GenericCredential,
            TargetName = target,
            CredentialBlobSize = (uint)(token.Length * sizeof(char)),
            CredentialBlob = Marshal.StringToHGlobalUni(token),
            Persist = PersistOnThisDevice,
            UserName = "GitHub"
        };
        try
        {
            if (!CredWriteW(ref credential, 0)) throw new UpdateException(UpdateError.CredentialStore);
        }
        finally { Marshal.ZeroFreeGlobalAllocUnicode(credential.CredentialBlob); }
    }

    internal void Remove()
    {
        if (!CredDeleteW(target, GenericCredential, 0) && Marshal.GetLastPInvokeError() != NotFound)
            throw new UpdateException(UpdateError.CredentialStore);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public int Flags;
        public int Type;
        public string TargetName;
        public string? Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public int Persist;
        public int AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string UserName;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool CredReadW(string target, int type, int flags, out IntPtr credential);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool CredWriteW(ref Credential credential, int flags);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool CredDeleteW(string target, int type, int flags);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern void CredFree(IntPtr credential);
}
