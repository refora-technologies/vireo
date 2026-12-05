using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Vireo.Services;

/// <summary>
/// What a stuck thread is waiting for, as Windows itself sees it (Wait Chain Traversal): for instance a message sent to a
/// window of the page engine (msedgewebview2), whose thread is busy. Used by the watchdog when the window stops answering, so
/// the problem log says what held it. Programs other than Vireo and its page engine are never named, only "another program".
/// </summary>
public static class WaitChain
{
    private const int WctOutOfProcFlags = 0x1 | 0x2 | 0x4; // across processes, COM, critical sections
    private const int MaxNodes = 16;

    [StructLayout(LayoutKind.Explicit, Size = 280)]
    private struct Node
    {
        [FieldOffset(0)] public int ObjectType;
        [FieldOffset(4)] public int ObjectStatus;
        [FieldOffset(8)] public int ProcessId; // for a thread node
        [FieldOffset(12)] public int ThreadId;
        [FieldOffset(16)] public int WaitTime;
        [FieldOffset(20)] public int ContextSwitches;
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern IntPtr OpenThreadWaitChainSession(int flags, IntPtr callback);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetThreadWaitChain(IntPtr session, IntPtr context, int flags, int threadId, ref int nodeCount, [In, Out] Node[] nodes, out bool isCycle);

    [DllImport("advapi32.dll")]
    private static extern void CloseThreadWaitChainSession(IntPtr session);

    [DllImport("kernel32.dll")]
    public static extern int GetCurrentThreadId();

    private static string Kind(int type) => type switch
    {
        1 => "a lock", 2 => "a message to a window", 3 => "a mutex", 4 => "a local call (ALPC)", 5 => "a COM call",
        6 => "a thread", 7 => "a process", 9 => "a COM start", 10 => "something unknown", 11 => "network", 12 => "a file share",
        _ => "something",
    };

    private static string Status(int status) => status switch
    {
        1 => "no access", 2 => "running", 3 => "blocked", 4 => "pid only", 5 => "pid only (rpc)", 6 => "owned", 7 => "not owned",
        8 => "abandoned", 9 => "unknown", 10 => "error", _ => "?",
    };

    private static string Who(int pid)
    {
        if (pid == Environment.ProcessId) return "Vireo";
        try
        {
            using var p = Process.GetProcessById(pid);
            var name = p.ProcessName;
            return name.Equals("msedgewebview2", StringComparison.OrdinalIgnoreCase) ? "the page engine (msedgewebview2)" : "another program";
        }
        catch { return "a process that has gone"; }
    }

    /// <summary>The chain from the thread to what it waits for, in a line; empty when Windows cannot tell (or nothing waits).</summary>
    public static string Describe(int threadId)
    {
        var session = OpenThreadWaitChainSession(0, IntPtr.Zero); // synchronous
        if (session == IntPtr.Zero) return "";
        try
        {
            var nodes = new Node[MaxNodes];
            var count = MaxNodes;
            if (!GetThreadWaitChain(session, IntPtr.Zero, WctOutOfProcFlags, threadId, ref count, nodes, out var cycle)) return "";
            var parts = new List<string>();
            for (var i = 0; i < Math.Min(count, MaxNodes); i++)
            {
                var n = nodes[i];
                parts.Add(n.ObjectType == 8 // a thread
                    ? $"thread {n.ThreadId} of {Who(n.ProcessId)} ({Status(n.ObjectStatus)})"
                    : $"{Kind(n.ObjectType)} ({Status(n.ObjectStatus)})");
            }
            return string.Join(" -> ", parts) + (cycle ? " (a deadlock: the chain comes back to itself)" : "");
        }
        catch { return ""; }
        finally { CloseThreadWaitChainSession(session); }
    }
}
