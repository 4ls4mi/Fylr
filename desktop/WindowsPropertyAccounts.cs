using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;

namespace Fylr;

internal static class WindowsPropertyAccounts
{
    internal sealed record Choice(SecurityIdentifier Sid, string Account)
    {
        public override string ToString() => Account;
    }

    internal sealed record Catalog(Choice[] Choices, bool LocalAccountsComplete);

    static readonly WellKnownSidType[] CommonAccounts =
    [
        WellKnownSidType.WorldSid, WellKnownSidType.AuthenticatedUserSid,
        WellKnownSidType.BuiltinAdministratorsSid, WellKnownSidType.BuiltinUsersSid, WellKnownSidType.BuiltinGuestsSid,
        WellKnownSidType.LocalSystemSid, WellKnownSidType.LocalServiceSid, WellKnownSidType.NetworkServiceSid,
        WellKnownSidType.CreatorOwnerSid, WellKnownSidType.CreatorGroupSid
    ];

    internal static Catalog Read(CancellationToken cancellation)
    {
        var result = new Dictionary<SecurityIdentifier, Choice>();
        using var identity = WindowsIdentity.GetCurrent();
        if (identity.User is { } current) Add(current);
        foreach (var type in CommonAccounts) Add(new SecurityIdentifier(type, null));
        var users = ReadLocalNames(groups: false);
        var groups = ReadLocalNames(groups: true);
        return new(result.Values.OrderBy(value => value.Account, StringComparer.CurrentCultureIgnoreCase).ToArray(), users && groups);

        void Add(SecurityIdentifier sid)
        {
            cancellation.ThrowIfCancellationRequested();
            if (result.ContainsKey(sid)) return;
            var name = ItemPermissions.AccountName(sid);
            if (name != sid.Value) result.Add(sid, new(sid, name));
        }

        bool ReadLocalNames(bool groups)
        {
            const uint moreData = 234, normalAccounts = 2, preferredBytes = 32 * 1024;
            uint userResume = 0;
            nuint groupResume = 0;
            while (true)
            {
                cancellation.ThrowIfCancellationRequested();
                var previous = groups ? groupResume : userResume;
                var status = groups
                    ? NetLocalGroupEnum(null, 0, out var buffer, preferredBytes, out var count, out _, ref groupResume)
                    : NetUserEnum(null, 0, normalAccounts, out buffer, preferredBytes, out count, out _, ref userResume);
                try
                {
                    if (status is not (0 or moreData)) return false;
                    for (var index = 0; index < count; index++)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        var name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(buffer, checked(index * IntPtr.Size)));
                        if (string.IsNullOrEmpty(name)) continue;
                        var sid = TryResolve(Environment.MachineName + "\\" + name);
                        if (sid == null && groups) sid = TryResolve("BUILTIN\\" + name);
                        if (sid != null) Add(sid);
                    }
                }
                finally { if (buffer != IntPtr.Zero) NetApiBufferFree(buffer); }
                if (status == 0) return true;
                if (count == 0 || previous == (groups ? groupResume : userResume)) return false;
            }
        }
    }

    internal static Choice Find(string value)
    {
        var sid = ItemPermissions.ResolveAccount(value);
        var account = ItemPermissions.AccountName(sid);
        if (account == sid.Value) throw new ArgumentException("Windows could not look up this user or group.");
        return new(sid, account);
    }

    static SecurityIdentifier? TryResolve(string qualifiedName)
    {
        try { return (SecurityIdentifier)new NTAccount(qualifiedName).Translate(typeof(SecurityIdentifier)); }
        catch (SystemException error) when (error is IdentityNotMappedException or ArgumentException or
            System.Security.SecurityException or UnauthorizedAccessException) { return null; }
    }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern uint NetUserEnum(string? serverName, uint level, uint filter, out IntPtr handle, uint preferredMaximumLength,
        out int entriesRead, out uint totalEntries, ref uint resumeHandle);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern uint NetLocalGroupEnum(string? serverName, uint level, out IntPtr handle, uint preferredMaximumLength,
        out int entriesRead, out uint totalEntries, ref nuint resumeHandle);

    [DllImport("netapi32.dll", ExactSpelling = true)]
    static extern uint NetApiBufferFree(IntPtr buffer);
}
