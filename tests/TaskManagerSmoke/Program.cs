using System;
using System.Collections;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;

// Checks the Task Manager's data layer against the real machine: process list, CPU cap through a job object, connections.
static class Program
{
    const BindingFlags S = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    static readonly Assembly Fylr = Assembly.Load("Fylr.Desktop");
    static Type T(string name) => Fylr.GetType("Fylr." + name, true)!;
    static void Check(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); Console.WriteLine("PASS: " + message); }

    static int Main()
    {
        var data = T("TaskManagerData");
        var limits = T("TaskManagerLimits");
        var read = data.GetMethod("ReadProcesses", S)!;
        var first = (IList)read.Invoke(null, [null])!;
        Check(first.Count > 20, "lists the running processes (" + first.Count + ")");
        var system = data.GetMethod("ReadSystem", S)!.Invoke(null, null)!;
        Thread.Sleep(700);
        system = data.GetMethod("ReadSystem", S)!.Invoke(null, null)!;
        var total = (long)system.GetType().GetProperty("MemoryTotal")!.GetValue(system)!;
        Check(total > 1L << 30, "reads system memory");
        var connections = (IList)limits.GetMethod("ReadConnections", S)!.Invoke(null, null)!;
        Check(connections.Count > 0, "reads network connections (" + connections.Count + ")");
        var startup = (IList)T("TaskManagerSystem").GetMethod("ReadStartup", S)!.Invoke(null, null)!;
        Console.WriteLine("  startup items: " + startup.Count);
        var services = (IList)T("TaskManagerSystem").GetMethod("ReadServices", S)!.Invoke(null, null)!;
        Check(services.Count > 50, "lists Windows services (" + services.Count + ")");

        // A busy child process, capped to 10 percent of the CPU.
        var busy = Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -Command \"while($true){ }\"") { UseShellExecute = false, CreateNoWindow = true })!;
        try
        {
            Thread.Sleep(1500);
            double Measure()
            {
                read.Invoke(null, [null]);
                Thread.Sleep(2500);
                var list = (IList)read.Invoke(null, [null])!;
                foreach (var item in list)
                    if ((int)item.GetType().GetField("Pid")!.GetValue(item)! == busy.Id) return (double)item.GetType().GetField("Cpu")!.GetValue(item)!;
                return -1;
            }
            var before = Measure() * Environment.ProcessorCount;
            Console.WriteLine($"  busy process uses about {before:0}% of one core before the cap");
            var error = (string?)limits.GetMethod("SetCpuCap", S)!.Invoke(null, [busy.Id, 10]);
            Check(error == null, "applies a CPU cap" + (error != null ? ": " + error : ""));
            var after = Measure() * Environment.ProcessorCount / Environment.ProcessorCount;
            var perMachine = after;
            Console.WriteLine($"  after the cap it uses {perMachine:0.0}% of the whole machine (cap is 10%)");
            Check(perMachine < 14, "the cap holds the process to about 10 percent of the machine");
            Check((string?)limits.GetMethod("SetMemoryCap", S)!.Invoke(null, [busy.Id, 4096]) == null, "applies a memory cap");
            limits.GetMethod("SetCpuCap", S)!.Invoke(null, [busy.Id, 0]);
            limits.GetMethod("SetMemoryCap", S)!.Invoke(null, [busy.Id, 0]);
            Check(data.GetMethod("SetEfficiency", S)!.Invoke(null, [busy.Id, true]) is true, "efficiency mode applies");
            Check(data.GetMethod("Terminate", S)!.Invoke(null, [busy.Id]) is true, "ends the process");
        }
        finally { try { busy.Kill(); } catch (InvalidOperationException) { } }
        Console.WriteLine("PASS: Task Manager data checks completed.");
        return 0;
    }
}
