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

    [STAThread]
    static int Main()
    {
        var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        application.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Fylr.Desktop;component/Theme.xaml") });
        System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var window = (Window)Browser.GetConstructors(F).Single(constructor => constructor.GetParameters().Length == 4).Invoke(["file-actions-smoke", true, null, false]);
        Call(window, "BuildFrame");
        Call(window, "InitializeViewportWork");
        Call(window, "RenderAll");
        window.Left = -20000;
        window.Top = 0;
        window.Width = 1200;
        window.Height = 800;
        window.ShowActivated = false;
        window.ShowInTaskbar = false;

        var root = Path.Combine(Path.GetTempPath(), "Fylr-actions-smoke-" + Guid.NewGuid().ToString("N"));
        var source = Path.Combine(root, "source");
        var destination = Path.Combine(root, "destination");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(destination);
        File.WriteAllText(Path.Combine(source, "one.txt"), "one");
        File.WriteAllText(Path.Combine(source, "two.txt"), "two");
        File.WriteAllText(Path.Combine(source, "three.txt"), "three");
        try
        {
            window.Show();
            Pump(300);
            Call(window, "Navigate", destination);
            Pump(500);
            HashSet<string> Selected() => new((HashSet<string>)Browser.GetField("selection", F)!.GetValue(window)!, StringComparer.OrdinalIgnoreCase);

            // Copy and paste, then the new file is selected for the user.
            Call(window, "Stage", new[] { Path.Combine(source, "one.txt") }, false);
            Call(window, "Paste", destination);
            var copied = Path.Combine(destination, "one.txt");
            Until(() => File.Exists(copied), "the copy did not arrive");
            Until(() => Selected().Contains(copied), "the pasted file was not selected");
            Check(File.Exists(Path.Combine(source, "one.txt")), "copy keeps the original");
            Check(Selected().SetEquals([copied]), "the pasted file is the selection");

            // Undo removes the copy; redo copies it again.
            Call(window, "UndoOrRedo", false);
            Until(() => !File.Exists(copied), "undo did not remove the copy");
            Check(File.Exists(Path.Combine(source, "one.txt")), "undo of a copy leaves the original alone");
            Call(window, "UndoOrRedo", true);
            Until(() => File.Exists(copied), "redo did not copy again");
            Check(true, "redo copies it again");

            // Move and undo.
            var two = Path.Combine(source, "two.txt");
            Call(window, "Stage", new[] { two }, true);
            Call(window, "Paste", destination);
            Until(() => File.Exists(Path.Combine(destination, "two.txt")) && !File.Exists(two), "the move did not finish");
            Check(true, "move relocates the file");
            Call(window, "UndoOrRedo", false);
            Until(() => File.Exists(two) && !File.Exists(Path.Combine(destination, "two.txt")), "undo did not move it back");
            Check(File.ReadAllText(two) == "two", "undo of a move puts the file back in its folder");

            // Delete to the Recycle Bin and restore.
            Call(window, "Remove", new[] { copied }, true, null);
            Until(() => !File.Exists(copied), "the file was not deleted");
            Check(true, "delete moves the file to the Recycle Bin");
            Call(window, "UndoOrRedo", false);
            Until(() => File.Exists(copied), "undo did not restore the deleted file");
            Check(File.ReadAllText(copied) == "one", "undo of a delete restores the file with its contents");

            // Nothing left to undo past the start of this test's own history is fine; the history is bounded.
            Console.WriteLine("PASS: file action checks completed.");
            return 0;
        }
        finally
        {
            window.Close();
            try { Directory.Delete(root, true); } catch (IOException) { }
            application.Shutdown();
        }
    }
}
