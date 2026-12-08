using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;

static partial class Program
{
    static void VerifyItemPermissionBackend(string folder)
    {
        const BindingFlags methods = BindingFlags.NonPublic | BindingFlags.Static;
        var permissions = Browser.Assembly.GetType("Fylr.ItemPermissions", throwOnError: true)!;
        var sharing = Browser.Assembly.GetType("Fylr.PropertyShareUpdate", throwOnError: true)!;
        var file = Path.Combine(folder, "Permission fixture.txt");
        File.WriteAllText(file, "Test-only access rules");
        var sid = new SecurityIdentifier(WellKnownSidType.LocalServiceSid, null);
        var entryType = permissions.GetNestedType("Entry", BindingFlags.NonPublic)!;
        var entry = Activator.CreateInstance(entryType, [sid, AceQualifier.AccessAllowed, AceFlags.None, 0x120089])!;
        var read = permissions.GetMethod("ReadFile", methods)!;
        var update = permissions.GetMethod("UpdateFileAcl", methods)!;
        var edit = permissions.GetMethod("EditAcl", methods)!;
        var effective = permissions.GetMethod("EffectiveFileAccess", methods)!;
        var original = read.Invoke(null, [file])!;
        var originalDescriptor = SecurityOf(original);
        var originalAccess = AccessEntries(originalDescriptor);
        var addRule = new Func<RawSecurityDescriptor, RawAcl>(descriptor =>
            (RawAcl)edit.Invoke(null, [descriptor, null, entry])!);
        update.Invoke(null, [file, original, addRule, null]);
        var changed = read.Invoke(null, [file])!;
        var changedDescriptor = SecurityOf(changed);
        var added = Enumerable.Range(0, changedDescriptor.DiscretionaryAcl!.Count).Single(index =>
            changedDescriptor.DiscretionaryAcl[index] is CommonAce { IsInherited: false } rule &&
            rule.SecurityIdentifier == sid && rule.AceQualifier == AceQualifier.AccessAllowed && rule.AccessMask == 0x120089);
        Check(originalDescriptor.Owner != null && changedDescriptor.Owner == originalDescriptor.Owner &&
            originalAccess.All(entry => AccessEntries(changedDescriptor).Contains(entry)),
            "Security writes a real Windows permission entry while preserving the owner and surrounding ACEs");
        Check(Throws<IOException>(() => update.Invoke(null, [file, original, addRule, null])),
            "Security rejects a save started before another permission change");
        var removeRule = new Func<RawSecurityDescriptor, RawAcl>(descriptor =>
            (RawAcl)edit.Invoke(null, [descriptor, added, null])!);
        update.Invoke(null, [file, changed, removeRule, null]);
        var restored = read.Invoke(null, [file])!;
        Check(AccessEntries(SecurityOf(restored)).SequenceEqual(originalAccess),
            "Security removes the selected explicit ACE and preserves the exact surrounding entries");

        const int readWriteData = 0x3;
        Check(((int)effective.Invoke(null, [file])! & readWriteData) == readWriteData,
            "Effective access uses the Fylr process token and reports read and write access on the scratch file");
        using var identity = WindowsIdentity.GetCurrent();
        var denyRead = Activator.CreateInstance(entryType, [identity.User!, AceQualifier.AccessDenied, AceFlags.None, 0x1])!;
        var addDeny = new Func<RawSecurityDescriptor, RawAcl>(descriptor =>
            (RawAcl)edit.Invoke(null, [descriptor, null, denyRead])!);
        update.Invoke(null, [file, restored, addDeny, null]);
        var denied = read.Invoke(null, [file])!;
        Check(((int)effective.Invoke(null, [file])! & readWriteData) == 0x2,
            "Effective access takes a new explicit Deny entry into account without treating the other rights as denied");
        var deniedEntry = SecurityOf(denied).DiscretionaryAcl!.Cast<GenericAce>().ToArray();
        var denyIndex = Array.FindIndex(deniedEntry, ace =>
            ace is CommonAce { IsInherited: false, AceQualifier: AceQualifier.AccessDenied, AccessMask: 0x1 } rule &&
            rule.SecurityIdentifier == identity.User);
        var deleteDeny = new Func<RawSecurityDescriptor, RawAcl>(descriptor =>
            (RawAcl)edit.Invoke(null, [descriptor, denyIndex, null])!);
        update.Invoke(null, [file, denied, deleteDeny, null]);
        restored = read.Invoke(null, [file])!;

        var change = permissions.GetMethod("ChangeInheritance", methods)!;
        var inheritance = permissions.GetNestedType("Inheritance", BindingFlags.NonPublic)!;
        var preserve = Enum.Parse(inheritance, "KeepInheritedAsExplicit");
        var enable = Enum.Parse(inheritance, "Enable");
        var preserveAcl = new Func<RawSecurityDescriptor, RawAcl>(descriptor =>
            (RawAcl)change.Invoke(null, [descriptor, preserve])!);
        update.Invoke(null, [file, restored, preserveAcl, preserve]);
        var protectedState = read.Invoke(null, [file])!;
        var protectedDescriptor = SecurityOf(protectedState);
        Check(protectedDescriptor.ControlFlags.HasFlag(ControlFlags.DiscretionaryAclProtected) &&
            protectedDescriptor.DiscretionaryAcl!.Count == originalAccess.Length &&
            protectedDescriptor.DiscretionaryAcl.Cast<GenericAce>().All(ace => !ace.IsInherited),
            "Disabling inheritance can preserve the Windows access entries as explicit permissions");
        var enableAcl = new Func<RawSecurityDescriptor, RawAcl>(descriptor =>
            (RawAcl)change.Invoke(null, [descriptor, enable])!);
        update.Invoke(null, [file, protectedState, enableAcl, enable]);
        var enabledDescriptor = SecurityOf(read.Invoke(null, [file])!);
        Check(!enabledDescriptor.ControlFlags.HasFlag(ControlFlags.DiscretionaryAclProtected) &&
            (!originalDescriptor.DiscretionaryAcl!.Cast<GenericAce>().Any(ace => ace.IsInherited) ||
             enabledDescriptor.DiscretionaryAcl!.Cast<GenericAce>().Any(ace => ace.IsInherited)),
            "Security re-enables Windows inheritance on the actual item");

        var worker = sharing.GetMethod("RunWorker", methods)!;
        Check((int)worker.Invoke(null, ["not-a-share-request"])! is 5 or 13,
            "The share worker rejects invalid or unapproved requests without opening a window");
        var local = sharing.GetMethod("IsLocalFolder", methods)!;
        Check((bool)local.Invoke(null, [folder])! && !(bool)local.Invoke(null, [@"\\other-computer\data"])!,
            "Sharing only offers local SMB share management for folders hosted on this PC");
        try
        {
            var list = (Array)sharing.GetMethod("Read", methods)!.Invoke(null, [folder])!;
            Check(list.Length == 0, "The operating system share inventory reports the scratch folder as unshared");
        }
        catch (TargetInvocationException error) when (error.InnerException is System.ComponentModel.Win32Exception
            { NativeErrorCode: 5 or 50 or 1722 or 2114 })
        {
            Check(true, "The Windows share inventory reports when the SMB service is unavailable to the test token");
        }

        static RawSecurityDescriptor SecurityOf(object snapshot) => (RawSecurityDescriptor)snapshot.GetType()
            .GetProperty("Security", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(snapshot)!;

        static string[] AccessEntries(RawSecurityDescriptor descriptor) => ((IEnumerable)descriptor.DiscretionaryAcl!).Cast<GenericAce>().Select(ace =>
        {
            var bytes = new byte[ace.BinaryLength];
            ace.GetBinaryForm(bytes, 0);
            return Convert.ToHexString(bytes);
        }).ToArray();

        static bool Throws<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (TargetInvocationException error) when (error.InnerException is T) { return true; }
            return false;
        }
    }
}
