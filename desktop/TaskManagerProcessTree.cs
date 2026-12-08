using System;
using System.Collections.Generic;
using System.Linq;

namespace Fylr;

internal sealed class TaskManagerProcessTree
{
    readonly Dictionary<int, TaskProcess> processes;
    readonly Dictionary<int, int> parents = new();
    readonly Dictionary<int, List<TaskProcess>> children = new();
    internal IReadOnlyList<TaskProcess> Roots { get; }

    internal TaskManagerProcessTree(IEnumerable<TaskProcess> snapshot)
    {
        processes = snapshot.Where(process => process.Pid > 0).ToDictionary(process => process.Pid);
        foreach (var child in processes.Values)
        {
            if (child.ParentPid == child.Pid || !processes.TryGetValue(child.ParentPid, out var parent)) continue;
            // A reused parent PID can point at a process that did not even exist when the child was launched.
            if (child.Started != default && parent.Started != default && parent.Started.ToFileTimeUtc() <= child.Started.ToFileTimeUtc())
                parents.Add(child.Pid, parent.Pid);
        }

        var checkedBranches = new HashSet<int>();
        foreach (var pid in parents.Keys.ToArray())
        {
            var branch = new HashSet<int>();
            var current = pid;
            while (!checkedBranches.Contains(current) && parents.TryGetValue(current, out var parent))
            {
                if (!branch.Add(current)) { parents.Remove(current); break; }
                current = parent;
            }
            checkedBranches.UnionWith(branch);
        }

        foreach (var (child, parent) in parents)
        {
            if (!children.TryGetValue(parent, out var branch)) children[parent] = branch = [];
            branch.Add(processes[child]);
        }
        Roots = processes.Values.Where(process => !parents.ContainsKey(process.Pid)).ToArray();
    }

    internal IReadOnlyList<TaskProcess> Children(int pid) => children.TryGetValue(pid, out var branch) ? branch : [];

    internal IEnumerable<TaskProcess> Ancestors(int pid)
    {
        while (parents.TryGetValue(pid, out var parent))
        {
            yield return processes[parent];
            pid = parent;
        }
    }

    internal HashSet<int> MatchesWithParents(IEnumerable<int> matches)
    {
        var visible = new HashSet<int>();
        foreach (var match in matches)
        {
            var current = match;
            while (visible.Add(current) && parents.TryGetValue(current, out var parent)) current = parent;
        }
        return visible;
    }

    internal IEnumerable<TaskProcess> ChildrenFirst(TaskProcess process)
    {
        if (!processes.TryGetValue(process.Pid, out var latest) || latest.Started != process.Started)
        {
            yield return process;
            yield break;
        }
        var stack = new Stack<(TaskProcess Process, bool Visited)>();
        stack.Push((latest, false));
        while (stack.TryPop(out var entry))
        {
            if (entry.Visited) { yield return entry.Process; continue; }
            stack.Push((entry.Process, true));
            foreach (var child in Children(entry.Process.Pid)) stack.Push((child, false));
        }
    }
}
