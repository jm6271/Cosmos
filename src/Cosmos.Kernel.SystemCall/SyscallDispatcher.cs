// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.Core.CPU;
using Cosmos.Kernel.Core.Scheduler;

namespace Cosmos.Kernel.SystemCall;

/// <summary>Raw 64-bit register arguments in syscall ABI order.</summary>
public readonly record struct SyscallArguments(ulong Arg0, ulong Arg1, ulong Arg2, ulong Arg3, ulong Arg4, ulong Arg5);

public delegate long SyscallHandler(SyscallContext context, SyscallArguments arguments);

/// <summary>The kernel's shared syscall table. Registration is explicit and numbers are unique.</summary>
public static class SyscallDispatcher
{
    private static readonly Dictionary<ulong, SyscallHandler> s_handlers = new();

    /// <summary>Registers a kernel-defined syscall in the extension range.</summary>
    public static void Register(ulong number, SyscallHandler handler)
    {
        RegisterExtensions([(number, handler)]);
    }

    /// <summary>Registers a batch of kernel-defined syscalls in the extension range.</summary>
    public static void RegisterExtensions(ReadOnlySpan<(ulong Number, SyscallHandler Handler)> registrations)
    {
        foreach (var (number, _) in registrations)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(number, SyscallNumbers.FirstExtension);
        }

        RegisterBatch(registrations);
    }

    internal static void RegisterBatch(ReadOnlySpan<(ulong Number, SyscallHandler Handler)> registrations)
    {
        using var interrupts = InternalCpu.DisableInterruptsScope();
        for (int i = 0; i < registrations.Length; i++)
        {
            var (number, handler) = registrations[i];
            ArgumentNullException.ThrowIfNull(handler);
            if (s_handlers.ContainsKey(number))
            {
                throw new InvalidOperationException($"System call {number} is already registered");
            }

            foreach (var (other, _) in registrations[..i])
            {
                if (number == other)
                {
                    throw new InvalidOperationException($"System call {number} is already registered");
                }
            }
        }

        s_handlers.EnsureCapacity(checked(s_handlers.Count + registrations.Length));
        foreach (var (number, handler) in registrations)
        {
            s_handlers.Add(number, handler);
        }

        UserSyscall.Dispatch = Dispatch;
    }

    private static long Dispatch(SchedulerThread thread, ulong number, ulong arg0, ulong arg1,
        ulong arg2, ulong arg3, ulong arg4, ulong arg5)
    {
        SyscallHandler? handler;
        using (InternalCpu.DisableInterruptsScope())
        {
            s_handlers.TryGetValue(number, out handler);
        }

        return handler is null ? SyscallError.NotImplemented :
            handler(new SyscallContext(thread), new(arg0, arg1, arg2, arg3, arg4, arg5));
    }
}
