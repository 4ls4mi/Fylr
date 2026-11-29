using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Fylr;

sealed partial class FylrWindow
{
    enum InfoPreviewType { None, Image, Video, Audio, Pdf, Text, Contents, Folder }
    static readonly int[] PreviewLimits = [10, 25, 50, 100, 250, 0];
    int LargePreviewLimit => PreviewLimits.Contains(prefs.LargePreviewLimitMb) ? prefs.LargePreviewLimitMb : 25;

    void FillIconAndPreviewOptions(StackPanel appearance)
    {
        var iconChoices = new WrapPanel();
        iconChoices.Children.Add(IconThemeChoice("Folder icons", prefs.WindowsFolderIcons, choice => prefs.WindowsFolderIcons = choice));
        iconChoices.Children.Add(IconThemeChoice("File icons", prefs.WindowsFileIcons, choice => prefs.WindowsFileIcons = choice));
        appearance.Children.Add(SettingCard("Fallback icons in compact views", "Used in rows and small-icon views for items without a logo or custom artwork.", iconChoices));

        var previewOptions = new StackPanel();
        previewPaneSetting = Toggle("Show preview pane", IsPreviewPaneEnabled, SetPreviewPane);
        previewOptions.Children.Add(previewPaneSetting);

        var loadLabel = Text("Preview automatically", 13, Ink, FontWeights.SemiBold);
        loadLabel.Margin = new Thickness(0, 0, 0, 7);
        previewOptions.Children.Add(loadLabel);
        var formats = new WrapPanel();
        formats.Children.Add(Toggle("Images", prefs.AutoPreviewImages, value => prefs.AutoPreviewImages = value));
        formats.Children.Add(Toggle("Videos", prefs.AutoPreviewVideos, value => prefs.AutoPreviewVideos = value));
        formats.Children.Add(Toggle("Audio", prefs.AutoPreviewAudio, value => prefs.AutoPreviewAudio = value));
        formats.Children.Add(Toggle("PDFs", prefs.AutoPreviewPdfs, value => prefs.AutoPreviewPdfs = value));
        formats.Children.Add(Toggle("Text", prefs.AutoPreviewText, value => prefs.AutoPreviewText = value));
        formats.Children.Add(Toggle("Folders and archives", prefs.AutoPreviewLists, value => prefs.AutoPreviewLists = value));
        foreach (var item in formats.Children.OfType<CheckBox>()) item.Margin = new Thickness(0, 0, 15, 7);
        previewOptions.Children.Add(formats);

        string LimitText(int megabytes) => megabytes == 0 ? "No limit" : $"{megabytes} MB";
        var limit = Capsule("\uE8C8", $"Large preview limit · {LimitText(LargePreviewLimit)}", () => { });
        limit.HorizontalAlignment = HorizontalAlignment.Left;
        limit.Margin = new Thickness(0, 1, 0, 10);
        limit.ToolTip = "PDFs and full-resolution images above this limit load on demand.";
        SetDropdown(limit, PreviewLimits.Select(choice => CheckedMenu(LimitText(choice), LargePreviewLimit == choice, () =>
        {
            prefs.LargePreviewLimitMb = choice;
            Save();
            RenderContent(true);
        })));
        previewOptions.Children.Add(limit);
        previewOptions.Children.Add(Toggle("Use full-resolution images", prefs.FullResolutionPreviews, value => prefs.FullResolutionPreviews = value));
        previewOptions.Children.Add(Toggle("Mute video previews by default", prefs.MuteVideoPreviews, value => prefs.MuteVideoPreviews = value));
        previewOptions.Children.Add(Toggle("Automatically play video previews", prefs.AutoplayVideoPreviews, value => prefs.AutoplayVideoPreviews = value));
        appearance.Children.Add(SettingCard("Info panel", "Load previews on demand when automatic loading is disabled or a file exceeds the size limit.", previewOptions));
    }

    Button IconThemeChoice(string label, bool windows, Action<bool> apply)
    {
        var button = Capsule("\uE790", $"{label} · {(windows ? "Windows" : "Fylr")}", () => { });
        SetDropdown(button, new[] { false, true }.Select(choice => CheckedMenu(choice ? "Windows icons" : "Fylr icons", windows == choice, () =>
        {
            apply(choice);
            Save();
            RenderContent(true);
        })));
        return button;
    }

    static InfoPreviewType PreviewType(FileEntry entry)
    {
        if (entry.Folder) return InfoPreviewType.Folder;
        if (IsImage(entry.Path)) return InfoPreviewType.Image;
        if (IsVideo(entry.Path)) return InfoPreviewType.Video;
        if (HasExtension(entry.Path, ".pdf")) return InfoPreviewType.Pdf;
        if (Path.GetExtension(entry.Path).ToLowerInvariant() is ".mp3" or ".wav" or ".wma" or ".m4a" or ".aac" or ".flac")
            return InfoPreviewType.Audio;
        if (IsZip(entry.Path)) return InfoPreviewType.Contents;
        return IsText(entry.Path) ? InfoPreviewType.Text : InfoPreviewType.None;
    }

    bool AutomaticInfoPreview(InfoPreviewType type) => type switch
    {
        InfoPreviewType.Image => prefs.AutoPreviewImages,
        InfoPreviewType.Video => prefs.AutoPreviewVideos,
        InfoPreviewType.Audio => prefs.AutoPreviewAudio,
        InfoPreviewType.Pdf => prefs.AutoPreviewPdfs,
        InfoPreviewType.Text => prefs.AutoPreviewText,
        InfoPreviewType.Contents or InfoPreviewType.Folder => prefs.AutoPreviewLists,
        _ => false
    };

    void AddInfoPreview(FileEntry entry, StackPanel pane)
    {
        var type = PreviewType(entry);
        if (type == InfoPreviewType.None) return;
        var host = new StackPanel { Margin = new Thickness(0, 7, 0, 0) };
        pane.Children.Add(host);
        var usesOriginal = type == InfoPreviewType.Pdf || (type == InfoPreviewType.Image && prefs.FullResolutionPreviews);
        var exceedsLimit = usesOriginal && LargePreviewLimit > 0 && entry.Bytes > LargePreviewLimit * 1024L * 1024;
        if (AutomaticInfoPreview(type) && !exceedsLimit)
        {
            _ = LoadInfoPreview(entry, type, pane, host);
            return;
        }
        if (exceedsLimit)
        {
            var explanation = Text($"Above the {LargePreviewLimit} MB automatic preview limit.", 11.5, Muted);
            explanation.TextWrapping = TextWrapping.Wrap;
            host.Children.Add(explanation);
        }
        var manual = Capsule("\uE8A7", "Load preview", () => _ = LoadInfoPreview(entry, type, pane, host));
        manual.HorizontalAlignment = HorizontalAlignment.Left;
        host.Children.Add(manual);
    }

    async Task LoadInfoPreview(FileEntry entry, InfoPreviewType type, StackPanel pane, StackPanel host)
    {
        host.Children.Clear();
        if (type == InfoPreviewType.Video && prefs.AutoplayVideoPreviews)
        {
            PlayInfoMedia(entry.Path, host, true);
            return;
        }
        if (type == InfoPreviewType.Audio)
        {
            AddPreviewPlayButton(entry.Path, host, false);
            return;
        }

        var working = Text("Loading preview…", 11.5, Muted);
        host.Children.Add(working);
        try
        {
            ImageSource? image = null;
            if (type == InfoPreviewType.Image && (prefs.FullResolutionPreviews || HasExtension(entry.Path, ".ico")))
                image = await PreviewWork(() => ReadInfoImage(entry.Path));
            if (image == null && type is (InfoPreviewType.Folder or InfoPreviewType.Image or InfoPreviewType.Pdf or InfoPreviewType.Video))
                image = await GetThumb(entry);
            if (!ReferenceEquals(preview.Content, pane)) return;

            var words = type is InfoPreviewType.Folder or InfoPreviewType.Contents or InfoPreviewType.Text ? await GetGlimpse(entry) : "";
            if (!ReferenceEquals(preview.Content, pane)) return;
            host.Children.Clear();
            if (image != null)
                host.Children.Add(new Image { Source = image, MaxHeight = 180, Margin = new Thickness(0, 2, 0, 5), Stretch = Stretch.Uniform });
            if (words.Length > 0)
            {
                var details = Text(words, 11.5, Muted);
                details.TextWrapping = TextWrapping.Wrap;
                host.Children.Add(details);
            }
            if (type == InfoPreviewType.Video) AddPreviewPlayButton(entry.Path, host, true);
            if (host.Children.Count == 0) working.Text = "No preview available.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or COMException or FormatException or ArgumentException)
        {
            working.Text = "Could not load the preview.";
        }
        finally
        {
            if (host.Children.Count == 0) host.Children.Add(working);
        }
    }

    static BitmapSource? ReadInfoImage(string path)
    {
        if (HasExtension(path, ".ico")) return Bitmap(path, 256);
        try
        {
            using (var stream = File.OpenRead(path))
            {
                var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.OnDemand);
                var frame = decoder.Frames.FirstOrDefault();
                if (frame == null || (long)frame.PixelWidth * frame.PixelHeight > 64_000_000) return null;
            }
            return Bitmap(path, 0);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or COMException or FormatException or ArgumentException)
        {
            return null;
        }
    }

    void AddPreviewPlayButton(string path, StackPanel host, bool video)
    {
        var play = Capsule("\uE768", video ? "Play video" : "Play audio", () => PlayInfoMedia(path, host, video));
        play.HorizontalAlignment = HorizontalAlignment.Left;
        host.Children.Add(play);
    }

    void PlayInfoMedia(string path, StackPanel host, bool video)
    {
        host.Children.Clear();
        var player = new MediaElement
        {
            Source = new Uri(path), IsMuted = video && prefs.MuteVideoPreviews,
            LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close,
            Height = video ? 164 : 0, Stretch = Stretch.Uniform, ScrubbingEnabled = true
        };
        player.Loaded += (_, _) => { if (player.IsVisible) player.Play(); };
        player.IsVisibleChanged += (_, _) => { if (player.IsLoaded && !player.IsVisible) player.Pause(); };
        player.MediaFailed += (_, _) =>
        {
            host.Children.Clear();
            host.Children.Add(Text("Windows could not play this preview.", 11.5, Muted));
        };
        host.Children.Add(player);
        var controls = new WrapPanel();
        controls.Children.Add(Capsule("\uE768", "Play", player.Play));
        controls.Children.Add(Capsule("\uE769", "Pause", player.Pause));
        if (video)
        {
            var mute = new CheckBox { Content = "Mute", IsChecked = player.IsMuted, VerticalAlignment = VerticalAlignment.Center };
            mute.Click += (_, _) => player.IsMuted = mute.IsChecked == true;
            controls.Children.Add(mute);
        }
        host.Children.Add(controls);
    }
}
