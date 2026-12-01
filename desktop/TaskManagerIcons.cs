using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;

namespace Fylr;

// Program icons for the Task Manager tables. They are read from Windows on background threads and cached by file.
internal static class TaskIcons
{
    static readonly ConcurrentDictionary<string, ImageSource?> cache = new(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, List<Action<ImageSource?>>> waiting = new(StringComparer.OrdinalIgnoreCase);
    static readonly SemaphoreSlim slots = new(3);

    public static void Get(string path, Action<ImageSource?> apply)
    {
        if (cache.TryGetValue(path, out var known)) { apply(known); return; }
        lock (waiting)
        {
            if (waiting.TryGetValue(path, out var list)) { list.Add(apply); return; }
            waiting[path] = [apply];
        }
        _ = Task.Run(async () =>
        {
            await slots.WaitAsync();
            ImageSource? icon = null;
            try
            {
                var bitmap = Native.SystemIcon(path, 32);
                if (bitmap != null) { bitmap.Freeze(); icon = bitmap; }
            }
            catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException or InvalidOperationException) { }
            finally { slots.Release(); }
            cache[path] = icon;
            List<Action<ImageSource?>> callbacks;
            lock (waiting) { callbacks = waiting[path]; waiting.Remove(path); }
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;
            await dispatcher.InvokeAsync(() => { foreach (var callback in callbacks) callback(icon); });
        });
    }
}
