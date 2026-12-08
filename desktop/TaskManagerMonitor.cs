using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace Fylr;

sealed partial class FylrWindow
{
    sealed partial class TaskManagerPage
    {
        MiniMonitor? monitor;

        void ShowMiniMonitor()
        {
            if (monitor is { } existing)
            {
                existing.Activate();
                return;
            }
            var panel = new MiniMonitor(this);
            monitor = panel;
            panel.Closed += (_, _) => monitor = null;
            panel.Refresh();
            panel.Show();
        }

        sealed class MiniMonitor : Window
        {
            readonly TaskManagerPage page;
            readonly TextBlock status;
            readonly Metric cpu, memory, gpu, disk, network;

            internal MiniMonitor(TaskManagerPage page)
            {
                this.page = page;
                Title = "Fylr Mini Monitor";
                Width = 320;
                SizeToContent = SizeToContent.Height;
                ResizeMode = ResizeMode.NoResize;
                WindowStyle = WindowStyle.ToolWindow;
                ShowInTaskbar = false;
                WindowStartupLocation = WindowStartupLocation.Manual;
                var ownerHandle = new WindowInteropHelper(page.w).Handle;
                var screen = System.Windows.Forms.Screen.FromHandle(ownerHandle).WorkingArea;
                var fromDevice = PresentationSource.FromVisual(page.w)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
                var upperLeft = fromDevice.Transform(new Point(screen.Left, screen.Top));
                var lowerRight = fromDevice.Transform(new Point(screen.Right, screen.Bottom));
                Left = Math.Max(upperLeft.X, lowerRight.X - Width - 16);
                Top = upperLeft.Y + 16;
                Topmost = true;
                Background = page.w.SurfaceBrush("#1D202A", "#FF1D202A", blend: false);

                var layout = new StackPanel { Margin = new Thickness(14, 10, 14, 10) };
                status = Text("Waiting for samples…", 12, page.muted);
                status.MinHeight = 22;
                DockPanel title = new() { LastChildFill = true };
                var pin = new CheckBox { Content = "Always on top", IsChecked = true, Foreground = page.ink, VerticalAlignment = VerticalAlignment.Center };
                AutomationProperties.SetName(pin, "Always keep Mini Monitor on top");
                pin.Checked += (_, _) => Topmost = true;
                pin.Unchecked += (_, _) => Topmost = false;
                DockPanel.SetDock(pin, Dock.Right);
                title.Children.Add(pin);
                title.Children.Add(status);
                layout.Children.Add(title);
                cpu = AddMetric(layout, "CPU");
                memory = AddMetric(layout, "Memory");
                gpu = AddMetric(layout, "GPU");
                disk = AddMetric(layout, "Disk activity");
                network = AddMetric(layout, "Network");
                Content = layout;
            }

            Metric AddMetric(Panel layout, string name)
            {
                var value = Text("—", 12, page.ink);
                var heading = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 5, 0, 2) };
                DockPanel.SetDock(value, Dock.Right);
                heading.Children.Add(value);
                heading.Children.Add(Text(name, 12, page.ink, FontWeights.SemiBold));
                layout.Children.Add(heading);
                var chart = new TmGraph { Height = 21, Compact = true, LineBrush = page.accent, FillBrush = Solid("#AD89FA", 30) };
                layout.Children.Add(chart);
                return new Metric(name, value, chart);
            }

            IReadOnlyList<double> Series(string key) => page.history.TryGetValue(key, out var values) ? values : [];

            internal void Refresh()
            {
                status.Text = page.paused ? "Updates paused" : page.sys == null ? "Waiting for samples…" : "Live usage";
                if (page.sys is not { } system) return;
                cpu.Update(Percent(system.Cpu), Series("cpu"));
                var used = system.MemoryTotal > 0 ? (system.MemoryTotal - system.MemoryAvailable) * 100d / system.MemoryTotal : 0;
                memory.Update(system.MemoryTotal > 0 ? Percent(used) : "Unavailable", Series("mem"));
                gpu.Update(page.gpus.Count > 0 ? Percent(page.gpus.Max(item => item.Utilization)) : "Unavailable", Series("monitorGpu"));
                disk.Update(page.disks.Count > 0 ? Percent(page.disks.Max(item => item.ActivePercent)) : "Unavailable", Series("monitorDisk"));
                var download = page.nets.Sum(item => item.ReceiveBitsPerSecond);
                var upload = page.nets.Sum(item => item.SendBitsPerSecond);
                var downloads = Series("monitorDownload");
                var uploads = Series("monitorUpload");
                network.Update(page.nets.Count > 0 ? $"↓ {Bits(download)}   ↑ {Bits(upload)}" : "Unavailable", downloads,
                    Math.Max(1_000_000, Math.Max(downloads.DefaultIfEmpty().Max(), uploads.DefaultIfEmpty().Max())), uploads);
            }

            sealed class Metric(string name, TextBlock value, TmGraph chart)
            {
                static readonly Brush SecondaryLine = Solid("#4FC2BC");

                public void Update(string text, IReadOnlyList<double> samples, double maximum = 100, IReadOnlyList<double>? second = null)
                {
                    value.Text = text;
                    AutomationProperties.SetName(value, name + " " + text);
                    chart.Primary = samples;
                    chart.Secondary = second;
                    chart.SecondLineBrush = second == null ? null : SecondaryLine;
                    chart.Max = maximum;
                    chart.InvalidateVisual();
                }
            }
        }
    }
}
