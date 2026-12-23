// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Diagnostics.CodeAnalysis;
using Cosmos.Kernel.Core.Bridge;
using Cosmos.Kernel.Core.CPU;
using Cosmos.Kernel.Core.Memory;

namespace Cosmos.Kernel.Core.Scheduler;

internal readonly record struct UserFault(ulong Reason, ulong Syndrome, ulong Instruction, ulong Address);

/// <summary>Starts a native thread in a caller-supplied address space.</summary>
internal static unsafe class UserThread
{
    internal static bool TryStart(UserAddressSpace space, VirtualAddress entry, VirtualAddress stackTop,
        [NotNullWhen(true)] out SchedulerThread? thread)
    {
        thread = null;
        if (!SchedulerManager.IsRunning || SchedulerManager.CpuCount != 1 || (stackTop.Value & 15) != 0)
        {
            return false;
        }

#if ARCH_ARM64
        if ((entry.Value & 3) != 0)
        {
            return false;
        }
#endif

        var started = new SchedulerThread();
        using var interrupts = InternalCpu.DisableInterruptsScope();
        if (!SchedulerManager.HasThreadSlot || !space.TryAttachThread(entry, stackTop))
        {
            return false;
        }

        uint size = (uint)SchedulerThread.DefaultStackSize;
        void* stack = PageAllocator.AllocPages(PageType.Unmanaged, size / PageAllocator.PageSize, zero: false);
        if (stack is null)
        {
            space.DetachThread();
            return false;
        }

        started.Id = SchedulerManager.AllocateThreadId();
        started.CpuId = SchedulerManager.CurrentCpuState!.CpuId;
        started.State = SchedulerThreadState.Created;
        started.UserSpace = space;
        started.StackBase = (nuint)stack;
        started.StackSize = size;
        started.InstructionPointer = (nuint)entry.Value;
        // ARM64 eret unwinds the saved frame to the top of SP_EL1. x64
        // iretq loads the user RSP and the TSS keeps the kernel stack top.
        started.StackPointer = started.StackBase + size - ThreadContext.Size;
        started.GetContext()->InitializeUser((nuint)entry.Value, (nuint)stackTop.Value);
        SchedulerManager.CreateThread(started.CpuId, started);
        SchedulerManager.ReadyThread(started.CpuId, started);
        thread = started;
        return true;
    }

    /// <summary>Releases the kernel stack after the faulting thread has switched away.</summary>
    internal static bool TryReap(SchedulerThread thread)
    {
        using var interrupts = InternalCpu.DisableInterruptsScope();
        if (thread.UserSpace is not { } space || thread.State != SchedulerThreadState.Dead ||
            SchedulerManager.CurrentCpuState?.CurrentThread == thread)
        {
            return false;
        }

        PageAllocator.Free((void*)thread.StackBase);
        thread.StackBase = thread.StackSize = thread.StackPointer = 0;
        thread.UserSpace = null;
        space.DetachThread();
        return true;
    }

    internal static void TerminateFromFault(UserFault fault, nuint savedContext)
    {
        PerCpuState? cpu = SchedulerManager.CurrentCpuState;
        if (cpu?.CurrentThread is not { UserSpace: not null } thread)
        {
            Panic.Halt("User exception without a scheduled user thread");
            return;
        }

        thread.Fault = fault;
        SchedulerManager.ExitThread(cpu.CpuId, thread);
        SchedulerManager.ScheduleFromInterrupt(cpu.CpuId, savedContext);
        if (ContextSwitchNative.GetContextSwitchSp() == 0)
        {
            Panic.Halt("Could not switch away from the faulting user thread");
        }
    }
}
