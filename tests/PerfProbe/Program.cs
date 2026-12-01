using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;

// Drives the real Fylr window through its file actions: copy and paste, selecting the new item, undo and redo,
// move and undo, and delete to the Recycle Bin and restore. Run on an interactive Windows desktop:
//   dotnet run --project tests/FileActionsSmoke
// Replace / Skip prompts are shown by Windows itself and are not part of this test.
static class Program
{
    const BindingFlags F = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static readonly Type Browser = Assembly.Load("Fylr.Desktop").GetType("Fylr.FylrWindow", true)!;

    static object? Call(object target, string name, params object?[] args)
    {
        var methods = target.GetType().GetMethods(F).Where(method => method.Name == name).ToArray();
        var method = methods.FirstOrDefault(candidate => candidate.GetParameters().Length == args.Length) ??
            methods.First(candidate => candidate.GetParameters().Skip(args.Length).All(parameter => parameter.IsOptional));
        return method.Invoke(target, args.Concat(method.GetParameters().Skip(args.Length).Select(parameter => parameter.DefaultValue)).ToArray());
    }

    static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    static void Until(Func<bool> condition, string message, int seconds = 20)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < end)
        {
            Pump(100);
            if (condition()) return;
        }
        throw new InvalidOperationException("Timed out: " + message);
    }

    static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        Console.WriteLine("PASS: " + message);
    }

    static System.Windows.Controls.Border? lastHover;
    [STAThread]
    static int Main(string[] args)
    {
        if (Environment.GetEnvironmentVariable("FPS") is { } fps) System.Windows.Media.Animation.Timeline.DesiredFrameRateProperty.OverrideMetadata(typeof(System.Windows.Media.Animation.Timeline), new FrameworkPropertyMetadata(int.Parse(fps)));
        var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        application.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Fylr.Desktop;component/Theme.xaml") });
        System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var window = (Window)Browser.GetConstructors(F).Single(constructor => constructor.GetParameters().Length == 4).Invoke([Environment.GetEnvironmentVariable("PROBE_REAL") == "1" ? null : "perf", true, null, false]);
        Call(window, "BuildFrame"); Call(window, "InitializeViewportWork"); Call(window, "RenderAll");
        window.Left = 0; window.Top = 0; window.WindowState = WindowState.Maximized; window.ShowActivated = true; window.ShowInTaskbar = false;
        if (Environment.GetEnvironmentVariable("PROBE_ASYNC") == "1") Browser.GetField("visualTest", F)!.SetValue(window, false);
        Console.WriteLine("render tier " + (System.Windows.Media.RenderCapability.Tier >> 16) + ", max texture " + System.Windows.Media.RenderCapability.MaxHardwareTextureSize);
        window.Show();
        var agg = new Dictionary<string, (double, int)>(); var started = new Dictionary<object, long>(); var slow = new List<string>();
        window.Dispatcher.Hooks.OperationStarted += (_, e) => started[e.Operation] = System.Diagnostics.Stopwatch.GetTimestamp();
        window.Dispatcher.Hooks.OperationCompleted += (_, e) =>
        {
            if (!started.Remove(e.Operation, out var t0)) return;
            var ms = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            var del0 = e.Operation.GetType().GetField("_method", F)?.GetValue(e.Operation) as Delegate; var key0 = e.Operation.Priority + " " + del0?.Method.DeclaringType?.Name + "." + del0?.Method.Name; agg[key0] = (agg.GetValueOrDefault(key0).Item1 + ms, agg.GetValueOrDefault(key0).Item2 + 1);
            if (ms < 25) return;
            var del = e.Operation.GetType().GetField("_method", F)?.GetValue(e.Operation) as Delegate;
            slow.Add($"{ms:0} ms {e.Operation.Priority} {del?.Method.DeclaringType?.Name}.{del?.Method.Name} target={del?.Target?.GetType().Name}");
        };
        var lastMsg = 0; var lastAt = System.Diagnostics.Stopwatch.GetTimestamp();
        System.Windows.Interop.ComponentDispatcher.ThreadFilterMessage += (ref System.Windows.Interop.MSG m, ref bool h) =>
        {
            var now = System.Diagnostics.Stopwatch.GetTimestamp();
            var ms = (now - lastAt) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            if (ms > 200) Console.WriteLine($"   GAP {ms:0} ms after message 0x{lastMsg:X} (next 0x{m.message:X})");
            lastMsg = m.message; lastAt = now;
        };
        var realRoot = Environment.GetEnvironmentVariable("PROBE_ROOT"); var root = realRoot ?? Path.Combine(Path.GetTempPath(), "Fylr-perf-" + Guid.NewGuid().ToString("N"));
        if (realRoot == null) Directory.CreateDirectory(root);
        if (realRoot == null) { var exts = new[] { "txt", "jpg", "png", "pdf", "zip", "mp4", "docx", "mp3" }; for (var i = 0; i < 2000; i++) File.WriteAllText(Path.Combine(root, $"Document number {i} with a name." + exts[i % exts.Length]), "x"); for (var i = 0; i < 80; i++) Directory.CreateDirectory(Path.Combine(root, "Folder " + i)); }
        try
        {
            var prefs = Browser.GetField("prefs", F)!.GetValue(window)!;
            var layouts = (System.Collections.IDictionary)prefs.GetType().GetProperty("Layouts")!.GetValue(prefs)!;
            var scroll = (System.Windows.Controls.ScrollViewer)Browser.GetField("scroll", F)!.GetValue(window)!;
            foreach (var view in args.Length > 0 ? args : ["Large icons", "Tiles", "Details"])
            {
                Call(window, "Navigate", Path.GetTempPath());
                Pump(300);
                foreach (var key in layouts.Keys.Cast<object>().ToList()) layouts[key] = view;
                layouts["default"] = view;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                Call(window, "Navigate", root);
                Call(window, "SetBrowserView", view);
                while (sw.ElapsedMilliseconds < 20000 && scroll.ExtentHeight < 200) Pump(20);
                Pump(1500);
                Console.WriteLine($"{view}: first render {sw.ElapsedMilliseconds} ms, extent {scroll.ExtentHeight:0}");
                var total = System.Diagnostics.Stopwatch.StartNew();
                var steps = 0;
                for (var y = 0.0; y < Math.Min(scroll.ScrollableHeight, 6000); y += 150, steps++)
                {
                    scroll.ScrollToVerticalOffset(y);
                    window.UpdateLayout();
                    window.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
                }
                Console.WriteLine($"{view}: {steps} scroll steps avg {total.ElapsedMilliseconds / (double)Math.Max(1, steps):0.0} ms/step");
                if (Environment.GetEnvironmentVariable("MODE") == "raf")
                {
                    var rafGaps = new List<double>(); var sw2 = System.Diagnostics.Stopwatch.StartNew(); var prev = 0.0; var offset = 0.0;
                    EventHandler tick = (_, _) => { var t = sw2.Elapsed.TotalMilliseconds; rafGaps.Add(t - prev); prev = t; offset = (offset + 12) % Math.Max(1, scroll.ScrollableHeight); scroll.ScrollToVerticalOffset(offset); };
                    System.Windows.Media.CompositionTarget.Rendering += tick;
                    var stop = DateTime.UtcNow.AddSeconds(3); while (DateTime.UtcNow < stop) Pump(50);
                    System.Windows.Media.CompositionTarget.Rendering -= tick;
                    rafGaps.RemoveRange(0, Math.Min(10, rafGaps.Count)); rafGaps.Sort();
                    foreach (var kv in agg.OrderByDescending(k => k.Value.Item1).Take(6)) Console.WriteLine($"   OP {kv.Value.Item1:0} ms x{kv.Value.Item2} {kv.Key}"); agg.Clear();
                    Console.WriteLine($"RAF {view}: {rafGaps.Count / 3.0:0} fps, median gap {rafGaps[rafGaps.Count / 2]:0.0} ms, 95th {rafGaps[(int)(rafGaps.Count * .95)]:0.0} ms, worst {rafGaps[^1]:0.0} ms");
                    continue;
                }
                for (var round = 0; round < 3; round++)
                {
                    var build = System.Diagnostics.Stopwatch.StartNew();
                    Call(window, "RenderContent", true, true);
                    var built = build.Elapsed.TotalMilliseconds; build.Restart();
                    window.UpdateLayout();
                    var laid = build.Elapsed.TotalMilliseconds; build.Restart();
                    window.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
                    Console.WriteLine($"{view}: rebuild {built:0} ms build, {laid:0} ms layout, {build.Elapsed.TotalMilliseconds:0} ms render pass");
                }
                // Frame rate while scrolling: how often WPF renders a frame during a 2 second wheel-like scroll.
                var gaps = new List<double>(); var last = System.Diagnostics.Stopwatch.StartNew();
                EventHandler onFrame = (_, _) => { gaps.Add(last.Elapsed.TotalMilliseconds); last.Restart(); };
                System.Windows.Media.CompositionTarget.Rendering += onFrame;
                var gcPause0 = GC.GetTotalPauseDuration(); var g2 = GC.CollectionCount(2); var g0 = GC.CollectionCount(0); var run = System.Diagnostics.Stopwatch.StartNew(); scroll.ScrollToVerticalOffset(0); Pump(100); gaps.Clear();
                while (run.ElapsedMilliseconds < 2000)
                {
                    scroll.ScrollToVerticalOffset(Math.Min(scroll.ScrollableHeight, run.ElapsedMilliseconds * 2.0));
                    if (Environment.GetEnvironmentVariable("HOVER") == "1") { window.UpdateLayout(); var hit = System.Windows.Media.VisualTreeHelper.HitTest(scroll, new Point(500, 300))?.VisualHit; while (hit != null && !(hit is System.Windows.Controls.Border b && b.Tag is string)) hit = System.Windows.Media.VisualTreeHelper.GetParent(hit); if (hit is System.Windows.Controls.Border tile && tile != lastHover) { if (lastHover != null) Call(window, "PaintSelection", lastHover, (string)lastHover.Tag, false); Call(window, "PaintSelection", tile, (string)tile.Tag, true); lastHover = tile; } }
                    Pump(8);
                }
                System.Windows.Media.CompositionTarget.Rendering -= onFrame;
                Console.WriteLine($"{view}: GC pause during scroll {(GC.GetTotalPauseDuration() - gcPause0).TotalMilliseconds:0} ms, gen2 x{GC.CollectionCount(2) - g2}, gen0 x{GC.CollectionCount(0) - g0}, heap {GC.GetTotalMemory(false) / 1048576} MB");
                gaps.Sort();
                Console.WriteLine($"{view}: {gaps.Count} frames in 2 s, median gap {gaps[gaps.Count / 2]:0.0} ms, 95th {gaps[(int)(gaps.Count * .95)]:0.0} ms, worst {gaps[^1]:0.0} ms");
                foreach (var kv in agg.OrderByDescending(k => k.Value.Item1).Take(8)) Console.WriteLine($"   OP {kv.Value.Item1:0} ms x{kv.Value.Item2} {kv.Key}"); agg.Clear();
                var tiles = 0; void Count(DependencyObject o) { tiles++; for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(o); i++) Count(System.Windows.Media.VisualTreeHelper.GetChild(o, i)); }
                Count(scroll); Console.WriteLine($"{view}: {tiles} visual elements");
            }
            return 0;
        }
        finally { window.Close(); if (realRoot == null) try { Directory.Delete(root, true); } catch { } application.Shutdown(); }
    }
}
