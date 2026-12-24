// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using Cosmos.Kernel.Core.CPU;
using Cosmos.Kernel.Core.Memory;

namespace Cosmos.Kernel.Core.Scheduler;

internal enum UserProcessState
{
    Created,
    Running,
    Exiting,
    Exited,
}

/// <summary>Owns an isolated address space and the native threads that execute in it.</summary>
internal sealed class UserProcess
{
    private static uint s_nextId;

    // Process membership and transitions run with interrupts masked on the single scheduler CPU.
    private volatile UserProcessState _state;
    private SchedulerThread? _threads;
    private int _unreapedThreads;
    private int _exitStatus;

    private UserProcess(UserAddressSpace addressSpace)
    {
        Id = Interlocked.Increment(ref s_nextId);
        AddressSpace = addressSpace;
    }

    internal uint Id { get; }
    internal UserAddressSpace AddressSpace { get; }
    internal UserProcessState State => _state;
    internal int? ExitStatus => _state == UserProcessState.Exited ? _exitStatus : null;

    // Reserved for the syscall layer's per-process handles.
    internal object? HandleTable { get; set; }

    internal static UserProcess? Create()
    {
        UserAddressSpace? space = Pager.CreateIsolated();
        return space is null ? null : new UserProcess(space);
    }

    /// <summary>
    /// Starts a thread and transfers its dedicated writable stack reservation to the scheduler.
    /// The caller retains the reservation if startup fails.
    /// </summary>
    internal bool TryStartThread(VirtualAddress entry, VirtualAddress stackBase, VirtualAddress stackPointer,
        [NotNullWhen(true)] out SchedulerThread? thread)
    {
        var started = new SchedulerThread();
        using var interrupts = InternalCpu.DisableInterruptsScope();
        thread = null;
        if (_state is UserProcessState.Exiting or UserProcessState.Exited ||
            !UserThread.TryInitialize(started, this, entry, stackBase, stackPointer))
        {
            return false;
        }

        started.NextProcessThread = _threads;
        _threads = started;
        _unreapedThreads++;
        _state = UserProcessState.Running;
        SchedulerManager.CreateThread(started.CpuId, started);
        SchedulerManager.ReadyThread(started.CpuId, started);
        thread = started;
        return true;
    }

    /// <summary>Terminates this process from a thread outside it.</summary>
    internal bool TryExit(int status)
    {
        using var interrupts = InternalCpu.DisableInterruptsScope();
        if (_state is UserProcessState.Exiting or UserProcessState.Exited ||
            SchedulerManager.CurrentCpuState?.CurrentThread?.Process == this)
        {
            return false;
        }

        if (_state == UserProcessState.Created)
        {
            if (!AddressSpace.Destroy())
            {
                return false;
            }

            PublishExit(status);
            return true;
        }

        _exitStatus = status;
        _state = UserProcessState.Exiting;
        while (_threads is { } thread)
        {
            SchedulerManager.ExitThread(thread.CpuId, thread, status);
        }

        return true;
    }

    /// <summary>Waits up to the given number of milliseconds for exit and resource reclamation.</summary>
    internal bool WaitForExit(uint timeoutMilliseconds, out int status)
    {
        // Poll the clock so the wait stays bounded even if scheduler ticks stop.
        long start = Stopwatch.GetTimestamp();
        do
        {
            if (ExitStatus is int result)
            {
                status = result;
                return true;
            }
        } while (Stopwatch.GetElapsedTime(start).TotalMilliseconds < timeoutMilliseconds);

        status = 0;
        return false;
    }

    // Called by ExitThread before the scheduler can select another thread.
    internal void OnThreadExit(SchedulerThread thread, int status)
    {
        ref SchedulerThread? link = ref _threads;
        while (link is not null && link != thread)
        {
            link = ref link.NextProcessThread;
        }

        if (link is null)
        {
            Panic.Halt("Exiting user thread is missing from its process");
            return;
        }

        link = thread.NextProcessThread;
        thread.NextProcessThread = null;
        if (_threads is null && _state == UserProcessState.Running)
        {
            _exitStatus = status;
            _state = UserProcessState.Exiting;
        }
    }

    internal void OnThreadReaped()
    {
        if (--_unreapedThreads == 0)
        {
            if (!AddressSpace.Destroy())
            {
                Panic.Halt("Could not destroy the exited process's address space");
                return;
            }

            PublishExit(_exitStatus);
        }
    }

    private void PublishExit(int status)
    {
        HandleTable = null;
        _exitStatus = status;
        _state = UserProcessState.Exited;
    }
}
