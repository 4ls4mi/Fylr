using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
namespace Fylr;

// Fylr's own photo and video viewers. Double-clicking a picture or a video opens these;
// "Open video" and "Open with" hand the file to the third-party app chosen in Settings.
sealed partial class FylrWindow
{
    static readonly Brush ViewerBackdrop = new SolidColorBrush(Color.FromRgb(0x0D, 0x0C, 0x16));
    static readonly Brush ViewerBar = new SolidColorBrush(Color.FromRgb(0x19, 0x17, 0x2A));
    // The viewers are always dark. On a light appearance the theme text is dark too, so text drawn straight on the
    // viewer uses fixed light tones there.
    static readonly Brush ViewerLightInk = BrushOf("#F0EFF8"), ViewerLightMuted = BrushOf("#B9B6CC");
    static Brush ViewerInk => LightAppearance.Active ? ViewerLightInk : Ink;
    static Brush ViewerMuted => LightAppearance.Active ? ViewerLightMuted : Muted;
    static readonly Brush ViewerLightFace = BrushOf("#F3F3F3");
    // Follow Windows (light) draws buttons without a face, which left their dark marks on the dark viewer bar.
    static void LightViewerFace(Button button)
    {
        if (LightAppearance.Active && WindowsAppearance.Active) button.Background = ViewerLightFace;
    }

    bool UsesBuiltInViewer(string path) => prefs.UseBuiltInViewers && (IsVideo(path) || (IsImage(path) && !HasExtension(path, ".ico")));

    void OpenInBuiltInViewer(string path)
    {
        if (IsVideo(path)) OpenVideoViewer(path); else OpenPhotoViewer(path);
        PlayFeedback(FeedbackCue.Open);
        TrackRecent(path);
    }

    static string Clock(TimeSpan value) => value.TotalHours >= 1 ? value.ToString(@"h\:mm\:ss") : value.ToString(@"m\:ss");

    static Button ViewerButton(string glyph, string tip, Action action)
    {
        var button = IconButton(glyph, tip, action);
        button.Width = 38; button.Height = 34; button.Padding = new Thickness(0); button.Margin = new Thickness(2, 0, 2, 0);
        LightViewerFace(button);
        return button;
    }

    // ---------------------------------------------------------------- video

    sealed class VideoPlayer : Grid
    {
        readonly MediaElement media = new() { LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Manual, ScrubbingEnabled = true, Stretch = Stretch.Uniform };
        readonly Slider seek = new() { Minimum = 0, Maximum = 1, IsMoveToPointEnabled = true, VerticalAlignment = VerticalAlignment.Center, MinWidth = 60, Margin = new Thickness(6, 0, 6, 0) };
        readonly Slider volume = new() { Minimum = 0, Maximum = 1, Value = .8, Width = 70, IsMoveToPointEnabled = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 6, 0) };
        readonly TextBlock clock = Text("0:00 / 0:00", 11.5, ViewerMuted);
        readonly TextBlock failure = Text("", 12.5, ViewerInk);
        readonly StackPanel failurePanel = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed, Margin = new Thickness(16) };
        readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
        readonly TextBlock playGlyph = Glyph("", 15, Ink), muteGlyph = Glyph("", 15, Ink);
        readonly WrapPanel bar = new();
        readonly Action<string>? openExternal;
        bool dragging, playing, loop, loaded, muted;
        string path;
        double speed = 1;
        internal event Action? Ended;

        internal VideoPlayer(string path, bool autoplay, bool muted, bool loop, Action<string>? openExternal, bool compact)
        {
            this.path = path; this.loop = loop; this.muted = muted; this.openExternal = openExternal;
            playing = autoplay;
            Background = Brushes.Black;
            RowDefinitions.Add(new RowDefinition());
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var stage = new Grid { Background = Brushes.Black, ClipToBounds = true };
            media.Volume = volume.Value; media.IsMuted = muted;
            stage.Children.Add(media);
            failure.TextWrapping = TextWrapping.Wrap; failure.TextAlignment = TextAlignment.Center; failure.MaxWidth = 380;
            failurePanel.Children.Add(failure);
            if (openExternal != null)
            {
                var other = LabelledButton("", "Open in your video player", () => this.openExternal?.Invoke(this.path));
                other.HorizontalAlignment = HorizontalAlignment.Center; other.Margin = new Thickness(0, 10, 0, 0);
                failurePanel.Children.Add(other);
            }
            stage.Children.Add(failurePanel);
            var overlay = new Border { Background = Brushes.Transparent };
            overlay.MouseLeftButtonUp += (_, e) => { if (e.ClickCount == 1) Toggle(); };
            stage.Children.Add(overlay);
            SetRow(stage, 0); Children.Add(stage);

            var controls = new DockPanel { Background = ViewerBar, LastChildFill = true, Margin = new Thickness(0) };
            var play = ViewerButton("", "Play / Pause (Space)", Toggle);
            play.Content = playGlyph;
            DockPanel.SetDock(play, Dock.Left); controls.Children.Add(play);
            var sound = ViewerButton("", "Mute / Unmute (M)", () => SetMuted(!this.muted));
            sound.Content = muteGlyph;
            DockPanel.SetDock(sound, Dock.Right); DockPanel.SetDock(volume, Dock.Right); DockPanel.SetDock(clock, Dock.Right);
            clock.VerticalAlignment = VerticalAlignment.Center; clock.Margin = new Thickness(4, 0, 4, 0);
            if (!compact)
            {
                var repeat = ViewerButton("", "Repeat", () => { });
                repeat.Click += (_, _) => { this.loop = !this.loop; repeat.Opacity = this.loop ? 1 : .55; };
                repeat.Opacity = loop ? 1 : .55;
                var rate = ViewerButton("", "Playback speed: 1×", () => { });
                rate.Click += (_, _) =>
                {
                    var steps = new[] { .5, .75, 1, 1.25, 1.5, 2 };
                    speed = steps[(Array.FindIndex(steps, value => Math.Abs(value - speed) < .01) + 1) % steps.Length];
                    media.SpeedRatio = speed;
                    rate.ToolTip = "Playback speed: " + speed + "×";
                };
                DockPanel.SetDock(rate, Dock.Right); controls.Children.Add(rate);
                DockPanel.SetDock(repeat, Dock.Right); controls.Children.Add(repeat);
            }
            if (openExternal != null)
            {
                var other = ViewerButton("", "Open in your video player", () => this.openExternal?.Invoke(this.path));
                DockPanel.SetDock(other, Dock.Right); controls.Children.Add(other);
            }
            controls.Children.Add(sound); controls.Children.Add(volume); controls.Children.Add(clock);
            controls.Children.Add(seek);
            muteGlyph.Text = muted ? "" : "";
            SetRow(controls, 1); Children.Add(controls);

            media.MediaOpened += (_, _) => { loaded = true; failurePanel.Visibility = Visibility.Collapsed; if (media.NaturalDuration.HasTimeSpan) seek.Maximum = Math.Max(1, media.NaturalDuration.TimeSpan.TotalSeconds); Tick(); };
            media.MediaFailed += (_, e) =>
            {
                loaded = false; playing = false; Sync();
                failure.Text = "Fylr's player cannot decode this video here (" + (e.ErrorException?.Message ?? "unsupported format") + ").";
                failurePanel.Visibility = Visibility.Visible;
            };
            media.MediaEnded += (_, _) =>
            {
                if (this.loop) { media.Position = TimeSpan.Zero; media.Play(); return; }
                playing = false; media.Position = TimeSpan.Zero; media.Pause(); Sync(); Ended?.Invoke();
            };
            seek.PreviewMouseLeftButtonDown += (_, _) => dragging = true;
            seek.PreviewMouseLeftButtonUp += (_, _) => { dragging = false; Seek(seek.Value); };
            seek.ValueChanged += (_, _) => { if (dragging) UpdateClock(seek.Value); };
            volume.ValueChanged += (_, _) => { media.Volume = volume.Value; if (volume.Value > 0 && this.muted) SetMuted(false); };
            timer.Tick += (_, _) => Tick();
            Loaded += (_, _) => { Open(this.path); timer.Start(); };
            Unloaded += (_, _) => { timer.Stop(); media.Close(); loaded = false; };
            Focusable = true;
            PreviewKeyDown += OnKey;
            Sync();
        }

        static Button LabelledButton(string glyph, string label, Action action)
        {
            var b = ButtonFor(Inline(glyph, label, Ink, 12), action, label);
            b.Padding = new Thickness(12, 6, 12, 6);
            LightViewerFace(b);
            return b;
        }

        internal void Open(string next)
        {
            path = next; loaded = false; failurePanel.Visibility = Visibility.Collapsed;
            seek.Value = 0; UpdateClock(0);
            media.Source = new Uri(System.IO.Path.GetFullPath(next));
            media.SpeedRatio = speed;
            if (playing) media.Play(); else { media.Play(); media.Pause(); }
            Sync();
        }

        internal void Toggle()
        {
            if (!loaded && failurePanel.Visibility == Visibility.Visible) return;
            playing = !playing;
            if (playing) media.Play(); else media.Pause();
            Sync();
            Focus();
        }

        internal void Seek(double seconds)
        {
            if (!loaded) return;
            media.Position = TimeSpan.FromSeconds(Math.Clamp(seconds, 0, seek.Maximum));
            Tick();
        }

        internal void Skip(double seconds) => Seek(media.Position.TotalSeconds + seconds);
        internal void AddVolume(double delta) => volume.Value = Math.Clamp(volume.Value + delta, 0, 1);
        internal void SetMuted(bool value) { muted = value; media.IsMuted = value; muteGlyph.Text = value ? "" : ""; }
        internal void ToggleMute() => SetMuted(!muted);

        void OnKey(object sender, KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.Space: Toggle(); break;
                case Key.Left: Skip(-5); break;
                case Key.Right: Skip(5); break;
                case Key.Up: AddVolume(.05); break;
                case Key.Down: AddVolume(-.05); break;
                case Key.M: ToggleMute(); break;
                default: return;
            }
            e.Handled = true;
        }

        void Sync() => playGlyph.Text = playing ? "" : "";

        void Tick()
        {
            if (!loaded || dragging) return;
            seek.Value = Math.Min(seek.Maximum, media.Position.TotalSeconds);
            UpdateClock(media.Position.TotalSeconds);
        }

        void UpdateClock(double seconds) =>
            clock.Text = Clock(TimeSpan.FromSeconds(seconds)) + " / " + Clock(TimeSpan.FromSeconds(seek.Maximum <= 1 && !loaded ? 0 : seek.Maximum));
    }

    // The embedded player used by Quick View and the preview pane. The same control powers the video window.
    FrameworkElement CreateMediaPreview(string path, bool video)
    {
        var player = new VideoPlayer(path, true, video && !prefs.ThumbnailSoundEnabled, true, PlayInMediaPlayer, compact: true);
        var frame = new Border { Height = video ? 236 : 76, Background = Brushes.Black, CornerRadius = new CornerRadius(8), ClipToBounds = true, Child = player };
        if (!video) player.Margin = new Thickness(0);
        return frame;
    }

    void OpenVideoViewer(string path)
    {
        var playlist = SiblingFiles(path, IsVideo);
        var index = Math.Max(0, playlist.FindIndex(item => string.Equals(item, path, StringComparison.OrdinalIgnoreCase)));
        var window = new Window
        {
            Title = Path.GetFileName(path) + " · Fylr", Width = 1000, Height = 640, MinWidth = 420, MinHeight = 280,
            Background = ViewerBackdrop, Foreground = Ink, FontFamily = FontFamily, Icon = Icon,
            WindowStartupLocation = WindowStartupLocation.CenterScreen
        };
        var player = new VideoPlayer(path, true, false, false, PlayInMediaPlayer, compact: false);
        var fullscreen = false;
        void Fullscreen(bool on)
        {
            if (fullscreen == on) return;
            fullscreen = on;
            window.WindowStyle = on ? WindowStyle.None : WindowStyle.SingleBorderWindow;
            window.WindowState = on ? WindowState.Maximized : WindowState.Normal;
        }
        void Go(int step)
        {
            if (playlist.Count < 2) return;
            index = (index + step + playlist.Count) % playlist.Count;
            window.Title = Path.GetFileName(playlist[index]) + " · Fylr";
            player.Open(playlist[index]);
        }
        player.Ended += () => { if (playlist.Count > 1 && index < playlist.Count - 1) Go(1); };
        var shell = new Grid();
        shell.Children.Add(player);
        window.Content = shell;
        window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { if (fullscreen) Fullscreen(false); else window.Close(); }
            else if (e.Key is Key.F or Key.F11) Fullscreen(!fullscreen);
            else if (e.Key == Key.PageDown || e.Key == Key.N) Go(1);
            else if (e.Key == Key.PageUp || e.Key == Key.P) Go(-1);
            else return;
            e.Handled = true;
        };
        player.PreviewMouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2) Fullscreen(!fullscreen); };
        window.Closed += (_, _) => player.Seek(0);
        window.Show();
        player.Focus();
    }

    static List<string> SiblingFiles(string path, Func<string, bool> accept)
    {
        try
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(path));
            if (directory == null) return new() { path };
            var files = Directory.EnumerateFiles(directory).Where(accept).OrderBy(Path.GetFileName, StringComparer.CurrentCultureIgnoreCase).ToList();
            if (!files.Any(item => string.Equals(item, path, StringComparison.OrdinalIgnoreCase))) files.Add(path);
            return files;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return new() { path }; }
    }

    // ---------------------------------------------------------------- photos

    void OpenPhotoViewer(string path)
    {
        var photos = SiblingFiles(path, item => IsImage(item) && !HasExtension(item, ".ico"));
        var index = Math.Max(0, photos.FindIndex(item => string.Equals(item, path, StringComparison.OrdinalIgnoreCase)));
        var window = new Window
        {
            Width = 1100, Height = 720, MinWidth = 480, MinHeight = 320, Background = ViewerBackdrop, Foreground = Ink,
            FontFamily = FontFamily, Icon = Icon, WindowStartupLocation = WindowStartupLocation.CenterScreen
        };
        var picture = new Image { Stretch = Stretch.Uniform, RenderTransformOrigin = new Point(.5, .5), SnapsToDevicePixels = false };
        RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
        var scale = new ScaleTransform(1, 1); var move = new TranslateTransform();
        var rotation = new RotateTransform(0);
        picture.LayoutTransform = rotation;
        picture.RenderTransform = new TransformGroup { Children = { scale, move } };
        var stage = new Grid { Background = ViewerBackdrop, ClipToBounds = true };
        stage.Children.Add(picture);
        var message = Text("", 13, ViewerMuted);
        message.HorizontalAlignment = HorizontalAlignment.Center; message.VerticalAlignment = VerticalAlignment.Center;
        stage.Children.Add(message);
        var caption = Text("", 12, ViewerMuted);
        caption.VerticalAlignment = VerticalAlignment.Center; caption.Margin = new Thickness(10, 0, 10, 0);
        caption.TextTrimming = TextTrimming.CharacterEllipsis;
        var zoomText = Text("Fit", 11.5, ViewerMuted);
        zoomText.VerticalAlignment = VerticalAlignment.Center; zoomText.Margin = new Thickness(6, 0, 6, 0); zoomText.MinWidth = 40;

        void Reset() { scale.ScaleX = scale.ScaleY = 1; move.X = move.Y = 0; zoomText.Text = "Fit"; }
        void Zoom(double factor, Point? around = null)
        {
            var next = Math.Clamp(scale.ScaleX * factor, .1, 24);
            if (Math.Abs(next - 1) < .02) { Reset(); return; }
            var anchor = around ?? new Point(stage.ActualWidth / 2, stage.ActualHeight / 2);
            var dx = anchor.X - stage.ActualWidth / 2; var dy = anchor.Y - stage.ActualHeight / 2;
            var ratio = next / scale.ScaleX;
            move.X = dx - ratio * (dx - move.X); move.Y = dy - ratio * (dy - move.Y);
            scale.ScaleX = scale.ScaleY = next;
            zoomText.Text = Math.Round(next * 100) + "% of fit";
        }
        void Rotate(double degrees) { rotation.Angle = (rotation.Angle + degrees) % 360; Reset(); }
        void ActualSize()
        {
            if (picture.Source is not BitmapSource source || picture.ActualWidth <= 0) return;
            var dpi = VisualTreeHelper.GetDpi(picture).DpiScaleX;
            var fitted = picture.ActualWidth * dpi;
            Reset();
            Zoom(Math.Max(.1, source.PixelWidth / Math.Max(1, fitted)));
        }
        var loadVersion = 0;
        async void ShowPhoto(int to)
        {
            index = (to + photos.Count) % photos.Count;
            var file = photos[index]; var version = ++loadVersion;
            window.Title = Path.GetFileName(file) + " · Fylr";
            caption.Text = $"{Path.GetFileName(file)}   ·   {index + 1} of {photos.Count}";
            message.Text = "Loading…"; message.Visibility = Visibility.Visible;
            var image = await Task.Run(() => ReadInfoImage(file) ?? Bitmap(file, 3840, true));
            if (version != loadVersion) return;
            if (image == null) { picture.Source = null; message.Text = "Fylr could not read this picture. Use Open with to try another app."; return; }
            message.Visibility = Visibility.Collapsed;
            picture.Source = image; rotation.Angle = 0; Reset();
        }
        Point? last = null;
        stage.MouseWheel += (_, e) => { Zoom(e.Delta > 0 ? 1.15 : 1 / 1.15, e.GetPosition(stage)); e.Handled = true; };
        stage.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2) { if (scale.ScaleX > 1.01 || scale.ScaleX < .99) Reset(); else Zoom(2.5, e.GetPosition(stage)); return; }
            last = e.GetPosition(stage); stage.CaptureMouse(); stage.Cursor = Cursors.SizeAll;
        };
        stage.MouseMove += (_, e) =>
        {
            if (last == null) return;
            var now = e.GetPosition(stage);
            move.X += now.X - last.Value.X; move.Y += now.Y - last.Value.Y; last = now;
        };
        stage.MouseLeftButtonUp += (_, _) => { last = null; stage.ReleaseMouseCapture(); stage.Cursor = Cursors.Arrow; };

        var bar = new DockPanel { Background = ViewerBar, Height = 46, LastChildFill = true };
        void Add(Button button, Dock dock = Dock.Left) { DockPanel.SetDock(button, dock); bar.Children.Add(button); }
        Add(ViewerButton("", "Previous picture (Left)", () => ShowPhoto(index - 1)));
        Add(ViewerButton("", "Next picture (Right)", () => ShowPhoto(index + 1)));
        Add(ViewerButton("", "Zoom out (−)", () => Zoom(1 / 1.25)));
        Add(ViewerButton("", "Zoom in (+)", () => Zoom(1.25)));
        DockPanel.SetDock(zoomText, Dock.Left); bar.Children.Add(zoomText);
        Add(ViewerButton("", "Fit to window (0)", Reset));
        Add(ViewerButton("", "Actual size (1)", ActualSize));
        Add(ViewerButton("", "Rotate left (Shift+R)", () => Rotate(-90)));
        Add(ViewerButton("", "Rotate right (R)", () => Rotate(90)));
        Add(ViewerButton("", "Open with the Windows default app", () => ShellExecute(photos[index])), Dock.Right);
        Add(ViewerButton("", "Show in folder", () => { var target = photos[index]; window.Close(); Navigate(Path.GetDirectoryName(target) ?? target); }), Dock.Right);
        bar.Children.Add(caption);

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition());
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(stage, 0); layout.Children.Add(stage);
        Grid.SetRow(bar, 1); layout.Children.Add(bar);
        window.Content = layout;
        window.PreviewKeyDown += (_, e) =>
        {
            var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
            switch (e.Key)
            {
                case Key.Escape: window.Close(); break;
                case Key.Left or Key.PageUp: ShowPhoto(index - 1); break;
                case Key.Right or Key.PageDown or Key.Space: ShowPhoto(index + 1); break;
                case Key.Add or Key.OemPlus: Zoom(1.25); break;
                case Key.Subtract or Key.OemMinus: Zoom(1 / 1.25); break;
                case Key.D0 or Key.NumPad0: Reset(); break;
                case Key.D1 or Key.NumPad1: ActualSize(); break;
                case Key.R: Rotate(shift ? -90 : 90); break;
                default: return;
            }
            e.Handled = true;
        };
        window.Show();
        window.Activate();
        ShowPhoto(index);
    }
}
