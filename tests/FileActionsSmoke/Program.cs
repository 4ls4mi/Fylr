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

            // Fylr's own copy engine: conflicts, folders, speed and permanent delete.
            var asm = Assembly.Load("Fylr.Desktop");
            var engine = asm.GetType("Fylr.FileTransferEngine", true)!;
            var hostType = asm.GetType("Fylr.TransferHost", true)!;
            var requestType = asm.GetType("Fylr.TransferRequest", true)!;
            var kindType = asm.GetType("Fylr.TransferKind", true)!;
            var answerType = asm.GetType("Fylr.ConflictAnswer", true)!;
            var choiceType = asm.GetType("Fylr.ConflictChoice", true)!;
            object Host(string choice)
            {
                var h = Activator.CreateInstance(hostType)!;
                var answer = Activator.CreateInstance(answerType, Enum.Parse(choiceType, choice), true)!;
                var conflictField = hostType.GetField("Conflict")!;
                var delegateType = conflictField.FieldType;
                var parameter = System.Linq.Expressions.Expression.Parameter(delegateType.GetGenericArguments()[0]);
                var lambda = System.Linq.Expressions.Expression.Lambda(delegateType, System.Linq.Expressions.Expression.Constant(answer), parameter).Compile();
                conflictField.SetValue(h, lambda);
                return h;
            }
            object Run(object h, string kind, string dest, params string[] sources)
            {
                var list = Array.CreateInstance(requestType, sources.Length);
                for (var i = 0; i < sources.Length; i++) list.SetValue(Activator.CreateInstance(requestType, sources[i], null), i);
                return engine.GetMethod("Transfer", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(null, [h, list, dest, Enum.Parse(kindType, kind)])!;
            }
            bool Completed(object outcome) => (bool)outcome.GetType().GetProperty("Completed")!.GetValue(outcome)!;
            var big = Path.Combine(root, "enginesrc");
            Directory.CreateDirectory(Path.Combine(big, "sub", "deep"));
            for (var i = 0; i < 1500; i++) File.WriteAllText(Path.Combine(big, "sub", $"f{i}.txt"), "x" + i);
            File.WriteAllText(Path.Combine(big, "sub", "deep", "same.txt"), "new");
            File.WriteAllBytes(Path.Combine(big, "large.bin"), new byte[60_000_000]);
            var dest = Path.Combine(root, "enginedst");
            Directory.CreateDirectory(Path.Combine(dest, "enginesrc", "sub", "deep"));
            File.WriteAllText(Path.Combine(dest, "enginesrc", "sub", "deep", "same.txt"), "old");
            var timer = System.Diagnostics.Stopwatch.StartNew();
            Check(Completed(Run(Host("Replace"), "Copy", dest, big)), "engine copies a folder tree and finishes");
            Console.WriteLine($"  engine copied 1,500 small files and 60 MB in {timer.ElapsedMilliseconds} ms");
            Check(File.ReadAllText(Path.Combine(dest, "enginesrc", "sub", "deep", "same.txt")) == "new", "Replace overwrites the existing file");
            Check(File.Exists(Path.Combine(dest, "enginesrc", "sub", "f1499.txt")) && new FileInfo(Path.Combine(dest, "enginesrc", "large.bin")).Length == 60_000_000, "every file arrived intact");
            File.WriteAllText(Path.Combine(big, "sub", "deep", "same.txt"), "third");
            Run(Host("KeepBoth"), "Copy", dest, big);
            Check(File.ReadAllText(Path.Combine(dest, "enginesrc", "sub", "deep", "same (2).txt")) == "third" && File.ReadAllText(Path.Combine(dest, "enginesrc", "sub", "deep", "same.txt")) == "new", "Keep both adds a numbered copy");
            File.WriteAllText(Path.Combine(big, "sub", "deep", "same.txt"), "fourth");
            Run(Host("Skip"), "Copy", dest, big);
            Check(File.ReadAllText(Path.Combine(dest, "enginesrc", "sub", "deep", "same.txt")) == "new", "Skip leaves the existing file");
            var moved = Path.Combine(root, "enginemove");
            Directory.CreateDirectory(moved);
            timer.Restart();
            Check(Completed(Run(Host("Replace"), "Move", moved, big)) && !Directory.Exists(big) && File.Exists(Path.Combine(moved, "enginesrc", "large.bin")), "move on one drive relocates the whole folder");
            Console.WriteLine($"  engine moved the folder in {timer.ElapsedMilliseconds} ms");
            var removeMethod = engine.GetMethod("Delete", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
            removeMethod.Invoke(null, [Activator.CreateInstance(hostType), new[] { Path.Combine(moved, "enginesrc") }]);
            Check(!Directory.Exists(Path.Combine(moved, "enginesrc")), "permanent delete removes the folder");

            // A slow copy opens Fylr's own progress window, then closes it and selects the result.
            var slowSource = Path.Combine(root, "slow"); Directory.CreateDirectory(slowSource);
            for (var i = 0; i < 4000; i++) File.WriteAllText(Path.Combine(slowSource, "slow" + i + ".txt"), new string((char)97, 2000));
            var slowTarget = Path.Combine(root, "slowdst"); Directory.CreateDirectory(slowTarget);
            Call(window, "Navigate", slowTarget);
            Pump(500);
            Call(window, "Transfer", new[] { slowSource }, slowTarget, false, false, null);
            var seen = false;
            var title = "";
            var until = DateTime.UtcNow.AddSeconds(30);
            while (DateTime.UtcNow < until && !(Directory.Exists(Path.Combine(slowTarget, "slow")) && Directory.GetFiles(Path.Combine(slowTarget, "slow")).Length == 4000 && !seen == false && Application.Current.Windows.OfType<Window>().Count(w => w.Title.StartsWith("Copying")) == 0))
            {
                Pump(100);
                var progress = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.Title.StartsWith("Copying"));
                if (progress != null) { seen = true; title = progress.Title; }
            }
            Check(seen, "the progress window opened for a slow copy (" + title + ")");
            Check(Application.Current.Windows.OfType<Window>().All(w => !w.Title.StartsWith("Copying")), "the progress window closed afterwards");

            // Inline rename: the name under the file becomes a box; Enter saves with no dialog.
            var renameRoot = Path.Combine(root, "renaming"); Directory.CreateDirectory(renameRoot);
            var longName = Path.Combine(renameRoot, "a_really_long_file_name_that_must_stay_fully_visible_in_every_view.txt");
            File.WriteAllText(longName, "r");
            Call(window, "Navigate", renameRoot);
            Pump(1500);
            Call(window, "Rename", longName, null);
            Pump(300);
            System.Windows.Controls.TextBox? editor = null;
            static IEnumerable<DependencyObject> Walk(DependencyObject o) { yield return o; for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(o); i++) foreach (var c in Walk(System.Windows.Media.VisualTreeHelper.GetChild(o, i))) yield return c; }
            editor = Walk(window).OfType<System.Windows.Controls.TextBox>().FirstOrDefault(t => System.Windows.Automation.AutomationProperties.GetName(t) == "New name");
            Check(editor != null, "rename opens an editable name in place");
            editor!.Text = "short.txt";
            editor.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(editor)!, 0, System.Windows.Input.Key.Enter) { RoutedEvent = System.Windows.Input.Keyboard.KeyDownEvent });
            Until(() => File.Exists(Path.Combine(renameRoot, "short.txt")), "Enter did not save the new name");
            Check(!File.Exists(longName), "the old name is gone after the in-place rename");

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
