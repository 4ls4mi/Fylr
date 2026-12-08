using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Fylr;

sealed partial class FylrWindow
{
    void PopulateShellDetails(StackPanel page, TabControl tabs, TabItem tab, ItemPropertyDetails item,
        CancellationToken cancellation)
    {
        var metadata = new StackPanel();
        metadata.Children.Add(Text("File metadata", 14, Ink, FontWeights.SemiBold));
        var fields = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        metadata.Children.Add(fields);
        var status = Text("Select Details to read embedded metadata.", 12, Muted);
        status.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        metadata.Children.Add(status);
        var outer = PickerBand(metadata, "FylrPickerActionFill", new Thickness(1), new Thickness(12));
        outer.CornerRadius = new CornerRadius(9);
        outer.Margin = new Thickness(0, 0, 0, 10);
        page.Children.Add(outer);
        var loaded = false;
        tabs.SelectionChanged += (_, args) =>
        {
            if (args.OriginalSource == tabs && tabs.SelectedItem == tab && !loaded) _ = Read();
        };

        async Task Read()
        {
            if (cancellation.IsCancellationRequested) return;
            loaded = true;
            status.Text = "Reading embedded metadata…";
            try
            {
                var values = await Task.Run(() => ItemMetadata.Read(item.Path), cancellation).ConfigureAwait(false);
                if (!cancellation.IsCancellationRequested) await page.Dispatcher.InvokeAsync(() => Display(values));
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            catch (Exception error) when (error is COMException or UnauthorizedAccessException or IOException)
            {
                if (!cancellation.IsCancellationRequested) await page.Dispatcher.InvokeAsync(() => status.Text = error.Message);
            }
        }

        void Display(ItemMetadata.Field[] values)
        {
            fields.Children.Clear();
            var editors = new List<(ItemMetadata.Field Field, TextBox Text)>();
            foreach (var field in values)
            {
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
                var label = Text(field.Label, 12, Muted);
                label.Width = 118;
                Put(row, label);
                var editor = new TextBox
                {
                    Text = field.Value, IsReadOnly = !field.Editable, TextWrapping = TextWrapping.Wrap,
                    Padding = new Thickness(6, 3, 6, 3), AcceptsReturn = field.Multiple,
                    VerticalScrollBarVisibility = field.Multiple ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden,
                    MaxHeight = 105
                };
                editor.SetResourceReference(Control.BackgroundProperty, "FylrFieldFill");
                editor.SetResourceReference(Control.BorderBrushProperty, "FylrFieldEdge");
                AutomationProperties.SetName(editor, field.Label);
                Put(row, editor);
                fields.Children.Add(row);
                if (field.Editable) editors.Add((field, editor));
            }
            status.Text = values.Length == 0 ? "No embedded metadata is available for this file." :
                editors.Count == 0 ? "This file’s metadata is read-only." : "Enter one author or tag per line. Clear a field to remove its saved value.";
            if (editors.Count == 0) return;
            var save = PickerAction("\uE73E", "Save metadata", () => _ = Save());
            save.IsEnabled = false;
            AutomationProperties.SetAutomationId(save, "FylrFileMetadataApply");
            fields.Children.Add(save);
            foreach (var (_, editor) in editors)
                editor.TextChanged += (_, _) => save.IsEnabled = editors.Any(value => value.Field.Value != value.Text.Text);

            async Task Save()
            {
                var edits = editors.Where(value => value.Field.Value != value.Text.Text)
                    .Select(value => new ItemMetadata.Edit(value.Field, value.Text.Text)).ToArray();
                if (edits.Length == 0) return;
                fields.IsEnabled = false;
                status.Text = "Saving metadata…";
                try
                {
                    var saved = await Task.Run(() =>
                    {
                        ItemMetadata.Write(item.Path, edits);
                        return ItemMetadata.Read(item.Path);
                    }, cancellation).ConfigureAwait(false);
                    if (!cancellation.IsCancellationRequested)
                        await page.Dispatcher.InvokeAsync(() => { Display(saved); status.Text = "Metadata saved."; });
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
                catch (Exception error) when (error is COMException or UnauthorizedAccessException or IOException or ArgumentException)
                {
                    if (!cancellation.IsCancellationRequested)
                        await page.Dispatcher.InvokeAsync(() => status.Text = error.Message);
                }
                finally
                {
                    if (!cancellation.IsCancellationRequested) await page.Dispatcher.InvokeAsync(() => fields.IsEnabled = true);
                }
            }
        }
    }
}

internal static class ItemMetadata
{
    internal sealed record Field(string Key, string Label, string Value, bool Multiple, bool Editable);
    internal sealed record Edit(Field Original, string Value);
    static readonly Guid StoreId = new("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");
    static readonly Guid RecycleProperties = new("9B174B33-40FF-11D2-A27E-00C04FC30871");
    // Only expose editing for schema types handled below. Further fields use the Windows display formatter.
    static readonly (string Key, string Label, bool Multiple, bool Editable)[] Fields =
    [
        ("System.Title", "Title", false, true), ("System.Subject", "Subject", false, true),
        ("System.Author", "Authors", true, true), ("System.Keywords", "Tags", true, true), ("System.Comment", "Comments", false, true),
        ("System.Image.Dimensions", "Dimensions", false, false), ("System.Image.BitDepth", "Bit depth", false, false),
        ("System.Photo.DateTaken", "Date taken", false, false), ("System.Photo.CameraManufacturer", "Camera maker", false, false),
        ("System.Photo.CameraModel", "Camera model", false, false), ("System.Media.Duration", "Duration", false, false),
        ("System.Audio.EncodingBitrate", "Audio bitrate", false, false), ("System.Music.AlbumTitle", "Album", false, false),
        ("System.Music.Artist", "Artist", false, false), ("System.Music.Genre", "Genre", false, false),
        ("System.Video.FrameWidth", "Frame width", false, false), ("System.Video.FrameHeight", "Frame height", false, false),
        ("System.Video.FrameRate", "Frame rate", false, false), ("System.Document.PageCount", "Pages", false, false)
    ];

    internal static Field[] Read(string path)
    {
        var values = new Dictionary<string, Field>(StringComparer.Ordinal);
        // A writable handler can require exclusive access. Release it before opening
        // the Shell's read store, which can keep another handle to the same file.
        if (Open(path, IntPtr.Zero, 2, in StoreId, out var writableStore) >= 0)
        {
            try
            {
                if (writableStore is IPropertyStoreCapabilities capability)
                    foreach (var (name, label, multiple, editableField) in Fields)
                    {
                        if (!editableField || PSGetPropertyKeyFromName(name, out var key) < 0 ||
                            capability.IsPropertyWritable(in key) != 0) continue;
                        values.Add(name, new(name, label, ReadValue(writableStore, in key, multiple, forDisplay: false), multiple, true));
                    }
            }
            finally { Marshal.ReleaseComObject(writableStore); }
        }
        if (Open(path, IntPtr.Zero, 0, in StoreId, out var store) >= 0)
        {
            try
            {
                foreach (var (name, label, multiple, editableField) in Fields)
                {
                    if (values.ContainsKey(name) || PSGetPropertyKeyFromName(name, out var key) < 0) continue;
                    var value = ReadValue(store, in key, multiple, forDisplay: !editableField);
                    if (value.Length > 0) values.Add(name, new(name, label, value, multiple, false));
                }
            }
            finally { Marshal.ReleaseComObject(store); }
        }
        return Fields.Where(field => values.ContainsKey(field.Key)).Select(field => values[field.Key]).ToArray();
    }

    internal static NamespaceItemDetails? ReadRecycledItem(IntPtr item)
    {
        if (SHGetPropertyStoreFromIDList(item, 0, in StoreId, out var store) < 0 || store == null) return null;
        try
        {
            var originKey = new PropertyKey { Format = RecycleProperties, Id = 2 };
            var deletedKey = new PropertyKey { Format = RecycleProperties, Id = 3 };
            var origin = ReadValue(store, in originKey, multiple: false, forDisplay: false);
            var deleted = ReadNumber(in deletedKey, 64) is { } ticks && ticks > 0 && ticks < 2650467744000000000L
                ? DateTime.FromFileTimeUtc(ticks).ToLocalTime() : (DateTime?)null;
            var type = PSGetPropertyKeyFromName("System.ItemTypeText", out var typeKey) >= 0
                ? ReadValue(store, in typeKey, multiple: false, forDisplay: false) : null;
            var bytes = PSGetPropertyKeyFromName("System.Size", out var sizeKey) >= 0 ? ReadNumber(in sizeKey, 21) : null;
            return new(origin.Length == 0 ? null : origin, deleted, type, bytes is >= 0 ? bytes : null);

            long? ReadNumber(in PropertyKey key, ushort variant)
            {
                var result = store.GetValue(in key, out var value);
                try { return result >= 0 && value.Type == variant ? value.Data.Number : null; }
                finally { PropVariantClear(ref value); }
            }
        }
        finally { Marshal.ReleaseComObject(store); }
    }

    internal static void Write(string path, Edit[] edits)
    {
        Marshal.ThrowExceptionForHR(Open(path, IntPtr.Zero, 2, in StoreId, out var store));
        try
        {
            foreach (var edit in edits)
            {
                if (!Fields.Any(field => field.Key == edit.Original.Key && field.Editable && field.Multiple == edit.Original.Multiple))
                    throw new ArgumentException("This field cannot be edited.");
                Marshal.ThrowExceptionForHR(PSGetPropertyKeyFromName(edit.Original.Key, out var key));
                if (store is not IPropertyStoreCapabilities capability || capability.IsPropertyWritable(in key) != 0)
                    throw new IOException("The file handler no longer allows edits to " + edit.Original.Label + ".");
                if (ReadValue(store, in key, edit.Original.Multiple, forDisplay: false) != edit.Original.Value)
                    throw new IOException("The file’s metadata changed. Close and reopen Properties to read the latest values.");
                var value = default(PropertyVariant);
                try
                {
                    if (edit.Value.Length > 32767 || edit.Value.Contains('\0'))
                        throw new ArgumentException("The metadata value is too long or contains invalid characters.");
                    if (edit.Original.Multiple)
                    {
                        var lines = edit.Value.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                        if (lines.Length > 0)
                            Marshal.ThrowExceptionForHR(InitPropVariantFromStringVector(lines, (uint)lines.Length, out value));
                    }
                    else if (edit.Value.Length > 0)
                    {
                        value.Type = 31; // VT_LPWSTR
                        value.Data.Pointer = Marshal.StringToCoTaskMemUni(edit.Value);
                    }
                    Marshal.ThrowExceptionForHR(store.SetValue(in key, in value));
                }
                finally { PropVariantClear(ref value); }
            }
            Marshal.ThrowExceptionForHR(store.Commit());
        }
        finally { Marshal.ReleaseComObject(store); }
    }

    static string ReadValue(IPropertyStore store, in PropertyKey key, bool multiple, bool forDisplay)
    {
        var hr = store.GetValue(in key, out var value);
        try
        {
            if (hr < 0 || value.Type is 0 or 1) return "";
            if (multiple && value.Type == 0x101f)
            {
                var count = value.Data.Vector.Count;
                var values = new List<string>((int)count);
                for (uint index = 0; index < count; index++)
                {
                    var pointer = Marshal.ReadIntPtr(value.Data.Vector.Elements, (int)index * IntPtr.Size);
                    values.Add(Marshal.PtrToStringUni(pointer) ?? "");
                }
                return string.Join(Environment.NewLine, values);
            }
            var result = forDisplay ? PSFormatForDisplayAlloc(in key, in value, 0, out var text) :
                PropVariantToStringAlloc(in value, out text);
            try { return result >= 0 ? Marshal.PtrToStringUni(text) ?? "" : ""; }
            finally { Marshal.FreeCoTaskMem(text); }
        }
        finally { PropVariantClear(ref value); }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct PropertyKey { public Guid Format; public uint Id; }
    [StructLayout(LayoutKind.Sequential)]
    struct PropertyVariant { public ushort Type, Reserved1, Reserved2, Reserved3; public Value Data; }
    [StructLayout(LayoutKind.Explicit)]
    struct Value
    {
        [FieldOffset(0)] public IntPtr Pointer;
        [FieldOffset(0)] public long Number;
        [FieldOffset(0)] public StringVector Vector;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct StringVector { public uint Count; public IntPtr Elements; }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(in PropertyKey key, out PropertyVariant value);
        [PreserveSig] int SetValue(in PropertyKey key, in PropertyVariant value);
        [PreserveSig] int Commit();
    }
    [ComImport, Guid("C8E2D566-186E-4D49-BF41-6909EAD56ACC"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStoreCapabilities { [PreserveSig] int IsPropertyWritable(in PropertyKey key); }

    [DllImport("shell32.dll", EntryPoint = "SHGetPropertyStoreFromParsingName", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int Open(string path, IntPtr bindContext, uint flags, in Guid id, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore store);
    [DllImport("shell32.dll", ExactSpelling = true)]
    static extern int SHGetPropertyStoreFromIDList(IntPtr path, uint flags, in Guid id,
        [MarshalAs(UnmanagedType.Interface)] out IPropertyStore store);
    [DllImport("propsys.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int PSGetPropertyKeyFromName(string name, out PropertyKey key);
    [DllImport("propsys.dll", ExactSpelling = true)]
    static extern int PSFormatForDisplayAlloc(in PropertyKey key, in PropertyVariant value, uint options, out IntPtr text);
    [DllImport("propsys.dll", ExactSpelling = true)]
    static extern int PropVariantToStringAlloc(in PropertyVariant value, out IntPtr text);
    [DllImport("propsys.dll", ExactSpelling = true)]
    static extern int InitPropVariantFromStringVector(
        [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr)] string[] values, uint count, out PropertyVariant result);
    [DllImport("ole32.dll", ExactSpelling = true)]
    static extern int PropVariantClear(ref PropertyVariant value);
}
