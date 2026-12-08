using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;

static partial class Program
{
    static void CheckElevatedNetworkTransport() => RunElevatedNetworkTransport().GetAwaiter().GetResult();

    static async Task RunElevatedNetworkTransport()
    {
        var transport = T("ElevatedProcessNetwork");
        var rateType = T("ProcessNetworkRate");
        var statusType = T("ProcessNetworkStatus");
        var snapshotType = T("ProcessNetworkSnapshot");
        var read = transport.GetMethod("ReadSnapshot", S)!;
        var write = transport.GetMethod("WriteSnapshot", S)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        async Task<object> Read(Stream stream)
        {
            var task = (Task)read.Invoke(null, [stream, timeout.Token])!;
            await task;
            return task.GetType().GetProperty("Result")!.GetValue(task)!;
        }
        object Snapshot(string status, params object[] rows)
        {
            var rates = Array.CreateInstance(rateType, rows.Length);
            for (var index = 0; index < rows.Length; index++) rates.SetValue(rows[index], index);
            return Activator.CreateInstance(snapshotType, Enum.Parse(statusType, status), rates)!;
        }

        var pipeName = "fylr-network-binary-test-" + Guid.NewGuid().ToString("N");
        using var receiver = new NamedPipeServerStream(pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var sender = new NamedPipeClientStream(".", pipeName, PipeAccessRights.Write | PipeAccessRights.Synchronize,
            PipeOptions.Asynchronous, TokenImpersonationLevel.Identification, HandleInheritability.None);
        await Task.WhenAll(receiver.WaitForConnectionAsync(timeout.Token), sender.ConnectAsync(timeout.Token));
        bool BindsToCaller(string method, PipeStream pipe)
        {
            object[] arguments = [pipe.SafePipeHandle, 0u];
            return (bool)transport.GetMethod(method, S)!.Invoke(null, arguments)! && (uint)arguments[1] == (uint)Environment.ProcessId;
        }
        Check(BindsToCaller("GetNamedPipeServerProcessId", sender) && BindsToCaller("GetNamedPipeClientProcessId", receiver),
            "the Windows pipe identifies the sending and receiving processes");

        var record = Activator.CreateInstance(rateType, 23, 133_000_000_000_000_000L, 98304d, 12.5d)!;
        var pending = Read(receiver);
        await (Task)write.Invoke(null, [sender, Snapshot("Ready", record), timeout.Token])!;
        var snapshot = await pending;
        var incoming = ((Array)snapshotType.GetProperty("Rates")!.GetValue(snapshot)!).GetValue(0);
        Check(Equals(incoming, record), "the helper transport preserves measured download, upload, and process identity");

        pending = Read(receiver);
        await (Task)write.Invoke(null, [sender, Snapshot("Denied"), timeout.Token])!;
        snapshot = await pending;
        Check(snapshotType.GetProperty("Status")!.GetValue(snapshot)!.ToString() == "Denied" &&
            ((Array)snapshotType.GetProperty("Rates")!.GetValue(snapshot)!).Length == 0,
            "permission failures carry no fabricated network measurements");

        var oversized = new byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(oversized, Convert.ToInt32(Enum.Parse(statusType, "Ready")));
        BinaryPrimitives.WriteInt32LittleEndian(oversized.AsSpan(4), int.MaxValue);
        using var invalid = new MemoryStream(oversized);
        await Reject(invalid);
        using var repeated = new MemoryStream();
        await (Task)write.Invoke(null, [repeated, Snapshot("Ready", record, record), timeout.Token])!;
        repeated.Position = 0;
        await Reject(repeated);
        Check(true, "the unprivileged receiver rejects oversized frames and duplicate process identities");

        async Task Reject(Stream stream)
        {
            try { _ = await Read(stream); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("The rate reader accepted an invalid frame.");
        }
    }
}
