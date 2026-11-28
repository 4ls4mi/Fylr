using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Fylr;

internal static partial class NativeDeviceManager
{
    const uint Present = 0x02, AllClasses = 0x04;
    const uint DeviceDescription = 0, ClassName = 7, Manufacturer = 11, FriendlyName = 12, Location = 13;
    const uint Started = 0x08, HasProblem = 0x0400, Disableable = 0x2000, DisabledProblem = 22;
    const uint StringProperty = 0x12;
    const int BufferTooSmall = 122, NoMoreItems = 259, UserCancelled = 1223, RestartRequired = 3010;
    static readonly Guid DriverPropertySet = new("A8B865DD-2E3D-4094-AD97-E593A70C75D6");
    static readonly SemaphoreSlim DeviceOperations = new(1, 1);

    internal enum Operation { Scan, Enable, Disable, Restart }

    internal sealed record Device(string InstanceId, string Name, string Class, string Category, string? Manufacturer,
        string? Location, string? DriverVersion, string? DriverProvider, uint? Flags, uint? Problem)
    {
        public bool Disabled => Problem == DisabledProblem;
        public bool CanDisable => !Disabled && Flags is uint flags && (flags & Disableable) != 0;
        public bool IsStarted => Flags is uint flags && (flags & Started) != 0;
        public string Status => Problem switch
        {
            DisabledProblem => "Disabled (code 22)",
            1 => "Driver is missing or the device is not configured (code 1)",
            10 => "Device could not start (code 10)",
            12 => "Insufficient resources (code 12)",
            14 => "Windows restart required (code 14)",
            18 => "Reinstall the driver (code 18)",
            28 => "Driver is missing (code 28)",
            31 => "Windows could not load the required drivers (code 31)",
            43 => "Windows stopped this device after it reported a problem (code 43)",
            uint code => $"Device problem (code {code})",
            null when Flags == null => "Status unavailable",
            null when IsStarted => "Working",
            _ => "Present, not started"
        };
    }

    internal static bool CanManage => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041);

    internal static List<Device> ReadDevices()
    {
        var devices = SetupDiGetClassDevsW(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, Present | AllClasses);
        if (devices == new IntPtr(-1)) throw new Win32Exception(Marshal.GetLastPInvokeError());
        try
        {
            var inventory = new List<Device>();
            var classes = new Dictionary<Guid, string>();
            for (uint index = 0; ; index++)
            {
                var device = new DeviceInfo { Size = (uint)Marshal.SizeOf<DeviceInfo>() };
                if (!SetupDiEnumDeviceInfo(devices, index, ref device))
                {
                    var error = Marshal.GetLastPInvokeError();
                    if (error == NoMoreItems) return inventory;
                    throw new Win32Exception(error);
                }

                var id = new StringBuilder(512);
                // A hot-unplug may remove this instance while enumeration is in progress.
                if (!SetupDiGetDeviceInstanceIdW(devices, ref device, id, (uint)id.Capacity, out _)) continue;
                var instanceId = id.ToString();
                var group = ReadRegistryString(devices, ref device, ClassName) ?? "";
                if (!classes.TryGetValue(device.Class, out var category))
                {
                    var description = new StringBuilder(512);
                    category = SetupDiGetClassDescriptionW(in device.Class, description, (uint)description.Capacity, out _)
                        ? description.ToString()
                        : string.IsNullOrWhiteSpace(group) ? "Other devices" : group;
                    classes.Add(device.Class, category);
                }

                var name = ReadRegistryString(devices, ref device, FriendlyName) ??
                    ReadRegistryString(devices, ref device, DeviceDescription) ?? instanceId;
                var gotStatus = CM_Get_DevNode_Status(out var flags, out var problem, device.Instance, 0) == 0;
                inventory.Add(new Device(instanceId, name, group, category,
                    ReadRegistryString(devices, ref device, Manufacturer), ReadRegistryString(devices, ref device, Location),
                    ReadDriverString(devices, ref device, 3), ReadDriverString(devices, ref device, 9),
                    gotStatus ? flags : null, gotStatus && (flags & HasProblem) != 0 ? problem : null));
            }
        }
        finally { SetupDiDestroyDeviceInfoList(devices); }
    }

    readonly record struct DeviceValue(uint Kind, byte[] Buffer, uint Size);

    static DeviceValue? ReadRegistryValue(IntPtr devices, ref DeviceInfo device, uint property)
    {
        var buffer = new byte[512];
        if (!SetupDiGetDeviceRegistryPropertyW(devices, ref device, property, out var kind,
            buffer, (uint)buffer.Length, out var size))
        {
            if (Marshal.GetLastPInvokeError() != BufferTooSmall) return null;
            buffer = new byte[size];
            if (!SetupDiGetDeviceRegistryPropertyW(devices, ref device, property, out kind,
                buffer, (uint)buffer.Length, out size)) return null;
        }
        return size <= buffer.Length ? new DeviceValue(kind, buffer, size) : null;
    }

    static string? ReadRegistryString(IntPtr devices, ref DeviceInfo device, uint property) =>
        ReadRegistryValue(devices, ref device, property) is { Kind: 1 } value
            ? DecodeString(value.Buffer, value.Size) : null;

    static DeviceValue? ReadDriverValue(IntPtr devices, ref DeviceInfo device, uint property)
    {
        var key = new DevicePropertyKey(DriverPropertySet, property);
        var buffer = new byte[512];
        if (!SetupDiGetDevicePropertyW(devices, ref device, in key, out var kind, buffer, (uint)buffer.Length, out var size, 0))
        {
            if (Marshal.GetLastPInvokeError() != BufferTooSmall) return null;
            buffer = new byte[size];
            if (!SetupDiGetDevicePropertyW(devices, ref device, in key, out kind, buffer,
                (uint)buffer.Length, out size, 0)) return null;
        }
        return size <= buffer.Length ? new DeviceValue(kind, buffer, size) : null;
    }

    static string? ReadDriverString(IntPtr devices, ref DeviceInfo device, uint property) =>
        ReadDriverValue(devices, ref device, property) is { Kind: StringProperty } value
            ? DecodeString(value.Buffer, value.Size) : null;

    static string? DecodeString(byte[] buffer, uint size)
    {
        if (size == 0 || size > buffer.Length) return null;
        var value = Encoding.Unicode.GetString(buffer, 0, (int)size).TrimEnd('\0');
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    internal static Task<string> ApplyAsync(Operation operation, Device? device)
    {
        if (!CanManage) return Task.FromResult("This action requires Windows 10 version 2004 or later.");
        var command = operation switch
        {
            Operation.Scan => "/scan-devices",
            Operation.Enable => "/enable-device",
            Operation.Disable => "/disable-device",
            Operation.Restart => "/restart-device",
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        };
        if (operation != Operation.Scan && (device == null || !device.InstanceId.Contains('\\') ||
            device.InstanceId.StartsWith('/') || device.InstanceId.StartsWith('-')))
            return Task.FromResult("Windows did not report a valid device instance ID.");
        return RunDeviceCommand(operation == Operation.Scan ? [command] : [command, device!.InstanceId],
            exit => exit switch
            {
                0 => operation == Operation.Scan ? "Hardware scan completed." : "Device action completed.",
                RestartRequired => "Restart Windows to finish this change.",
                _ => $"Windows could not complete the device action (code {exit})."
            });
    }

    static async Task<string> RunDeviceCommand(string[] arguments, Func<int, string> result)
    {
        if (!DeviceOperations.Wait(0)) return "Another device action is in progress.";
        try
        {
            // Launch the trusted tool directly. No console shell, forced disable, or reboot flags.
            return result(await WindowsManagementQuery.RunApprovedTool("pnputil.exe", arguments).ConfigureAwait(false));
        }
        catch (Win32Exception error) when (error.NativeErrorCode == UserCancelled)
        {
            return "Administrator approval was canceled.";
        }
        catch (Win32Exception error)
        {
            return $"Windows could not start the device operation (code {error.NativeErrorCode}).";
        }
        catch (Exception error) when (WindowsManagementQuery.ExpectedFailure(error))
        {
            return "Windows could not start the device operation.";
        }
        finally { DeviceOperations.Release(); }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct DeviceInfo
    {
        public uint Size;
        public Guid Class;
        public uint Instance;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    readonly struct DevicePropertyKey(Guid category, uint property)
    {
        public readonly Guid Category = category;
        public readonly uint Property = property;
    }

    [DllImport("setupapi.dll", ExactSpelling = true, SetLastError = true)]
    static extern IntPtr SetupDiGetClassDevsW(IntPtr classId, IntPtr enumerator, IntPtr parent, uint flags);
    [DllImport("setupapi.dll", SetLastError = true)]
    static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint index, ref DeviceInfo device);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    static extern bool SetupDiGetDeviceInstanceIdW(IntPtr set, ref DeviceInfo device, StringBuilder id, uint capacity, out uint required);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    static extern bool SetupDiGetClassDescriptionW(in Guid classId, StringBuilder description, uint capacity, out uint required);
    [DllImport("setupapi.dll", ExactSpelling = true, SetLastError = true)]
    static extern bool SetupDiGetDeviceRegistryPropertyW(IntPtr set, ref DeviceInfo device, uint key, out uint kind,
        [Out] byte[] buffer, uint capacity, out uint required);
    [DllImport("setupapi.dll", ExactSpelling = true, SetLastError = true)]
    static extern bool SetupDiGetDevicePropertyW(IntPtr set, ref DeviceInfo device, in DevicePropertyKey key, out uint kind,
        [Out] byte[] buffer, uint capacity, out uint required, uint flags);
    [DllImport("setupapi.dll")]
    static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("cfgmgr32.dll")]
    static extern uint CM_Get_DevNode_Status(out uint flags, out uint problem, uint instance, uint reserved);
}
