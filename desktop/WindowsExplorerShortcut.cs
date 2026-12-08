using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Fylr;

// Windows reserves Win+E for Explorer. The installed app can remap just that chord while it is running.
internal sealed class WindowsExplorerShortcut : IDisposable
{
    readonly Func<bool> queueOpen;
    readonly HookProc hookProc;
    readonly Thread thread;
    readonly object messenger = new();
    readonly TaskCompletionSource<Exception?> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly ShortcutPress press = new();
    uint threadId;
    volatile bool disposed;

    WindowsExplorerShortcut(Func<bool> queueOpen)
    {
        this.queueOpen = queueOpen;
        hookProc = OnKeyboard;
        thread = new Thread(Run) { IsBackground = true, Name = "Fylr Win+E shortcut" };
    }

    public bool IsRunning => !disposed && thread.IsAlive;

    public static WindowsExplorerShortcut Start(Func<bool> queueOpen)
    {
        var shortcut = new WindowsExplorerShortcut(queueOpen);
        shortcut.thread.Start();
        if (!shortcut.ready.Task.Wait(TimeSpan.FromSeconds(2)))
        {
            shortcut.Dispose();
            throw new IOException("Windows did not start the Win+E shortcut.");
        }
        if (shortcut.ready.Task.Result is { } error) throw error;
        return shortcut;
    }

    void Run()
    {
        // Create the message queue before publishing its thread ID so Dispose can always post WM_QUIT.
        _ = PeekMessageW(out _, 0, 0, 0, 0);
        lock (messenger) threadId = GetCurrentThreadId();
        var hook = SetWindowsHookExW(13, hookProc, GetModuleHandleW(null), 0);
        ready.TrySetResult(hook == 0 ? new Win32Exception(Marshal.GetLastWin32Error()) : null);
        try
        {
            while (hook != 0 && !disposed && GetMessageW(out _, 0, 0, 0) > 0) { }
        }
        finally
        {
            if (hook != 0) _ = UnhookWindowsHookEx(hook);
            lock (messenger) threadId = 0;
        }
    }

    nint OnKeyboard(int code, nint message, nint data)
    {
        if (!disposed && code == 0 && Marshal.ReadInt32(data) == 0x45 && (Marshal.ReadInt32(data, 8) & 0x10) == 0)
        {
            const int keyDown = 0x100, keyUp = 0x101, systemKeyDown = 0x104, systemKeyUp = 0x105;
            var up = (int)message is keyUp or systemKeyUp;
            if ((up || (int)message is keyDown or systemKeyDown) && press.Handle(up, TryOpen)) return 1;
        }
        return CallNextHookEx(0, code, message, data);
    }

    bool TryOpen()
    {
        static bool Down(int key) => GetAsyncKeyState(key) < 0;
        if (!(Down(0x5B) || Down(0x5C)) || Down(0x10) || Down(0x11) || Down(0x12)) return false;

        // PowerToys uses the reserved 0xFF key-up to mark the Windows modifier as used without
        // typing a key. Leave Win+E with Explorer if Windows rejects this input or Fylr is shutting down.
        var input = new Input { Type = 1, Value = new InputValue { Keyboard = new KeyInput { Key = 0xFF, Flags = 2 } } };
        if (SendInput(1, in input, Marshal.SizeOf<Input>()) != 1) return false;
        try { return queueOpen(); }
        catch (InvalidOperationException) { return false; }
    }

    public void Dispose()
    {
        disposed = true;
        lock (messenger)
            if (threadId != 0) _ = PostThreadMessageW(threadId, 0x12, 0, 0);
    }

    internal sealed class ShortcutPress
    {
        bool down, handled;

        internal bool Handle(bool up, Func<bool> tryOpen)
        {
            if (up)
            {
                var suppress = handled;
                down = handled = false;
                return suppress;
            }
            if (!down)
            {
                down = true;
                handled = tryOpen();
            }
            return handled;
        }
    }

    delegate nint HookProc(int code, nint message, nint data);
    [StructLayout(LayoutKind.Sequential)] struct Message
    {
        public nint Window;
        public uint Id;
        public nuint WParam;
        public nint LParam;
        public uint Time;
        public int X, Y;
        public uint Private;
    }
    [StructLayout(LayoutKind.Sequential)] struct Input { public uint Type; public InputValue Value; }
    [StructLayout(LayoutKind.Explicit)] struct InputValue
    {
        [FieldOffset(0)] public KeyInput Keyboard;
        [FieldOffset(0)] public MouseInput Mouse;
    }
    [StructLayout(LayoutKind.Sequential)] struct KeyInput
    {
        public ushort Key, Scan;
        public uint Flags, Time;
        public nuint Extra;
    }
    [StructLayout(LayoutKind.Sequential)] struct MouseInput
    {
        public int X, Y;
        public uint Data, Flags, Time;
        public nuint Extra;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)] static extern nint GetModuleHandleW(string? name);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", SetLastError = true)] static extern nint SetWindowsHookExW(int type, HookProc callback, nint module, uint thread);
    [DllImport("user32.dll")] static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] static extern bool PeekMessageW(out Message message, nint window, uint min, uint max, uint remove);
    [DllImport("user32.dll")] static extern int GetMessageW(out Message message, nint window, uint min, uint max);
    [DllImport("user32.dll")] static extern bool PostThreadMessageW(uint thread, uint message, nuint wParam, nint lParam);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern uint SendInput(uint count, in Input input, int size);
}
