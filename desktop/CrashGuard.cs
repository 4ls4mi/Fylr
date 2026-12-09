using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace Fylr;

// A mistake in one button, menu or drawing step (an InvalidOperationException from WPF, for example) used to end the whole
// app: the crash dumps were all of that kind. Errors raised on the window's thread are written to crash.log in the data
// folder and the app keeps running. If the same failure keeps repeating (a drawing step that throws on every frame) the app
// is let go after all, so it never sits there unusable.
static class CrashGuard
{
    const int BurstLimit = 30;
    static readonly TimeSpan BurstWindow = TimeSpan.FromSeconds(10);
    static readonly object gate = new();
    static long burstStart;
    static int burstCount;

    internal static void Install(Application application, string dataDirectory)
    {
        var log = Path.Combine(dataDirectory, "crash.log");
        application.DispatcherUnhandledException += (_, args) =>
        {
            var keepRunning = Recoverable(args.Exception) && !Repeating();
            Write(log, keepRunning ? "Recovered" : "Fatal", args.Exception);
            args.Handled = keepRunning;
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Write(log, "Unobserved task", args.Exception);
            args.SetObserved();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception error) Write(log, "Fatal (background thread)", error);
        };
    }

    static bool Recoverable(Exception error) => error is not (OutOfMemoryException or InsufficientExecutionStackException
        or AccessViolationException or BadImageFormatException or TypeInitializationException);

    static bool Repeating()
    {
        lock (gate)
        {
            var now = Environment.TickCount64;
            if (now - burstStart > BurstWindow.TotalMilliseconds) { burstStart = now; burstCount = 0; }
            return ++burstCount > BurstLimit;
        }
    }

    static void Write(string log, string kind, Exception error)
    {
        try
        {
            lock (gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(log)!);
                // Keep the log small: start over once it passes 1 MB.
                if (File.Exists(log) && new FileInfo(log).Length > 1_048_576) File.Delete(log);
                File.AppendAllText(log, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {kind} in Fylr {typeof(CrashGuard).Assembly.GetName().Version}{Environment.NewLine}{error}{Environment.NewLine}{Environment.NewLine}");
            }
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException) { }
    }
}
