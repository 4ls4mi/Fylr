using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Fylr;

sealed partial class FylrWindow
{
    const int AudioRender = 0;
    const int ConsoleAudioRole = 0;
    const uint AllComContexts = 0x17;
    const ushort WideStringVariant = 31;
    static readonly AudioPropertyKey EndpointFriendlyName = new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14);

    sealed record SoundOutput(string Id, string? Name, int VolumePercent, bool Muted);

    FrameworkElement BuildSoundApplet()
    {
        var controls = new StackPanel();
        var device = Text("", 14, Muted);
        device.TextWrapping = TextWrapping.Wrap;
        device.Margin = new Thickness(0, 0, 0, 10);
        controls.Children.Add(device);
        var volume = new Slider
        {
            Minimum = 0, Maximum = 100, TickFrequency = 1, IsSnapToTickEnabled = true,
            MaxWidth = 330, HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(0, 0, 0, 12)
        };
        AutomationProperties.SetName(volume, "Output volume");
        var label = new Label { Target = volume, Foreground = Ink, Padding = Box(0, 4) };
        controls.Children.Add(label);
        controls.Children.Add(volume);
        var mute = new CheckBox { Content = "Mute this output", Foreground = Ink, Margin = new Thickness(0, 0, 0, 10) };
        controls.Children.Add(mute);

        var actions = new WrapPanel();
        SoundOutput? current = null;
        var apply = new Button { Content = "Apply", Margin = new Thickness(0, 0, 8, 0) };
        apply.Click += (_, _) => ApplySoundSettings();
        var refresh = ButtonFor("Refresh output", Refresh);
        actions.Children.Add(apply);
        actions.Children.Add(refresh);
        controls.Children.Add(actions);

        volume.ValueChanged += (_, _) => ShowChanges();
        mute.Checked += (_, _) => ShowChanges();
        mute.Unchecked += (_, _) => ShowChanges();
        Refresh();
        return AppletSection("Playback output", controls);

        void ShowChanges()
        {
            var percentage = (int)volume.Value;
            label.Content = current == null ? "Volume" : "Volume " + (percentage / 100d).ToString("P0", CultureInfo.CurrentCulture);
            apply.IsEnabled = current != null && (percentage != current.VolumePercent || mute.IsChecked != current.Muted);
        }

        void Refresh()
        {
            SoundOutput? fresh = null;
            WithDefaultAudioOutput((endpoint, output) =>
            {
                endpoint.GetId(out var id);
                output.GetMasterVolumeLevelScalar(out var scalar);
                output.GetMute(out var isMuted);
                fresh = new SoundOutput(id, ReadEndpointName(endpoint), (int)Math.Round(Math.Clamp(scalar, 0, 1) * 100), isMuted);
                return true;
            });
            current = fresh;
            device.Text = current == null ? "Windows could not read a default playback device." :
                current.Name ?? "Default playback device";
            volume.IsEnabled = current != null;
            mute.IsEnabled = current != null;
            volume.Value = current?.VolumePercent ?? 0;
            mute.IsChecked = current?.Muted ?? false;
            ShowChanges();
        }

        void ApplySoundSettings()
        {
            if (current is not { } displayed) return;
            var requestedVolume = (int)volume.Value;
            var requestedMute = mute.IsChecked == true;
            var outputChanged = false;
            var applied = WithDefaultAudioOutput((endpoint, output) =>
            {
                endpoint.GetId(out var id);
                if (!string.Equals(id, displayed.Id, StringComparison.OrdinalIgnoreCase))
                {
                    outputChanged = true;
                    return false;
                }
                if (requestedVolume != displayed.VolumePercent)
                    output.SetMasterVolumeLevelScalar(requestedVolume / 100f, IntPtr.Zero);
                if (requestedMute != displayed.Muted)
                    output.SetMute(requestedMute, IntPtr.Zero);
                return true;
            });
            Refresh();
            Notify(applied ? "Sound settings applied." :
                outputChanged ? "The default playback device changed. Review the new output before applying." :
                "Windows could not apply every sound setting.");
        }
    }

    static bool WithDefaultAudioOutput(Func<SoundDevice, SoundEndpointVolume, bool> use)
    {
        SoundDeviceEnumerator? enumerator = null;
        SoundDevice? device = null;
        object? endpoint = null;
        try
        {
            enumerator = (SoundDeviceEnumerator)new SoundDeviceEnumeratorClass();
            enumerator.GetDefaultAudioEndpoint(AudioRender, ConsoleAudioRole, out device);
            var id = typeof(SoundEndpointVolume).GUID;
            device.Activate(in id, AllComContexts, IntPtr.Zero, out endpoint);
            return endpoint is SoundEndpointVolume output && use(device, output);
        }
        catch (COMException) { return false; }
        finally
        {
            if (endpoint != null) Marshal.ReleaseComObject(endpoint);
            if (device != null) Marshal.ReleaseComObject(device);
            if (enumerator != null) Marshal.ReleaseComObject(enumerator);
        }
    }

    static string? ReadEndpointName(SoundDevice device)
    {
        SoundPropertyStore? store = null;
        AudioPropertyVariant value = default;
        try
        {
            device.OpenPropertyStore(0, out store);
            store.GetValue(in EndpointFriendlyName, out value);
            return value.Type == WideStringVariant ? Marshal.PtrToStringUni(value.String) : null;
        }
        catch (COMException) { return null; }
        finally
        {
            PropVariantClear(ref value);
            if (store != null) Marshal.ReleaseComObject(store);
        }
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    class SoundDeviceEnumeratorClass;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface SoundDeviceEnumerator
    {
        void EnumAudioEndpoints(int flow, uint state, out IntPtr endpoints);
        void GetDefaultAudioEndpoint(int flow, int role, out SoundDevice endpoint);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface SoundDevice
    {
        void Activate(in Guid id, uint context, IntPtr activation, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
        void OpenPropertyStore(uint access, out SoundPropertyStore store);
        void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface SoundEndpointVolume
    {
        void RegisterControlChangeNotify(IntPtr callback);
        void UnregisterControlChangeNotify(IntPtr callback);
        void GetChannelCount(out uint count);
        void SetMasterVolumeLevel(float volume, IntPtr context);
        void SetMasterVolumeLevelScalar(float volume, IntPtr context);
        void GetMasterVolumeLevel(out float volume);
        void GetMasterVolumeLevelScalar(out float volume);
        void SetChannelVolumeLevel(uint channel, float volume, IntPtr context);
        void SetChannelVolumeLevelScalar(uint channel, float volume, IntPtr context);
        void GetChannelVolumeLevel(uint channel, out float volume);
        void GetChannelVolumeLevelScalar(uint channel, out float volume);
        void SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, IntPtr context);
        void GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface SoundPropertyStore
    {
        void GetCount(out uint count);
        void GetAt(uint index, out AudioPropertyKey key);
        void GetValue(in AudioPropertyKey key, out AudioPropertyVariant value);
    }

    [StructLayout(LayoutKind.Sequential)]
    readonly struct AudioPropertyKey(Guid category, uint property)
    {
        public readonly Guid Category = category;
        public readonly uint Property = property;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct AudioPropertyBlob
    {
        public uint Size;
        public IntPtr Pointer;
    }

    [StructLayout(LayoutKind.Explicit)]
    struct AudioPropertyVariant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public IntPtr String;
        [FieldOffset(8)] public AudioPropertyBlob Blob;
    }

    [DllImport("ole32.dll", ExactSpelling = true)]
    static extern int PropVariantClear(ref AudioPropertyVariant value);
}
