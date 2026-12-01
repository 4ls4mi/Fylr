using Microsoft.Win32.SafeHandles;
using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Fylr;

sealed record BrowserActivation(string? Location, string? Archive, bool Background)
{
    public bool Hidden { get; init; }
    public bool Startup { get; init; }
    // An item to select once Location is open: the "open the folder and select this file" request.
    public string? Select { get; init; }
}

sealed class BrowserInstance : IDisposable
{
    const int MaximumMessageSize = 512 * 1024;
    const byte Accepted = 1;
    const PipeOptions Options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
    readonly Mutex gate;
    readonly string pipeName;
    readonly PipeSecurity? pipeSecurity;
    readonly CancellationTokenSource lifetime = new();
    Task? listener;
    bool ownsGate;

    public BrowserInstance(string profile)
    {
        using var process = Process.GetCurrentProcess();
        using var user = WindowsIdentity.GetCurrent();
        var container = AppContainerSid(user.AccessToken);
        var scope = $"{user.User?.Value}:{container?.Value}:{process.SessionId}:{profile.ToUpperInvariant()}";
        var name = "Fylr.Browser." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scope)));
        gate = new Mutex(false, @"Local\" + name);
        pipeName = @"LOCAL\" + name;
        if (container != null)
        {
            var owner = user.Owner!;
            pipeSecurity = new PipeSecurity();
            pipeSecurity.SetOwner(owner);
            pipeSecurity.AddAccessRule(new PipeAccessRule(owner, PipeAccessRights.FullControl, AccessControlType.Allow));
            pipeSecurity.AddAccessRule(new PipeAccessRule(container, PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance,
                AccessControlType.Allow));
        }
    }

    // Null gives this launch ownership of the browser. Otherwise the value is the launch's exit code.
    public int? Redirect(BrowserActivation activation)
    {
        var message = JsonSerializer.SerializeToUtf8Bytes(activation);
        if (message.Length > MaximumMessageSize) return 2;
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, message.Length);
        var wait = Stopwatch.StartNew();
        while (wait.Elapsed < TimeSpan.FromSeconds(10))
        {
            try { ownsGate = gate.WaitOne(0); }
            catch (AbandonedMutexException) { ownsGate = true; }
            if (ownsGate) return null;
            if (Send(header, message, !activation.Background).GetAwaiter().GetResult()) return 0;
        }
        return 2;
    }

    async Task<bool> Send(byte[] header, byte[] message, bool foreground)
    {
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, Options, TokenImpersonationLevel.Identification);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var reply = new byte[1];
        try
        {
            await pipe.ConnectAsync(300, timeout.Token).ConfigureAwait(false);
            if (foreground && GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var processId))
                AllowSetForegroundWindow(processId);
            await pipe.WriteAsync(header, timeout.Token).ConfigureAwait(false);
            await pipe.WriteAsync(message, timeout.Token).ConfigureAwait(false);
            await pipe.ReadExactlyAsync(reply, timeout.Token).ConfigureAwait(false);
            return reply[0] == Accepted;
        }
        catch (Exception error) when (error is IOException or TimeoutException or OperationCanceledException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            Thread.Sleep(150);
            return false;
        }
    }

    public void Listen(Action<BrowserActivation> activate)
    {
        var pipe = pipeSecurity == null
            ? new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, Options)
            : NamedPipeServerStreamAcl.Create(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous, 0, 0, pipeSecurity);
        listener = Task.Run(async () =>
        {
            using var connection = pipe;
            var token = lifetime.Token;
            try
            {
                while (!token.IsCancellationRequested)
                {
                    await connection.WaitForConnectionAsync(token);
                    using var request = CancellationTokenSource.CreateLinkedTokenSource(token);
                    request.CancelAfter(TimeSpan.FromSeconds(2));
                    try
                    {
                        var header = new byte[4];
                        await connection.ReadExactlyAsync(header, request.Token);
                        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
                        if (length is < 1 or > MaximumMessageSize) continue;
                        var message = new byte[length];
                        await connection.ReadExactlyAsync(message, request.Token);
                        if (JsonSerializer.Deserialize<BrowserActivation>(message) is not { } activation) continue;
                        activate(activation);
                        await connection.WriteAsync(new byte[] { Accepted }, request.Token);
                        // Keep the acknowledgement available until the client reads it and closes its end.
                        await connection.ReadAtLeastAsync(header.AsMemory(0, 1), 1, false, request.Token);
                    }
                    catch (Exception error) when (error is IOException or JsonException or OperationCanceledException) { }
                    finally { connection.Disconnect(); }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        });
    }

    static SecurityIdentifier? AppContainerSid(SafeAccessTokenHandle token)
    {
        const int tokenAppContainerSid = 31;
        GetTokenInformation(token, tokenAppContainerSid, IntPtr.Zero, 0, out var size);
        if (size < IntPtr.Size) return null;
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (!GetTokenInformation(token, tokenAppContainerSid, buffer, size, out _)) return null;
            var sid = Marshal.ReadIntPtr(buffer);
            return sid == IntPtr.Zero ? null : new SecurityIdentifier(sid);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    [DllImport("advapi32.dll")]
    static extern bool GetTokenInformation(SafeAccessTokenHandle token, int information, IntPtr buffer, int length, out int requiredLength);

    public void Dispose()
    {
        lifetime.Cancel();
        try { listener?.GetAwaiter().GetResult(); }
        finally
        {
            if (ownsGate) gate.ReleaseMutex();
            gate.Dispose();
            lifetime.Dispose();
        }
    }

    [DllImport("kernel32.dll")]
    static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);

    [DllImport("user32.dll")]
    static extern bool AllowSetForegroundWindow(uint processId);
}
