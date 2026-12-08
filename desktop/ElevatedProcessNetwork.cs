using Microsoft.Win32.SafeHandles;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;

namespace Fylr;

// The elevated helper sends only aggregate rates over a local pipe. It receives no commands.
internal sealed class ElevatedProcessNetwork : IDisposable
{
    internal const string Argument = "--process-network-telemetry";
    const int MaximumRates = 16_384, RateSize = 28;
    const int ApprovalCanceled = 1223;
    const PipeAccessRights SamplerAccess = PipeAccessRights.Write | PipeAccessRights.Synchronize;
    readonly CancellationTokenSource stop = new();
    readonly Task reader;
    bool disposed;
    volatile bool approvalWasCanceled;
    Frame latest = new(ProcessNetworkStatus.Waiting, [], 0);

    sealed record Frame(ProcessNetworkStatus Status, Dictionary<int, ProcessNetworkRate> Rates, long Received);

    internal ElevatedProcessNetwork()
    {
        var token = stop.Token;
        reader = Task.Run(() => Collect(token), token);
    }

    internal bool ApprovalWasCanceled => approvalWasCanceled;

    internal static bool HasAdministratorToken()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    internal ProcessNetworkStatus Read(IReadOnlyList<TaskProcess> processes)
    {
        var frame = Volatile.Read(ref latest);
        var status = frame.Status;
        if (status == ProcessNetworkStatus.Ready && Stopwatch.GetElapsedTime(frame.Received).TotalSeconds > 4)
            status = ProcessNetworkStatus.Unavailable;
        foreach (var process in processes)
        {
            if (status == ProcessNetworkStatus.Ready && frame.Rates.TryGetValue(process.Pid, out var rate) &&
                rate.Started == TaskManagerData.StartIdentity(process))
                (process.DownloadBytesPerSecond, process.UploadBytesPerSecond) = (rate.Download, rate.Upload);
            else
                (process.DownloadBytesPerSecond, process.UploadBytesPerSecond) = (null, null);
        }
        return status;
    }

    async Task Collect(CancellationToken token)
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var sid = identity.User ?? throw new UnauthorizedAccessException("Windows could not identify the current user.");
            var security = new PipeSecurity();
            security.SetOwner(sid);
            security.AddAccessRule(new PipeAccessRule(sid, PipeAccessRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                SamplerAccess, AccessControlType.Allow));
            var nonce = Guid.NewGuid();
            using var pipe = NamedPipeServerStreamAcl.Create(PipeName(nonce), PipeDirection.In, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
            var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Fylr's application path is unavailable.");
            var launch = new ProcessStartInfo(executable)
            {
                WorkingDirectory = Environment.SystemDirectory, Verb = "runas", UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            launch.ArgumentList.Add(Argument);
            launch.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            launch.ArgumentList.Add(nonce.ToString("N"));
            token.ThrowIfCancellationRequested();
            using var helper = Process.Start(launch) ?? throw new IOException("Windows did not start the network sampler.");
            using (var connect = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                connect.CancelAfter(TimeSpan.FromSeconds(8));
                await pipe.WaitForConnectionAsync(connect.Token).ConfigureAwait(false);
            }
            if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var client) || client != (uint)helper.Id)
                throw new IOException("Unexpected network sampler connection.");

            while (!token.IsCancellationRequested)
            {
                using var frameTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                frameTimeout.CancelAfter(TimeSpan.FromSeconds(6));
                var snapshot = await ReadSnapshot(pipe, frameTimeout.Token).ConfigureAwait(false);
                Dictionary<int, ProcessNetworkRate> rates = new(snapshot.Rates.Length);
                foreach (var rate in snapshot.Rates) rates.Add(rate.Pid, rate);
                Volatile.Write(ref latest, new Frame(snapshot.Status, rates, Stopwatch.GetTimestamp()));
                if (snapshot.Status is ProcessNetworkStatus.Denied or ProcessNetworkStatus.Unavailable) return;
            }
        }
        catch (Exception error) when (error is Win32Exception or IOException or InvalidDataException or UnauthorizedAccessException or
            InvalidOperationException or ArgumentException or OperationCanceledException or System.Security.SecurityException)
        {
            if (token.IsCancellationRequested) return;
            approvalWasCanceled = error is Win32Exception { NativeErrorCode: ApprovalCanceled };
            var status = error is Win32Exception { NativeErrorCode: ApprovalCanceled or 5 }
                ? ProcessNetworkStatus.Denied : ProcessNetworkStatus.Unavailable;
            Volatile.Write(ref latest, new Frame(status, [], 0));
        }
    }

    internal static async Task<int> RunHelper(string[] args)
    {
        if (args is not [Argument, var pidText, var nonceText] ||
            !int.TryParse(pidText, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var pid) ||
            pid <= 0 || !Guid.TryParseExact(nonceText, "N", out var nonce) || !HasAdministratorToken()) return 2;
        try
        {
            using var parent = Process.GetProcessById(pid);
            using var current = Process.GetCurrentProcess();
            if (parent.SessionId != current.SessionId ||
                !string.Equals(parent.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) return 2;
            using var lifetime = new CancellationTokenSource();
            parent.Exited += (_, _) =>
            {
                try { lifetime.Cancel(); }
                catch (ObjectDisposedException) { }
            };
            parent.EnableRaisingEvents = true;
            if (parent.HasExited) return 0;
            using var pipe = new NamedPipeClientStream(".", PipeName(nonce), SamplerAccess, PipeOptions.Asynchronous,
                TokenImpersonationLevel.Identification, HandleInheritability.None);
            await pipe.ConnectAsync(5000, lifetime.Token).ConfigureAwait(false);
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var server) || server != (uint)pid) return 2;
            using var capture = new TaskManagerProcessNetwork();
            while (!lifetime.IsCancellationRequested)
            {
                var snapshot = capture.Capture();
                using var send = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                send.CancelAfter(TimeSpan.FromSeconds(4));
                await WriteSnapshot(pipe, snapshot, send.Token).ConfigureAwait(false);
                if (snapshot.Status is ProcessNetworkStatus.Denied or ProcessNetworkStatus.Unavailable) return 0;
                await Task.Delay(1050, lifetime.Token).ConfigureAwait(false);
            }
            return 0;
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or UnauthorizedAccessException or
            Win32Exception or InvalidOperationException or ArgumentException or TimeoutException or System.Security.SecurityException) { return 1; }
    }

    static string PipeName(Guid nonce) => $"Fylr.NetworkRates.{nonce:N}";

    internal static async Task<ProcessNetworkSnapshot> ReadSnapshot(Stream stream, CancellationToken token)
    {
        var header = new byte[8];
        await stream.ReadExactlyAsync(header, token).ConfigureAwait(false);
        var status = (ProcessNetworkStatus)BinaryPrimitives.ReadInt32LittleEndian(header);
        var count = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4));
        if (!Enum.IsDefined(status) || count < 0 || count > MaximumRates || (count > 0 && status != ProcessNetworkStatus.Ready))
            throw new InvalidDataException("An invalid network rate sample was received.");
        var bytes = new byte[count * RateSize];
        await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        var rates = new ProcessNetworkRate[count];
        HashSet<int> observed = [];
        for (var index = 0; index < count; index++)
        {
            var row = bytes.AsSpan(index * RateSize, RateSize);
            var rate = new ProcessNetworkRate(BinaryPrimitives.ReadInt32LittleEndian(row), BinaryPrimitives.ReadInt64LittleEndian(row[4..]),
                BinaryPrimitives.ReadDoubleLittleEndian(row[12..]), BinaryPrimitives.ReadDoubleLittleEndian(row[20..]));
            if (rate.Pid <= 0 || rate.Started <= 0 || !double.IsFinite(rate.Download) || !double.IsFinite(rate.Upload) ||
                rate.Download < 0 || rate.Upload < 0 || !observed.Add(rate.Pid))
                throw new InvalidDataException("An invalid network rate was received.");
            rates[index] = rate;
        }
        return new(status, rates);
    }

    internal static Task WriteSnapshot(Stream stream, ProcessNetworkSnapshot snapshot, CancellationToken token)
    {
        var count = Math.Min(snapshot.Rates.Length, MaximumRates);
        var bytes = new byte[8 + count * RateSize];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, (int)snapshot.Status);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), count);
        for (var index = 0; index < count; index++)
        {
            var rate = snapshot.Rates[index];
            var row = bytes.AsSpan(8 + index * RateSize, RateSize);
            BinaryPrimitives.WriteInt32LittleEndian(row, rate.Pid);
            BinaryPrimitives.WriteInt64LittleEndian(row[4..], rate.Started);
            BinaryPrimitives.WriteDoubleLittleEndian(row[12..], rate.Download);
            BinaryPrimitives.WriteDoubleLittleEndian(row[20..], rate.Upload);
        }
        return stream.WriteAsync(bytes, token).AsTask();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        stop.Cancel();
        _ = reader.ContinueWith(_ => stop.Dispose(), TaskScheduler.Default);
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint processId);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);
}
