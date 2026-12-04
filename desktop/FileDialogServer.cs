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
    string Folder, string DefaultExtension, int FilterIndex, IReadOnlyList<(string Name, string Spec)> Filters);

// Answers the stand-in file dialog (fylrdlg.dll) that other programs load: one request, one answer, over a per-user
// named pipe. The answer is "ok<TAB>filterIndex<TAB>path...", "cancel", or "windows" (use the Windows dialog).
sealed class FileDialogServer : IDisposable
{
    readonly Dispatcher dispatcher;
    readonly Func<FileDialogRequest, string> answer;
    readonly CancellationTokenSource stop = new();
    Task? loop;

    public FileDialogServer(Dispatcher dispatcher, Func<FileDialogRequest, string> answer)
    {
        this.dispatcher = dispatcher;
        this.answer = answer;
    }

    public static string PipeName()
    {
        var user = Environment.GetEnvironmentVariable("USERNAME") ?? "";
        var clean = new StringBuilder();
        foreach (var letter in user)
            if (char.IsLetterOrDigit(letter) || letter is '_' or '-') clean.Append(letter);
        return "fylr-file-dialog-" + clean;
    }

    public void Start() => loop ??= Task.Run(Listen);

    async Task Listen()
    {
        var security = new PipeSecurity();
        if (WindowsIdentity.GetCurrent().User is { } me)
            security.AddAccessRule(new PipeAccessRule(me, PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance, AccessControlType.Allow));
        while (!stop.IsCancellationRequested)
        {
            NamedPipeServerStream pipe;
            try
            {
                pipe = NamedPipeServerStreamAcl.Create(PipeName(), PipeDirection.InOut, 8, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous, 8192, 8192, security);
            }
            catch (IOException) { await Task.Delay(1000, stop.Token).ContinueWith(_ => { }); continue; }
            catch (UnauthorizedAccessException) { await Task.Delay(1000, stop.Token).ContinueWith(_ => { }); continue; }
            try { await pipe.WaitForConnectionAsync(stop.Token); }
            catch (OperationCanceledException) { pipe.Dispose(); return; }
            catch (IOException) { pipe.Dispose(); continue; }
            _ = Task.Run(() => Serve(pipe));
        }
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
                    try { reply = await dispatcher.InvokeAsync(() => answer(request)).Task; }
                    catch (Exception error) when (error is InvalidOperationException or IOException) { reply = "windows"; }
                }
                var bytes = new UTF8Encoding(false).GetBytes(reply + "\n");
                await pipe.WriteAsync(bytes, stop.Token);
                await pipe.FlushAsync(stop.Token);
            }
            catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException) { }
        }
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
        return new FileDialogRequest(kind, multiple, new IntPtr(owner), title, ok, name, folder, ext, Math.Max(1, index), filters);
    }

    public void Dispose()
    {
        stop.Cancel();
    }
}
