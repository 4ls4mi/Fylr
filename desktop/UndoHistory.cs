using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Fylr;

// Ctrl+Z / Ctrl+Y for file actions: copy, move, rename, new folder or file, and delete to the Recycle Bin.
// One history is shared by every Fylr window and pane, like File Explorer's. Use it from the UI thread only.
internal static class UndoHistory
{
    const int Limit = 50;
    sealed record Step(string Label, Func<Task<bool>> Undo, Func<Task<bool>> Redo);

    static readonly List<Step> undo = [];
    static readonly List<Step> redo = [];
    static bool running;

    internal static bool Busy => running;

    // A new action ends the redo chain, as it does in every editor.
    internal static void Record(string label, Func<Task<bool>> reverse, Func<Task<bool>> repeat)
    {
        undo.Add(new Step(label, reverse, repeat));
        if (undo.Count > Limit) undo.RemoveAt(0);
        redo.Clear();
    }

    internal static Task<(bool Ran, bool Succeeded, string Label)> UndoAsync() => Move(undo, redo, step => step.Undo);
    internal static Task<(bool Ran, bool Succeeded, string Label)> RedoAsync() => Move(redo, undo, step => step.Redo);

    static async Task<(bool Ran, bool Succeeded, string Label)> Move(List<Step> from, List<Step> to, Func<Step, Func<Task<bool>>> action)
    {
        if (running || from.Count == 0) return (false, false, "");
        var step = from[^1];
        from.RemoveAt(from.Count - 1);
        running = true;
        try
        {
            var succeeded = await action(step)();
            // A step that could not run (an item changed since) is dropped rather than retried forever.
            if (succeeded) to.Add(step);
            return (true, succeeded, step.Label);
        }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            return (true, false, step.Label);
        }
        finally { running = false; }
    }
}
