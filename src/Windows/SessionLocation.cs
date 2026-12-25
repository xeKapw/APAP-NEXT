using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;

namespace Apap.Windows;

internal static class SessionLocation
{
    internal static bool Allowed(string directory) =>
        NormalLabel(Path.Combine(directory, "apap_child_session_host.exe")) &&
        NormalLabel(Environment.ProcessPath ?? throw new InvalidOperationException());

    static bool NormalLabel(string path)
    {
        // Request only LABEL_SECURITY_INFORMATION, without reading audit policy.
        int status = GetNamedSecurityInfoW(path, 1, 0x10, 0, 0, 0, out var acl, out var descriptor);
        if (status != 0) throw new Win32Exception(status);
        try
        {
            if (acl == 0) return true;
            var bytes = new byte[(ushort)Marshal.ReadInt16(acl, 2)];
            Marshal.Copy(acl, bytes, 0, bytes.Length);
            foreach (GenericAce ace in new RawAcl(bytes, 0))
            {
                if ((byte)ace.AceType != 0x11) continue;
                var label = new byte[ace.BinaryLength];
                ace.GetBinaryForm(label, 0);
                var sid = new System.Security.Principal.SecurityIdentifier(label, 8);
                if (!sid.Value.StartsWith("S-1-16-", StringComparison.Ordinal) || sid.BinaryLength != 12)
                    throw new InvalidDataException();
                if (BitConverter.ToUInt32(label, 16) < 0x2000) return false;
            }
            return true;
        }
        finally { LocalFree(descriptor); }
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int GetNamedSecurityInfoW(string path, int type, uint flags, nint owner, nint group,
        nint dacl, out nint sacl, out nint descriptor);
    [DllImport("kernel32.dll")]
    static extern nint LocalFree(nint memory);
}
