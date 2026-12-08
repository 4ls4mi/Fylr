using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;

namespace Fylr;

internal static class PropertyShareUpdate
{
    const int AccessDenied = 5, InvalidData = 13, Retry = 1237, ShareNotFound = 2310, MoreData = 234;
    const uint SpecialShare = 0x80000000;
    const int MaximumEncodedRequest = 28_000; // Leave room for process launch arguments in the Windows command line.
    const int ShareLevel = 502;

    internal enum Operation { Create, EditSettings, Remove, AddRule, EditRule, RemoveRule }

    internal sealed record Request(Operation Action, string Name, string Path, string? Version = null, string? Comment = null,
        uint MaximumUsers = uint.MaxValue, string? AccountSid = null, bool Deny = false, int Rights = 0, int RuleIndex = -1);

    internal sealed record Share(string Name, string Path, string Comment, uint Type, uint MaximumUsers, uint ActiveUsers,
        byte[]? Descriptor)
    {
        internal bool SystemShare => (Type & SpecialShare) != 0;
        internal string Address => $@"\\{Environment.MachineName}\{Name}";
        internal RawSecurityDescriptor? Security => Descriptor == null ? null : new(Descriptor, 0);
        internal string Version => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { Name, Path, Comment, Type, MaximumUsers, Descriptor })));
    }

    internal static bool IsLocalFolder(string path) => path.Length >= 3 && char.IsAsciiLetter(path[0]) &&
        path[1] == ':' && path[2] == '\\' && Path.IsPathFullyQualified(path);

    internal static Share[] Read(string path)
    {
        if (!IsLocalFolder(path)) return [];
        return ReadShares(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)));
    }

    internal static Share[] ReadLocal() => ReadShares(null).Where(share => !share.SystemShare).ToArray();

    static Share[] ReadShares(string? path)
    {
        var shares = new List<Share>();
        var stride = Marshal.SizeOf<ShareInfo>();
        var resume = 0u;
        int result;
        do
        {
            result = NetShareEnum(null, ShareLevel, out var buffer, uint.MaxValue, out var count, out _, ref resume);
            try
            {
                if (result != MoreData) Check(result);
                if (count == 0 && result == MoreData) throw new IOException("Windows could not finish listing network shares.");
                for (var i = 0; i < count; i++)
                {
                    var native = Marshal.PtrToStructure<ShareInfo>(IntPtr.Add(buffer, checked(i * stride)));
                    if ((native.Type & 0xff) == 0 && (path == null || SamePath(native.Path, path))) shares.Add(FromNative(native));
                }
            }
            finally { if (buffer != IntPtr.Zero) NetApiBufferFree(buffer); }
        } while (result == MoreData);
        return shares.OrderBy(share => share.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static void Apply(Request request)
    {
        Validate(request);
        try { ApplyCore(request); }
        catch (Win32Exception error) when (error.NativeErrorCode == AccessDenied && !IsAdministrator())
        {
            var encoded = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(request));
            if (encoded.Length > MaximumEncodedRequest) throw new IOException("The request is too large to approve.");
            var executable = Environment.ProcessPath;
            if (executable == null || !string.Equals(Path.GetFileName(executable), "Fylr.exe", StringComparison.OrdinalIgnoreCase))
                throw new UnauthorizedAccessException("Use the installed copy of Fylr to approve this share change.");
            var start = new ProcessStartInfo(executable)
            {
                WorkingDirectory = Environment.SystemDirectory,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };
            start.ArgumentList.Add("--property-share-update");
            start.ArgumentList.Add(encoded);
            using var worker = Process.Start(start) ?? throw new IOException("Windows did not start the approved share operation.");
            worker.WaitForExit();
            Check(worker.ExitCode);
        }
    }

    internal static int RunWorker(string encoded)
    {
        if (!IsAdministrator()) return AccessDenied;
        if (encoded.Length == 0 || encoded.Length > MaximumEncodedRequest) return InvalidData;
        try
        {
            if (JsonSerializer.Deserialize<Request>(Convert.FromBase64String(encoded)) is not { } request) return InvalidData;
            Validate(request);
            ApplyCore(request);
            return 0;
        }
        catch (Win32Exception error) { return error.NativeErrorCode; }
        catch (UnauthorizedAccessException) { return AccessDenied; }
        catch (Exception error) when (ItemPermissions.IsExpectedError(error) || error is JsonException or FormatException)
        {
            // Do not start the file manager or a generic command on an invalid elevated request.
            return InvalidData;
        }
    }

    static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    static void ApplyCore(Request request)
    {
        if (request.Action == Operation.Create)
        {
            if (!Directory.Exists(request.Path)) throw new Win32Exception(3);
            var acl = new RawAcl(GenericAcl.AclRevision, 1);
            acl.InsertAce(0, ItemPermissions.CreateAce(Rule(request)));
            Save(request.Name, request.Path, request.Comment ?? "", request.MaximumUsers, NewDescriptor(acl), add: true);
            return;
        }

        var current = ReadByName(request.Name);
        if (current.SystemShare || !SamePath(current.Path, request.Path) ||
            !string.Equals(current.Version, request.Version, StringComparison.Ordinal))
            throw new Win32Exception(Retry);
        if (request.Action == Operation.Remove)
        {
            Check(NetShareDel(null, request.Name, 0));
            return;
        }
        if (request.Action == Operation.EditSettings)
        {
            Save(request.Name, current.Path, request.Comment ?? "", request.MaximumUsers, current.Security, add: false,
                type: current.Type);
            return;
        }

        var descriptor = current.Security ?? NewDescriptor(new RawAcl(GenericAcl.AclRevision, 1));
        if (descriptor.DiscretionaryAcl == null && request.Action == Operation.AddRule)
            descriptor.DiscretionaryAcl = new RawAcl(GenericAcl.AclRevision, 1);
        var index = request.Action == Operation.AddRule ? (int?)null : request.RuleIndex;
        var entry = request.Action == Operation.RemoveRule ? null : Rule(request);
        descriptor.DiscretionaryAcl = ItemPermissions.EditAcl(descriptor, index, entry);
        SetPermissions(request.Name, descriptor);
    }

    internal static void Validate(Request request)
    {
        if (!Enum.IsDefined(request.Action) || string.IsNullOrWhiteSpace(request.Name) || request.Name.Length > 80 ||
            request.Name.Any(character => char.IsControl(character) || "\"/\\[]:|<>+=;,?*".Contains(character)) ||
            request.Path == null || !IsLocalFolder(request.Path) || request.Path.Length > 32767 || request.Path.Contains('\0') ||
            request.MaximumUsers == 0 || request.Comment is { Length: > 256 } || request.Comment?.Contains('\0') == true)
            throw new ArgumentException("Enter a valid share name, folder, and user limit.");
        if (request.Action == Operation.Create)
        {
            if (IsReservedShare(request.Name) || request.Deny) throw new ArgumentException("Choose a regular share name and an allowed account.");
        }
        else if (request.Version is not { Length: 64 })
            throw new ArgumentException("Refresh the share information before editing.");
        if (request.Action is Operation.EditRule or Operation.RemoveRule && request.RuleIndex < 0)
            throw new ArgumentException("Choose a share permission to edit.");
        if (request.Action is Operation.Create or Operation.AddRule or Operation.EditRule) _ = Rule(request);
    }

    static bool IsReservedShare(string name) => name.Equals("ADMIN$", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("IPC$", StringComparison.OrdinalIgnoreCase) || name.Equals("print$", StringComparison.OrdinalIgnoreCase) ||
        name.Length == 2 && char.IsAsciiLetter(name[0]) && name[1] == '$';

    static ItemPermissions.Entry Rule(Request request)
    {
        if (request.AccountSid == null || request.Rights == 0) throw new ArgumentException("Choose an account and share permissions.");
        return new(new SecurityIdentifier(request.AccountSid), request.Deny ? AceQualifier.AccessDenied : AceQualifier.AccessAllowed,
            AceFlags.None, request.Rights);
    }

    static bool SamePath(string? left, string right) => left != null &&
        string.Equals(Path.TrimEndingDirectorySeparator(left), Path.TrimEndingDirectorySeparator(right), StringComparison.OrdinalIgnoreCase);

    static RawSecurityDescriptor NewDescriptor(RawAcl acl) =>
        new(ControlFlags.DiscretionaryAclPresent | ControlFlags.SelfRelative, null, null, null, acl);

    static Share ReadByName(string name)
    {
        var status = NetShareGetInfo(null, name, ShareLevel, out var buffer);
        try
        {
            Check(status);
            return FromNative(Marshal.PtrToStructure<ShareInfo>(buffer));
        }
        finally { if (buffer != IntPtr.Zero) NetApiBufferFree(buffer); }
    }

    static Share FromNative(ShareInfo native) => new(native.Name ?? "", native.Path ?? "", native.Remark ?? "", native.Type,
        native.MaximumUsers, native.ActiveUsers, native.Descriptor == IntPtr.Zero ? null : ItemPermissions.CopyDescriptor(native.Descriptor));

    static void Save(string name, string path, string comment, uint maximumUsers, RawSecurityDescriptor? descriptor, bool add,
        uint type = 0)
    {
        WithDescriptor(descriptor, pointer =>
        {
            var native = new ShareInfo { Name = name, Path = path, Remark = comment, MaximumUsers = maximumUsers, Descriptor = pointer, Type = type };
            Check(add ? NetShareAdd(null, ShareLevel, ref native, out _) : NetShareSetInfo(null, name, ShareLevel, ref native, out _));
        });
    }

    static void SetPermissions(string name, RawSecurityDescriptor descriptor) => WithDescriptor(descriptor, pointer =>
    {
        var native = new SharePermissions { Descriptor = pointer };
        Check(SetSharePermissions(null, name, 1501, ref native, out _));
    });

    static void WithDescriptor(RawSecurityDescriptor? descriptor, Action<IntPtr> use)
    {
        if (descriptor == null) { use(IntPtr.Zero); return; }
        var buffer = new byte[descriptor.BinaryLength];
        descriptor.GetBinaryForm(buffer, 0);
        var pinned = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        try { use(pinned.AddrOfPinnedObject()); }
        finally { pinned.Free(); }
    }

    static void Check(int status)
    {
        if (status != 0) throw new Win32Exception(status, status switch
        {
            AccessDenied => "Windows requires permission to manage this share.",
            Retry => "The share changed. Refresh it before editing again.",
            2114 => "Windows file sharing is unavailable because the Server service is stopped.",
            2118 => "That network share name is already in use.",
            ShareNotFound => "The share no longer exists. Refresh the share list.",
            InvalidData => "Windows could not apply the requested share settings.",
            _ => new Win32Exception(status).Message
        });
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ShareInfo
    {
        internal string? Name;
        internal uint Type;
        internal string? Remark;
        internal uint Permissions, MaximumUsers, ActiveUsers;
        internal string? Path, Password;
        internal uint Reserved;
        internal IntPtr Descriptor;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SharePermissions { internal uint Reserved; internal IntPtr Descriptor; }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int NetShareEnum(string? server, int level, out IntPtr entries, uint preferredMaxLength,
        out int entriesRead, out uint total, ref uint resume);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int NetShareGetInfo(string? server, string name, int level, out IntPtr entry);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int NetShareAdd(string? server, int level, ref ShareInfo entry, out uint parameter);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int NetShareSetInfo(string? server, string name, int level, ref ShareInfo entry, out uint parameter);

    [DllImport("netapi32.dll", EntryPoint = "NetShareSetInfo", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int SetSharePermissions(string? server, string name, int level, ref SharePermissions permissions, out uint parameter);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int NetShareDel(string? server, string name, uint reserved);

    [DllImport("netapi32.dll", ExactSpelling = true)]
    static extern int NetApiBufferFree(IntPtr entries);
}
