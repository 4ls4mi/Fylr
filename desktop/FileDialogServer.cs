using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace Fylr;

sealed record FileDialogRequest(string Kind, bool Multiple, IntPtr Owner, string Title, string OkLabel, string FileName,
    string Folder, string DefaultExtension, int FilterIndex, IReadOnlyList<(string Name, string Spec)> Filters)
{
    // Tell the other program when the picker is on screen and just before it closes, so it can block and unblock its
    // own window without Windows handing focus to some other program in between.
    public Action? Shown { get; set; }
    public Action? Closing { get; set; }
    // The program asked to confirm replacing an existing file; Fylr asks in its own dialog and answers "okc".
    public bool OverwritePrompt { get; init; }
}

// Answers the stand-in file dialog (fylrdlg.dll) that other programs load: one request, one answer, over a per-user
// named pipe. The answer is "ok<TAB>filterIndex<TAB>path...", "cancel", or "windows" (use the Windows dialog);
// "okc" instead of "ok" means Fylr already asked about replacing an existing file.
sealed class FileDialogServer : IDisposable
{
    readonly Dispatcher dispatcher;
    readonly Func<FileDialogRequest, Task<string>> answer;
    readonly CancellationTokenSource stop = new();
    Task? loop;
    int activeRequests;

    public bool IsBusy => Volatile.Read(ref activeRequests) > 0;

    public FileDialogServer(Dispatcher dispatcher, Func<FileDialogRequest, Task<string>> answer)
    {
        this.dispatcher = dispatcher;
        this.answer = answer;
    }

    public static string PipeName()
    {
        // FYLR_DIALOG_PIPE lets a test copy of Fylr use its own pipe instead of the real one; normal launches never set it.
        var user = Environment.GetEnvironmentVariable("FYLR_DIALOG_PIPE") is { Length: > 0 } custom ? custom : Environment.GetEnvironmentVariable("USERNAME") ?? "";
        var clean = new StringBuilder();
        foreach (var letter in user)
            if (char.IsLetterOrDigit(letter) || letter is '_' or '-') clean.Append(letter);
        return "fylr-file-dialog-" + clean;
    }

    public void Start()
    {
        if (loop != null) return;
        var security = new PipeSecurity();
        using var identity = WindowsIdentity.GetCurrent();
        if (identity.User is { } me)
            security.AddAccessRule(new PipeAccessRule(me, PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance, AccessControlType.Allow));
        // Create the first listener before publishing or repairing the COM registration. Its first caller
        // can connect immediately, even if the worker has yet to reach WaitForConnectionAsync.
        var name = PipeName();
        var initial = CreatePipe(name, security);
        loop = Task.Run(() => Listen(initial, name, security));
    }

    static NamedPipeServerStream CreatePipe(string name, PipeSecurity security) => NamedPipeServerStreamAcl.Create(name,
        PipeDirection.InOut, 8, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 8192, 8192, security);

    async Task Listen(NamedPipeServerStream initial, string name, PipeSecurity security)
    {
        NamedPipeServerStream? pending = initial;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                try { pending ??= CreatePipe(name, security); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    await Task.Delay(1000, stop.Token).ConfigureAwait(false);
                    continue;
                }
                try { await pending.WaitForConnectionAsync(stop.Token).ConfigureAwait(false); }
                catch (IOException)
                {
                    pending.Dispose();
                    pending = null;
                    continue;
                }
                var connected = pending;
                pending = null;
                Interlocked.Increment(ref activeRequests);
                _ = Task.Run(async () =>
                {
                    try { await Serve(connected).ConfigureAwait(false); }
                    finally { Interlocked.Decrement(ref activeRequests); }
                });
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally { pending?.Dispose(); }
    }

    async Task Serve(NamedPipeServerStream pipe)
    {
        using (pipe)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                var request = await ReadRequest(pipe, timeout.Token);
                var reply = "windows";
                if (request != null)
                {
                    request.Shown = () => Tell(pipe, "shown");
                    request.Closing = () =>
                    {
                        if (!Tell(pipe, "closing")) return;
                        // The program answers with one byte once its window is enabled again.
                        try { pipe.ReadAsync(new byte[2]).AsTask().Wait(TimeSpan.FromMilliseconds(500)); }
                        catch (Exception error) when (error is AggregateException or IOException or ObjectDisposedException) { }
                    };
                    try { reply = await dispatcher.InvokeAsync(() => answer(request)).Task.Unwrap().ConfigureAwait(false); }
                    catch (Exception error) when (error is InvalidOperationException or IOException) { reply = "windows"; }
                }
                var bytes = new UTF8Encoding(false).GetBytes(reply + "\n");
                await pipe.WriteAsync(bytes, stop.Token);
                await pipe.FlushAsync(stop.Token);
            }
            catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException) { }
        }
    }

    static bool Tell(Stream pipe, string message)
    {
        try
        {
            var bytes = new UTF8Encoding(false).GetBytes(message + "\n");
            pipe.Write(bytes, 0, bytes.Length);
            pipe.Flush();
            return true;
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException) { return false; }
    }

    static async Task<FileDialogRequest?> ReadRequest(Stream pipe, CancellationToken token)
    {
        var text = new StringBuilder();
        var buffer = new byte[4096];
        while (!text.ToString().Contains("\n\n", StringComparison.Ordinal))
        {
            var read = await pipe.ReadAsync(buffer, token);
            if (read <= 0) return null;
            text.Append(Encoding.UTF8.GetString(buffer, 0, read));
            if (text.Length > 1 << 20) return null;
        }
        string kind = "open", title = "", ok = "", name = "", folder = "", ext = "";
        var multiple = false;
        var overwritePrompt = false;
        long owner = 0;
        var index = 1;
        var filters = new List<(string, string)>();
        foreach (var line in text.ToString().Split('\n'))
        {
            var parts = line.TrimEnd('\r').Split('\t');
            if (parts.Length < 2) continue;
            switch (parts[0])
            {
                case "kind": kind = parts[1]; break;
                case "multi": multiple = parts[1] == "1"; break;
                case "overwritePrompt": overwritePrompt = parts[1] == "1"; break;
                case "owner": long.TryParse(parts[1], out owner); break;
                case "title": title = parts[1]; break;
                case "okLabel": ok = parts[1]; break;
                case "fileName": name = parts[1]; break;
                case "folder": folder = parts[1]; break;
                case "defaultExt": ext = parts[1]; break;
                case "filterIndex": int.TryParse(parts[1], out index); break;
                case "filter" when parts.Length >= 3: filters.Add((parts[1], parts[2])); break;
            }
        }
        return new FileDialogRequest(kind, multiple, new IntPtr(owner), title, ok, name, folder, ext, Math.Max(1, index), filters)
            { OverwritePrompt = overwritePrompt };
    }

    public void Dispose()
    {
        stop.Cancel();
    }
}
