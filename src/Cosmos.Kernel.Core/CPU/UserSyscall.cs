// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Runtime.CompilerServices;
using Cosmos.Kernel.Core.Scheduler;

namespace Cosmos.Kernel.Core.CPU;

internal static unsafe class UserSyscall
{
    internal delegate long Handler(SchedulerThread thread, ulong number, ulong arg0, ulong arg1,
        ulong arg2, ulong arg3, ulong arg4, ulong arg5);

    internal static Handler? Dispatch;

    internal static bool TryDispatch(ref IRQContext frame)
    {
#if ARCH_ARM64
        // AArch64 SVC #0 from EL0. Keep all other synchronous exceptions
        // on the regular fault path, including an SVC taken from EL1.
        if (!frame.FromUser || frame.interrupt != 0 || frame.cpu_flags != 0x56000000)
#else
        // Synthetic vector produced only by the LSTAR entry stub.
        if (!frame.FromUser || frame.interrupt != 256)
#endif
        {
            return false;
        }

        SchedulerThread? thread = SchedulerManager.CurrentCpuState?.CurrentThread;
        if (thread?.Process is not { } process)
        {
            Panic.Halt("System call without a scheduled user thread");
            return true;
        }

        nuint context = (nuint)Unsafe.AsPointer(ref frame) - ThreadContext.IrqContextOffset;
#if ARCH_ARM64
        ulong pc = frame.elr;
        ulong sp = frame.sp;
#else
        ulong pc = frame.rip;
        ulong sp = frame.rsp;
        // Preserve user-writable flags and force IF and the reserved bit 1.
        frame.rflags = (frame.rflags & 0x240dd5) | 0x202;
#endif
        if (pc >= process.AddressSpace.UserLimit || sp >= process.AddressSpace.UserLimit)
        {
            UserThread.TerminateFromFault(new(frame.interrupt, 0, pc, sp), context);
            return true;
        }

        thread.InSyscall = true;
        InternalCpu.EnableInterrupts();
        long result;
        try
        {
            Handler? handler = Dispatch;
#if ARCH_ARM64
            result = handler?.Invoke(thread, frame.x8, frame.x0, frame.x1, frame.x2,
                frame.x3, frame.x4, frame.x5) ?? -38; // ENOSYS
#else
            result = handler?.Invoke(thread, frame.rax, frame.rdi, frame.rsi, frame.rdx,
                frame.r10, frame.r8, frame.r9) ?? -38; // ENOSYS
#endif
        }
        finally
        {
            InternalCpu.DisableInterrupts();
            thread.InSyscall = false;
        }

        // Finish unwinding the handler before removing the running thread.
        // The assembly epilogue switches off this stack without returning to EL0.
        if (thread.PendingUserExit is int status)
        {
            UserThread.ExitCurrent(status, context);
            return true;
        }

#if ARCH_ARM64
        frame.x0 = unchecked((ulong)result);
#else
        frame.rax = unchecked((ulong)result);
#endif
        return true;
    }
}
