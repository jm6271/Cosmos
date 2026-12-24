// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.Core.Bridge;
using Cosmos.Kernel.Core.CPU;
using Cosmos.Kernel.Core.Memory;

namespace Cosmos.Kernel.Core.Scheduler;

internal readonly record struct UserFault(ulong Reason, ulong Syndrome, ulong Instruction, ulong Address);

/// <summary>Builds native thread contexts and reaps exited user threads.</summary>
internal static unsafe class UserThread
{
    internal const int FaultExitStatus = -1;
    internal const int KilledExitStatus = -2;

    private static SchedulerThread? s_reapHead;
    private static SchedulerThread? s_reapTail;

    // The caller masks interrupts from validation through registration.
    internal static bool TryInitialize(SchedulerThread thread, UserProcess process,
        VirtualAddress entry, VirtualAddress userStackBase, VirtualAddress userStackPointer, ulong argument)
    {
        if (!SchedulerManager.IsRunning || SchedulerManager.CpuCount != 1 ||
            !SchedulerManager.HasThreadSlot || (userStackPointer.Value & 15) != 0 || !IsEntryAligned(entry.Value))
        {
            return false;
        }

        uint size = (uint)SchedulerThread.DefaultStackSize;
        void* stack = PageAllocator.AllocPages(PageType.Unmanaged, size / PageAllocator.PageSize, zero: false);
        if (stack is null)
        {
            return false;
        }

        if (!process.AddressSpace.TryAttachThread(entry, userStackBase, userStackPointer, out VirtualAddress userStackEnd))
        {
            PageAllocator.Free(stack);
            return false;
        }

        thread.Id = SchedulerManager.AllocateThreadId();
        thread.CpuId = SchedulerManager.CurrentCpuState!.CpuId;
        thread.State = SchedulerThreadState.Created;
        thread.Process = process;
        thread.UserStackBase = userStackBase;
        thread.UserStackEnd = userStackEnd;
        thread.StackBase = (nuint)stack;
        thread.StackSize = size;
        thread.InstructionPointer = (nuint)entry.Value;
        // ARM64 eret unwinds the saved frame to the top of SP_EL1. x64
        // iretq loads the user RSP and the TSS keeps the kernel stack top.
        thread.StackPointer = thread.StackBase + size - ThreadContext.Size;
        thread.GetContext()->InitializeUser((nuint)entry.Value, (nuint)userStackPointer.Value, (nuint)argument);
        return true;
    }

    internal static bool IsEntryAligned(ulong entry)
    {
#if ARCH_ARM64
        return (entry & 3) == 0;
#else
        return true;
#endif
    }

    internal static void EnqueueForReaping(SchedulerThread thread)
    {
        if (s_reapTail is { } tail)
        {
            tail.NextReapThread = thread;
        }
        else
        {
            s_reapHead = thread;
        }

        s_reapTail = thread;
    }

    // Runs at the start of a later timer interrupt, before any switch is staged.
    // The current CPU is still using the interrupted thread's kernel stack here.
    internal static void ReapExitedThread(SchedulerThread current)
    {
        if (s_reapHead is not { } thread || thread == current)
        {
            return;
        }

        s_reapHead = thread.NextReapThread;
        if (s_reapHead is null)
        {
            s_reapTail = null;
        }

        thread.NextReapThread = null;
        UserProcess process = thread.Process!;
        process.AddressSpace.ReleaseThreadStack(thread.UserStackBase);
        PageAllocator.Free((void*)thread.StackBase);
        thread.StackBase = thread.StackSize = thread.StackPointer = 0;
        process.OnThreadReaped();
    }

    internal static void TerminateFromFault(UserFault fault, nuint savedContext)
    {
        ExitCurrent(FaultExitStatus, savedContext, fault);
    }

    /// <summary>Exits the current user thread from an exception frame and stages a switch away.</summary>
    internal static void ExitCurrent(int status, nuint savedContext, UserFault fault = default)
    {
        PerCpuState? cpu = SchedulerManager.CurrentCpuState;
        if (cpu?.CurrentThread is not { Process: not null } thread)
        {
            Panic.Halt("User exit without a scheduled user thread");
            return;
        }

        thread.Fault = fault;
        SchedulerManager.ExitThread(cpu.CpuId, thread, status);
        SchedulerManager.ScheduleFromInterrupt(cpu.CpuId, savedContext);
        if (ContextSwitchNative.GetContextSwitchSp() == 0)
        {
            Panic.Halt("Could not switch away from the exiting user thread");
        }
    }
}
