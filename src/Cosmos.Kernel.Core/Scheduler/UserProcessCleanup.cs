// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.Core.CPU;

namespace Cosmos.Kernel.Core.Scheduler;

/// <summary>Closes process-owned resources in thread context after the timer reaper releases the address space.</summary>
internal static class UserProcessCleanup
{
    private static readonly Mutex s_startLock = new();
    private static readonly InterruptEvent s_work = new();
    private static bool s_started;
    private static UserProcess? s_head;
    private static UserProcess? s_tail;

    internal static bool EnsureStarted()
    {
        s_startLock.Acquire();
        try
        {
            return s_started || (s_started = KernelThread.TryStart(Run));
        }
        finally
        {
            s_startLock.Release();
        }
    }

    // Called from the timer reaper on the single scheduler CPU.
    internal static void Enqueue(UserProcess process)
    {
        if (s_tail is { } tail)
        {
            tail.NextCleanup = process;
        }
        else
        {
            s_head = process;
        }

        s_tail = process;
        s_work.Signal();
    }

    private static void Run()
    {
        while (true)
        {
            s_work.Wait();
            UserProcess process;
            using (InternalCpu.DisableInterruptsScope())
            {
                process = s_head!;
                s_head = process.NextCleanup;
                if (s_head is null)
                {
                    s_tail = null;
                }

                process.NextCleanup = null;
            }

            process.DisposeResourcesAndPublishExit();
        }
    }
}
