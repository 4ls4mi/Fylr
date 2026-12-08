using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Fylr;

internal sealed record TaskCpuThread(ushort Group, int Number);
internal sealed record TaskCpuCore(int Number, byte EfficiencyClass, TaskCpuThread[] Threads);

internal sealed record TaskCpuTopology(TaskCpuCore[] Cores, int Packages)
{
    internal static readonly TaskCpuTopology Unavailable = new([], 0);
    internal int ThreadCount => Cores.Sum(core => core.Threads.Length);
    internal int GroupCount => Cores.SelectMany(core => core.Threads).Select(thread => thread.Group).Distinct().Count();

    internal bool CanLabelSamples(int sampleCount)
    {
        if (sampleCount <= 0 || GroupCount != 1 || ThreadCount != sampleCount) return false;
        return Cores.SelectMany(core => core.Threads).Select(thread => thread.Number).Order().SequenceEqual(Enumerable.Range(0, sampleCount));
    }

    internal string CoreKind(byte efficiencyClass)
    {
        var classes = Cores.Select(core => core.EfficiencyClass).Distinct().Order().ToArray();
        return classes.Length switch
        {
            0 or 1 => "",
            2 when efficiencyClass == classes[0] => "Efficiency",
            2 => "Performance",
            _ => $"Class {efficiencyClass}",
        };
    }
}

internal static class TaskManagerCpuTopology
{
    const int AllRelationships = 0xffff;
    const int ProcessorCore = 0, ProcessorPackage = 3;
    const int HeaderBytes = 8, CoreRelationshipBytes = 24;
    static readonly Lazy<TaskCpuTopology> cached = new(ReadTopology);

    internal static TaskCpuTopology Current => cached.Value;

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetLogicalProcessorInformationEx(int relationship, byte[]? buffer, ref uint length);

    static TaskCpuTopology ReadTopology()
    {
        uint length = 0;
        GetLogicalProcessorInformationEx(AllRelationships, null, ref length);
        for (var attempt = 0; attempt < 2 && length is > 0 and <= 1024 * 1024; attempt++)
        {
            var buffer = new byte[length];
            if (GetLogicalProcessorInformationEx(AllRelationships, buffer, ref length) && length <= buffer.Length)
                return Parse(buffer, (int)length, IntPtr.Size);
            // The count may grow between querying the required length and reading the buffer.
            if (length <= buffer.Length) break;
        }
        return TaskCpuTopology.Unavailable;
    }

    internal static TaskCpuTopology Parse(byte[] buffer, int length, int affinityBytes)
    {
        if (length < HeaderBytes || length > buffer.Length || affinityBytes is not (4 or 8)) return TaskCpuTopology.Unavailable;
        var coreEntries = new List<(byte Efficiency, TaskCpuThread[] Threads)>();
        var sockets = 0;
        var data = buffer.AsSpan(0, length);
        var affinityRecordBytes = affinityBytes + 8;
        while (!data.IsEmpty)
        {
            if (data.Length < HeaderBytes) return TaskCpuTopology.Unavailable;
            var relation = BinaryPrimitives.ReadInt32LittleEndian(data);
            var size = BinaryPrimitives.ReadInt32LittleEndian(data[4..]);
            if (size < HeaderBytes || size > data.Length) return TaskCpuTopology.Unavailable;
            if (relation is ProcessorCore or ProcessorPackage)
            {
                var record = data.Slice(HeaderBytes, size - HeaderBytes);
                if (record.Length < CoreRelationshipBytes) return TaskCpuTopology.Unavailable;
                var count = BinaryPrimitives.ReadUInt16LittleEndian(record[22..]);
                if (count == 0 || record.Length - CoreRelationshipBytes < count * affinityRecordBytes) return TaskCpuTopology.Unavailable;
                if (relation == ProcessorPackage) sockets++;
                else
                {
                    var threads = new List<TaskCpuThread>();
                    for (var index = 0; index < count; index++)
                    {
                        var affinity = record[(CoreRelationshipBytes + index * affinityRecordBytes)..];
                        ulong mask = affinityBytes == 8 ? BinaryPrimitives.ReadUInt64LittleEndian(affinity) : BinaryPrimitives.ReadUInt32LittleEndian(affinity);
                        var group = BinaryPrimitives.ReadUInt16LittleEndian(affinity[affinityBytes..]);
                        while (mask != 0)
                        {
                            threads.Add(new TaskCpuThread(group, BitOperations.TrailingZeroCount(mask)));
                            mask &= mask - 1;
                        }
                    }
                    if (threads.Count != 0) coreEntries.Add((record[1], threads.OrderBy(thread => thread.Group).ThenBy(thread => thread.Number).ToArray()));
                }
            }
            data = data[size..];
        }
        var cores = coreEntries.OrderBy(entry => entry.Threads[0].Group).ThenBy(entry => entry.Threads[0].Number)
            .Select((entry, index) => new TaskCpuCore(index, entry.Efficiency, entry.Threads)).ToArray();
        return cores.Length == 0 ? TaskCpuTopology.Unavailable : new(cores, sockets);
    }
}
