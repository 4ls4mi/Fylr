using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace Fylr;

internal static class ItemPermissions
{
    internal const int Read = 0x120089, ReadExecute = 0x1200A9, Write = 0x120116, Modify = 0x1301BF, FullControl = 0x1F01FF;
    const uint ReadControl = 0x20000, WriteDacl = 0x40000, WriteOwner = 0x80000;
    const uint OwnerInformation = 1, GroupInformation = 2, DaclInformation = 4;
    const uint ProtectedDacl = 0x80000000, UnprotectedDacl = 0x20000000;

    internal readonly record struct FileIdentity(ulong Volume, ulong First, ulong Second);
    internal sealed record State(FileIdentity Identity, byte[] Descriptor)
    {
        internal RawSecurityDescriptor Security => new(Descriptor, 0);
    }

    internal sealed record Entry(SecurityIdentifier Account, AceQualifier Type, AceFlags Flags, int Mask);
    internal enum Inheritance { Enable, KeepInheritedAsExplicit, RemoveInherited }

    internal static State ReadFile(string path)
    {
        using var handle = Open(path, ReadControl);
        return ReadHandle(handle);
    }

    internal static int EffectiveFileAccess(string path)
    {
        const uint maximumAllowed = 0x02000000;
        const int securityImpersonation = 2;
        var descriptor = ReadFile(path).Descriptor;
        using var identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Query | TokenAccessLevels.Duplicate);
        if (!DuplicateToken(identity.AccessToken, securityImpersonation, out var token))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        using (token)
        {
            var mapping = new GenericMapping { Read = Read, Write = Write, Execute = 0x1200A0, All = FullControl };
            var privileges = new byte[128];
            var size = (uint)privileges.Length;
            if (AccessCheck(descriptor, token, maximumAllowed, ref mapping, privileges, ref size, out var granted, out var allowed))
                return allowed ? granted : 0;
            var error = Marshal.GetLastWin32Error();
            if (error != 122) throw new Win32Exception(error);
            if (size <= privileges.Length || size > 65536) throw new IOException("Windows returned an invalid privilege set size.");
            privileges = new byte[size];
            if (!AccessCheck(descriptor, token, maximumAllowed, ref mapping, privileges, ref size, out granted, out allowed))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            return allowed ? granted : 0;
        }
    }

    internal static void SetFileOwner(string path, State expected, SecurityIdentifier owner)
    {
        using var handle = Open(path, ReadControl | WriteOwner);
        CheckCurrent(handle, expected);
        var sid = new byte[owner.BinaryLength];
        owner.GetBinaryForm(sid, 0);
        Check(SetSecurityInfo(handle, 1, OwnerInformation, sid, IntPtr.Zero, null, IntPtr.Zero));
    }

    internal static void UpdateFileAcl(string path, State expected, Func<RawSecurityDescriptor, RawAcl> update,
        Inheritance? inheritance = null)
    {
        using var handle = Open(path, ReadControl | WriteDacl);
        var current = CheckCurrent(handle, expected);
        var acl = update(current);
        var bytes = new byte[acl.BinaryLength];
        acl.GetBinaryForm(bytes, 0);
        var information = DaclInformation;
        if (inheritance != null)
            information |= inheritance == Inheritance.Enable ? UnprotectedDacl : ProtectedDacl;
        Check(SetSecurityInfo(handle, 1, information, null, IntPtr.Zero, bytes, IntPtr.Zero));
    }

    internal static RawAcl ChangeInheritance(RawSecurityDescriptor descriptor, Inheritance change)
    {
        var acl = RequiredAcl(descriptor);
        for (var index = acl.Count - 1; index >= 0; index--)
        {
            if (!acl[index].IsInherited) continue;
            if (change == Inheritance.KeepInheritedAsExplicit) acl[index].AceFlags &= ~AceFlags.Inherited;
            else acl.RemoveAce(index);
        }
        return acl;
    }

    internal static RawAcl EditAcl(RawSecurityDescriptor descriptor, int? selectedIndex, Entry? replacement)
    {
        var acl = RequiredAcl(descriptor);
        if (selectedIndex is int index)
        {
            if (index < 0 || index >= acl.Count || acl[index].IsInherited || ReadEntry(acl[index]) is not { } original)
                throw new InvalidOperationException("Select an explicit Allow or Deny access rule.");
            acl.RemoveAce(index);
            if (replacement == null) return acl;
            if (replacement.Type == original.Type)
            {
                acl.InsertAce(index, CreateAce(replacement));
                return acl;
            }
        }
        if (replacement == null) throw new ArgumentException("Choose a permission rule.");
        var position = 0;
        while (position < acl.Count && !acl[position].IsInherited &&
               (replacement.Type != AceQualifier.AccessDenied || acl[position] is not QualifiedAce { AceQualifier: AceQualifier.AccessAllowed }))
            position++;
        acl.InsertAce(position, CreateAce(replacement));
        return acl;
    }

    internal static Entry? ReadEntry(GenericAce ace) =>
        ace is CommonAce { IsCallback: false, AceQualifier: AceQualifier.AccessAllowed or AceQualifier.AccessDenied } common
            ? new(common.SecurityIdentifier, common.AceQualifier, common.AceFlags, common.AccessMask) : null;

    internal static CommonAce CreateAce(Entry entry)
    {
        if (entry.Mask == 0 || entry.Flags.HasFlag(AceFlags.Inherited) ||
            entry.Type is not (AceQualifier.AccessAllowed or AceQualifier.AccessDenied))
            throw new ArgumentException("Choose one or more access rights.");
        return new(entry.Flags, entry.Type, entry.Mask, entry.Account, false, null);
    }

    internal static string AccountName(SecurityIdentifier? sid)
    {
        if (sid == null) return "Unavailable";
        try { return sid.Translate(typeof(NTAccount)).Value; }
        catch (SystemException) { return sid.Value; }
    }

    internal static SecurityIdentifier ResolveAccount(string text)
    {
        text = text.Trim();
        if (text.Length == 0) throw new ArgumentException("Enter an account name or SID.");
        if (text.StartsWith("S-", StringComparison.OrdinalIgnoreCase)) return new(text);
        try { return (SecurityIdentifier)new NTAccount(text).Translate(typeof(SecurityIdentifier)); }
        catch (IdentityNotMappedException) { throw new ArgumentException("Windows could not find that user or group."); }
    }

    internal static bool IsExpectedError(Exception error) => error is IOException or UnauthorizedAccessException or
        InvalidOperationException or ArgumentException or NotSupportedException or Win32Exception or System.Security.SecurityException;

    static RawAcl RequiredAcl(RawSecurityDescriptor descriptor) => descriptor.DiscretionaryAcl ??
        throw new InvalidOperationException("Windows returned no permission list for this item.");

    static State ReadHandle(SafeFileHandle handle)
    {
        if (!GetFileInformationByHandleEx(handle, 18, out var id, 24))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        var result = GetSecurityInfo(handle, 1, OwnerInformation | GroupInformation | DaclInformation, IntPtr.Zero, IntPtr.Zero,
            IntPtr.Zero, IntPtr.Zero, out var buffer);
        try
        {
            Check(result);
            return new(new FileIdentity(id.Volume, id.First, id.Second), CopyDescriptor(buffer));
        }
        finally { if (buffer != IntPtr.Zero) LocalFree(buffer); }
    }

    internal static byte[] CopyDescriptor(IntPtr descriptor)
    {
        const int maximumDescriptor = 150_000; // A descriptor can contain two ACLs of up to 64 KiB each.
        if (descriptor == IntPtr.Zero) throw new ArgumentException("Windows did not return a security descriptor.");
        if (!GetSecurityDescriptorControl(descriptor, out var flags, out _))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        var relative = (flags & 0x8000) != 0;
        var length = relative ? (uint)GetSecurityDescriptorLength(descriptor) : 0u;
        if (!relative && (MakeSelfRelativeSD(descriptor, null, ref length) || Marshal.GetLastWin32Error() != 122))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        if (length < 20 || length > maximumDescriptor) throw new IOException("Windows returned an invalid security descriptor.");
        var bytes = new byte[length];
        if (relative) Marshal.Copy(descriptor, bytes, 0, bytes.Length);
        else if (!MakeSelfRelativeSD(descriptor, bytes, ref length)) throw new Win32Exception(Marshal.GetLastWin32Error());
        return bytes;
    }

    static RawSecurityDescriptor CheckCurrent(SafeFileHandle handle, State expected)
    {
        var current = ReadHandle(handle);
        if (current.Identity != expected.Identity || !current.Descriptor.SequenceEqual(expected.Descriptor))
            throw new IOException("The item or its permissions changed. Refresh before editing again.");
        return current.Security;
    }

    static SafeFileHandle Open(string path, uint access)
    {
        // Bind to the selected item. A symbolic link's Security page edits the link itself.
        var handle = OpenItem(path, access, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
        if (!handle.IsInvalid) return handle;
        var error = Marshal.GetLastWin32Error();
        handle.Dispose();
        throw new Win32Exception(error);
    }

    static void Check(uint status)
    {
        if (status != 0) throw new Win32Exception((int)status);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct NativeFileId { internal ulong Volume, First, Second; }

    [StructLayout(LayoutKind.Sequential)]
    struct GenericMapping { internal int Read, Write, Execute, All; }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    static extern SafeFileHandle OpenItem(string path, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int infoClass, out NativeFileId info, uint size);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    static extern uint GetSecurityInfo(SafeFileHandle handle, int type, uint information, IntPtr owner, IntPtr group,
        IntPtr dacl, IntPtr sacl, out IntPtr descriptor);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    static extern uint SetSecurityInfo(SafeFileHandle handle, int type, uint information, byte[]? owner, IntPtr group,
        byte[]? dacl, IntPtr sacl);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    static extern int GetSecurityDescriptorLength(IntPtr descriptor);

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetSecurityDescriptorControl(IntPtr descriptor, out ushort control, out uint revision);

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool MakeSelfRelativeSD(IntPtr absoluteDescriptor, [Out] byte[]? relativeDescriptor, ref uint length);

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool DuplicateToken(SafeAccessTokenHandle source, int impersonationLevel, out SafeAccessTokenHandle target);

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool AccessCheck(byte[] descriptor, SafeAccessTokenHandle token, uint requested, ref GenericMapping mapping,
        [Out] byte[] privileges, ref uint privilegeBytes, out int granted, [MarshalAs(UnmanagedType.Bool)] out bool allowed);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    static extern IntPtr LocalFree(IntPtr allocation);
}
