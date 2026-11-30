using System;
using System.Collections.Generic;
using System.IO;
using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Fylr;

sealed class FeedbackSoundSetting { public bool Enabled { get; set; } = true; public double Volume { get; set; } = 100; public string SoundSet { get; set; } = "Default"; }

enum FeedbackCue { Hover, Click, Open, Copy, Paste, Trash, Delete, Question, Cancel, Done, Error, Selection, Navigation, Tab, Resize, Notification, Split }

sealed partial class FylrWindow
{
    // Each short PCM sound is generated and loaded once. Playback is asynchronous.
    static readonly Dictionary<(FeedbackCue Cue, string Set, int Volume), SoundPlayer> interfaceSounds = [];
    long nextHoverSound;

    void PlayFeedback(FeedbackCue cue, bool preview = false)
    {
        if (visualTest || (!preview && !prefs.InterfaceSounds)) return;
        var setting = prefs.FeedbackSounds.GetValueOrDefault(cue.ToString());
        if (!preview && setting?.Enabled == false) return;
        var set = setting?.SoundSet is { } chosen && chosen != "Default" ? chosen : prefs.FeedbackSoundSet;
        var master = double.IsFinite(prefs.FeedbackVolume) ? prefs.FeedbackVolume : 65;
        var relative = setting != null && double.IsFinite(setting.Volume) ? setting.Volume : 100;
        var volume = (int)Math.Clamp(master * relative / 100, 0, 100);
        if (volume == 0) return;
        var key = (cue, set, volume);
        var now = Environment.TickCount64;
        if (cue == FeedbackCue.Hover && now < nextHoverSound) return;
        nextHoverSound = now + (cue == FeedbackCue.Hover ? 110 : 260);
        try
        {
            if (!interfaceSounds.TryGetValue(key, out var player))
            {
                if (interfaceSounds.Count >= 128) { foreach (var cached in interfaceSounds.Values) cached.Dispose(); interfaceSounds.Clear(); }
                player = new SoundPlayer(FeedbackWave(cue, set, volume));
                player.Load();
                interfaceSounds[key] = player;
            }
            player.Play();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or
            System.ComponentModel.Win32Exception or TimeoutException) { }
    }

    static MemoryStream FeedbackWave(FeedbackCue cue, string set, int volume)
    {
        (int first, int second, int ms) = cue switch
        {
            FeedbackCue.Hover => (790, 0, 24), FeedbackCue.Click => (520, 0, 45),
            FeedbackCue.Open => (410, 620, 58), FeedbackCue.Copy => (600, 820, 43),
            FeedbackCue.Paste => (770, 550, 65), FeedbackCue.Trash => (445, 330, 63),
            FeedbackCue.Delete => (360, 205, 89), FeedbackCue.Question => (390, 480, 95),
            FeedbackCue.Cancel => (410, 0, 68), FeedbackCue.Error => (230, 215, 83),
            FeedbackCue.Selection => (640, 0, 30), FeedbackCue.Navigation => (480, 710, 42),
            FeedbackCue.Tab => (680, 920, 35), FeedbackCue.Resize => (340, 0, 32),
            FeedbackCue.Notification => (880, 1140, 70), FeedbackCue.Split => (430, 860, 48),
            _ => (530, 660, 60)
        };
        var pitch = set switch { "Glass" => 1.65, "Digital" => 1.18, "Warm" => .65, "Wood" => .48, "Arcade" => 1.4, _ => 1.0 };
        first = (int)(first * pitch); second = (int)(second * pitch);
        if (set == "Wood") ms = Math.Max(15, ms / 2);
        const int rate = 22050, pause = rate / 70;
        int length = ms * rate / 1000, samples = second == 0 ? length : 2 * length + pause;
        var stream = new MemoryStream(44 + 2 * samples);
        using (var wav = new BinaryWriter(stream, System.Text.Encoding.ASCII, true))
        {
            wav.Write("RIFF"u8); wav.Write(36 + samples * 2); wav.Write("WAVEfmt "u8);
            wav.Write(16); wav.Write((short)1); wav.Write((short)1); wav.Write(rate);
            wav.Write(rate * 2); wav.Write((short)2); wav.Write((short)16);
            wav.Write("data"u8); wav.Write(2 * samples);
            void Tone(int frequency)
            {
                double amplitude = (cue == FeedbackCue.Hover ? 1200 : 3200) * volume / 100d;
                for (int i = 0; i < length; i++)
                {
                    double t = (double)i / rate;
                    double envelope = Math.Min(i / 70d, 1) * Math.Pow(1 - (double)i / length, 2);
                    var phase = 2 * Math.PI * frequency * t;
                    var wave = set switch {
                        "Glass" => .75 * Math.Sin(phase) + .25 * Math.Sin(phase * 2.76),
                        "Digital" => .75 * Math.Sin(phase) + .25 * Math.Sin(phase * 3),
                        "Wood" => Math.Sin(phase) * Math.Exp(-t * 60),
                        "Arcade" => Math.Tanh(2 * Math.Sin(phase)) * .8,
                        _ => Math.Sin(phase)
                    };
                    wav.Write((short)(amplitude * envelope * wave));
                }
            }
            Tone(first);
            if (second != 0)
            {
                for (int i = 0; i < pause; i++) wav.Write((short)0);
                Tone(second);
            }
        }
        stream.Position = 0;
        return stream;
    }

    void AttachInteractionFeedback(Window window)
    {
        if (visualTest) return;
        DependencyObject? previousSource = null;
        DependencyObject? previousTarget = null;
        window.AddHandler(Mouse.PreviewMouseMoveEvent, new MouseEventHandler((_, args) =>
        {
            if (!prefs.InterfaceSounds || args.OriginalSource is not DependencyObject source ||
                ReferenceEquals(source, previousSource)) return;
            previousSource = source;
            var target = FeedbackTarget(source);
            if (ReferenceEquals(target, previousTarget)) return;
            previousTarget = target;
            if (target != null) PlayFeedback(FeedbackCue.Hover);
        }), true);
        window.MouseLeave += (_, _) => { previousSource = previousTarget = null; };
        window.AddHandler(Mouse.PreviewMouseDownEvent, new MouseButtonEventHandler((_, args) =>
        {
            if (prefs.InterfaceSounds && args.OriginalSource is DependencyObject source && FeedbackTarget(source) != null)
                PlayFeedback(FeedbackCue.Click);
        }), true);
        window.AddHandler(Keyboard.PreviewKeyDownEvent, new KeyEventHandler((_, args) =>
        {
            if (!args.IsRepeat && args.Key is (Key.Enter or Key.Space) && args.OriginalSource is ButtonBase or MenuItem)
                PlayFeedback(FeedbackCue.Click);
        }), true);
    }

    static DependencyObject? FeedbackTarget(DependencyObject? source)
    {
        while (source != null)
        {
            if (source is ButtonBase or MenuItem or ListBoxItem or TreeViewItem or TabItem) return source;
            if (source is FrameworkElement { Cursor: var cursor } target && cursor == Cursors.Hand) return target;
            source = source is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(source) :
                source is FrameworkContentElement text ? text.Parent : null;
        }
        return null;
    }
}
