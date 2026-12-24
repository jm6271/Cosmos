// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Runtime.CompilerServices;
using Cosmos.Kernel.Core.CPU;
using Cosmos.Kernel.Core.Memory;
using Cosmos.Kernel.Core.Scheduler;

namespace Cosmos.Kernel.SystemCall;

[Flags]
public enum UserProtection : ulong
{
    Read = 1,
    Write = 2,
    Execute = 4,
}

/// <summary>Checked operations on the calling thread and its process. Valid for the duration of a handler.</summary>
public readonly ref struct SyscallContext
{
    private readonly SchedulerThread _thread;
    private UserProcess Process => _thread.Process!;
    private UserAddressSpace Space => Process.AddressSpace;

    internal SyscallContext(SchedulerThread thread) => _thread = thread;

    public uint ProcessId => Process.Id;
    public uint ThreadId => _thread.Id;
    public bool IsExitRequested
    {
        // Exit can be requested by a sibling while this thread is preempted.
        [MethodImpl(MethodImplOptions.NoInlining)]
        get => _thread.PendingUserExit.HasValue;
    }

    public UserMemory<T> GetMemory<T>(ulong address, int length) where T : unmanaged
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        return new(Space, address, length);
    }

    public UserPointer<T> GetPointer<T>(ulong address) where T : unmanaged => new(Space, address);

    /// <summary>Requests process exit. The syscall epilogue switches away after the handler returns.</summary>
    public void ExitProcess(int status) => Process.RequestExitFromSyscall(status);

    /// <summary>Requests this thread's exit when the handler returns.</summary>
    public void ExitThread(int status) => SchedulerManager.ExitThread(_thread.CpuId, _thread, status);

    public void Yield() => SchedulerManager.YieldThread(_thread.CpuId);

    public void Sleep(uint milliseconds)
    {
        if (milliseconds == 0)
        {
            Yield();
            return;
        }

        using (InternalCpu.DisableInterruptsScope())
        {
            if (IsExitRequested)
            {
                return;
            }

            _thread.InSyscallSleep = true;
            SchedulerManager.MarkSleeping(_thread.CpuId, _thread, milliseconds);
        }

        SchedulerManager.Park(_thread);
        _thread.InSyscallSleep = false;
    }

    public long MapAnonymous(ulong length, UserProtection protection)
    {
        if (!TryGetPageCount(length, out ulong pages) || protection is not (UserProtection.Read or
            (UserProtection.Read | UserProtection.Write) or (UserProtection.Read | UserProtection.Execute)))
        {
            return SyscallError.InvalidArgument;
        }

        PageFlags flags = PageFlags.None;
        if ((protection & UserProtection.Write) != 0)
        {
            flags |= PageFlags.Writable;
        }

        if ((protection & UserProtection.Execute) != 0)
        {
            flags |= PageFlags.Executable;
        }

        return TryMap(pages, flags, syscallMapping: true, out VirtualAddress address)
            ? (long)address.Value : SyscallError.OutOfMemory;
    }

    public long Unmap(ulong address, ulong length) =>
        TryGetPageCount(length, out ulong pages) && Space.UnmapSyscallMemory(VirtualAddress.From(address), pages)
            ? 0 : SyscallError.InvalidArgument;

    /// <summary>Starts a native thread with a new guarded stack and the argument in the first ABI register.</summary>
    public long StartThread(ulong entry, ulong argument, ulong stackLength)
    {
        if (!TryGetPageCount(stackLength, out ulong pages) ||
            !Space.Query(VirtualAddress.From(entry), out UserPageMapping code) ||
            (code.Flags & PageFlags.Executable) == 0 || !UserThread.IsEntryAligned(entry))
        {
            return SyscallError.InvalidArgument;
        }

        if (!TryMap(pages, PageFlags.Writable, syscallMapping: false, out VirtualAddress stack))
        {
            return SyscallError.OutOfMemory;
        }

        var top = VirtualAddress.From(stack.Value + pages * Pager.PageSize);
        if (Process.TryStartThread(VirtualAddress.From(entry), stack, top, out SchedulerThread? started, argument))
        {
            return started.Id;
        }

        Space.Unmap(stack, pages);
        Space.Release(stack);
        return SyscallError.TryAgain;
    }

    internal T? GetOrCreateResources<T>(Func<T> create) where T : class, IDisposable
    {
        if (Process.SyscallResources is T existing)
        {
            return existing;
        }

        if (!UserProcessCleanup.EnsureStarted())
        {
            return null;
        }

        using var interrupts = InternalCpu.DisableInterruptsScope();
        Process.SyscallResources ??= create();
        return (T)Process.SyscallResources;
    }

    private bool TryGetPageCount(ulong length, out ulong pages)
    {
        pages = 0;
        if (length == 0 || length >= Space.UserLimit)
        {
            return false;
        }

        pages = (length - 1) / Pager.PageSize + 1;
        return true;
    }

    private bool TryMap(ulong pages, PageFlags flags, bool syscallMapping, out VirtualAddress address)
    {
        if (!Space.Reserve(pages, out address, syscallMapping: syscallMapping))
        {
            return false;
        }

        if (Space.MapAnonymous(address, pages, flags))
        {
            return true;
        }

        Space.Release(address);
        return false;
    }
}
