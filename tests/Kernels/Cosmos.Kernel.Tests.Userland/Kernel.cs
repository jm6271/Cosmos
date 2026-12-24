// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Cosmos.Kernel.Core.CPU;
using Cosmos.Kernel.Core.Memory;
using Cosmos.Kernel.Core.Memory.GarbageCollector;
using Cosmos.Kernel.Core.Scheduler;
using Cosmos.Kernel.SystemCall.Common;
using Cosmos.Kernel.SystemCall.Generated;
using Cosmos.TestRunner.Framework;
using TR = Cosmos.TestRunner.Framework.TestRunner;

namespace Cosmos.Kernel.Tests.Userland;

public sealed unsafe partial class Kernel : Cosmos.Kernel.System.Kernel
{
    private const byte Running = 42;
    private const byte StopSpinning = 43;
    private const ulong CounterPage = 0x40000;
    private const int CounterStackOffset = 16;
    private const int CounterStopOffset = 4;

    [LibraryImport("*", EntryPoint = "_test_user_access_labels")]
    [SuppressGCTransition]
    private static partial void AccessLabels(ulong* instruction, ulong* resume);

    [LibraryImport("*", EntryPoint = "_test_user_access_read")]
    [SuppressGCTransition]
    private static partial int ReadUserByte(ulong address);

#if ARCH_ARM64
    private const int StackMarkerOffset = 16;
    private const int LoopFaultOffset = 24;
    private const int WriteFaultOffset = 4;
    private const ulong InvalidOpcode = 0;
    private const ulong ProhibitedWrite = 0x24;
    private static ReadOnlySpan<byte> InvalidInstruction => [0, 0, 0, 0]; // udf #0
    private static ReadOnlySpan<byte> PrivilegedInstruction =>
        [0x00, 0x10, 0x38, 0xd5, 0, 0, 0, 0]; // mrs x0, sctlr_el1; udf #0
    private static ReadOnlySpan<byte> WriteCode =>
        [0x00, 0x00, 0x00, 0x10, 0x1f, 0x00, 0x00, 0x39, 0, 0, 0, 0]; // adr x0, .; strb wzr, [x0]; udf #0
    private static ReadOnlySpan<byte> Spin =>
        [0xff, 0x43, 0x00, 0xd1,  // sub sp, sp, #16
         0x40, 0x05, 0x80, 0x52,  // mov w0, #42
         0xe0, 0x03, 0x00, 0x39,  // strb w0, [sp]
         0xe1, 0x03, 0x40, 0x39,  // loop: ldrb w1, [sp]
         0x3f, 0xac, 0x00, 0x71,  // cmp w1, #43
         0xc1, 0xff, 0xff, 0x54,  // b.ne loop
         0, 0, 0, 0];             // udf #0
    private static ReadOnlySpan<byte> Count =>
        [0xe0, 0x03, 0x40, 0xb9,  // ldr w0, [sp]
         0x81, 0x00, 0xa0, 0xd2,  // mov x1, #0x40000
         0x00, 0x00, 0x01, 0x8b,  // add x0, x0, x1
         0x02, 0x00, 0x40, 0xb9,  // loop: ldr w2, [x0]
         0x42, 0x04, 0x00, 0x11,  // add w2, w2, #1
         0x02, 0x00, 0x00, 0xb9,  // str w2, [x0]
         0xe2, 0x13, 0x40, 0x39,  // ldrb w2, [sp, #4]
         0x82, 0xff, 0xff, 0x34,  // cbz w2, loop
         0, 0, 0, 0];             // udf #0
#else
    private const int StackMarkerOffset = 8;
    private const int LoopFaultOffset = 8;
    private const int WriteFaultOffset = 0;
    private const ulong InvalidOpcode = 6;
    private const ulong ProhibitedWrite = 14;
    private static ReadOnlySpan<byte> InvalidInstruction => [0x0f, 0x0b]; // ud2
    private static ReadOnlySpan<byte> PrivilegedInstruction => [0xfa, 0x0f, 0x0b]; // cli; ud2
    private static ReadOnlySpan<byte> WriteCode =>
        [0x88, 0x05, 0xfa, 0xff, 0xff, 0xff, 0x0f, 0x0b]; // mov [rip - 6], al; ud2
    private static ReadOnlySpan<byte> Spin =>
        [0x6a, 0x2a,              // push 42
         0x80, 0x3c, 0x24, 0x2b,  // loop: cmp byte ptr [rsp], 43
         0x75, 0xfa,              // jne loop
         0x0f, 0x0b];             // ud2
    private static ReadOnlySpan<byte> Count =>
        [0x8b, 0x04, 0x24,              // mov eax, [rsp]
         0x05, 0x00, 0x00, 0x04, 0x00,  // add eax, 0x40000
         0xff, 0x00,                    // loop: inc dword ptr [rax]
         0x80, 0x7c, 0x24, 0x04, 0x00,  // cmp byte ptr [rsp + 4], 0
         0x74, 0xf7,                    // je loop
         0x0f, 0x0b];                   // ud2
#endif

    protected override void BeforeRun()
    {
        TR.Start("User-mode threads, processes, syscalls and ELF loading", expectedTests: 19);
        TR.Run("UserThread_TimerPreemptsAndResumes", TestPreemption);
        TR.Run("UserThread_InvalidInstructionTerminates", () => CheckFault(InvalidInstruction, InvalidOpcode));
        TR.Run("UserThread_PrivilegedInstructionTerminates", TestPrivilegedInstruction);
        TR.Run("UserThread_WriteToExecutablePageTerminates", TestWriteCode);
        TR.Run("KernelUserAccess_RecoversFromUnmappedRead", TestUserAccessFixup);
        TR.Run("UserProcess_ThreadsShareSpaceAndReapIndividually", TestSharedProcess);
        TR.Run("UserProcess_IsolationSurvivesCollection", TestIsolationAndCollection);
        TR.Run("UserProcess_KillsThreadsAndReclaimsSpace", TestProcessExit);
        Syscalls.Register();
        TR.Run("Syscall_KernelDefined_Dispatches", TestGeneratedSyscall);
        TR.Run("Syscalls_CustomKernelAndRegisterPreservation", TestCustomSyscalls);
        TR.Run("Syscalls_MappingChangeDuringPreemptibleCopy", TestSyscallMappingChange);
        CommonSyscalls.Register();
        TR.Run("Syscalls_ConsoleAndDescriptorErrors", TestConsoleSyscalls);
        TR.Run("Syscalls_AnonymousMappings", TestMappingSyscalls);
        TR.Run("Syscalls_ThreadCreationAndExit", TestThreadSyscalls);
        TR.Run("Syscalls_VfsIoAndExitCleanup", TestVfsSyscalls);
        TR.Run("Elf_LoadsAndStarts", TestElfLoad);
        TR.Run("Elf_WrongMachineAndUnknownMagic_Rejected", TestElfRejection);
        TR.Run("Elf_FailedLaunchReclaimsPages", TestElfRollback);
        TR.Run("Userland_RunsProgramsFromFatDiskAndReapsThem", TestFileBackedPrograms);
        TR.Finish();
    }

    protected override void Run() => Stop();
    protected override void AfterRun() => TR.Complete();

    private static void TestPreemption()
    {
        using var stub = new Stub(Spin);
        uint tick = SchedulerManager.TickCount;
        stub.Start();
        ref byte marker = ref *(stub.StackEnd - StackMarkerOffset);
        long deadline = Stopwatch.GetTimestamp() + 5 * Stopwatch.Frequency;
        while (Volatile.Read(ref marker) != Running && Stopwatch.GetTimestamp() < deadline)
        {
        }

        byte observed = Volatile.Read(ref marker);
        Volatile.Write(ref marker, StopSpinning);
        UserFault fault = stub.WaitForFault();
        Assert.Equal(Running, observed, "The kernel must run again while the user loop is still waiting");
        Assert.True(SchedulerManager.TickCount != tick);
        Assert.True(stub.Thread!.TotalRuntime > 0, "A timer tick must charge time to the user thread");
        Assert.Equal(InvalidOpcode, fault.Reason);
        Assert.Equal(stub.Entry.Value + LoopFaultOffset, fault.Instruction);
    }

    private static void CheckFault(ReadOnlySpan<byte> code, ulong reason)
    {
        using var stub = new Stub(code);
        stub.Start();
        UserFault fault = stub.WaitForFault();
        Assert.Equal(reason, fault.Reason);
        Assert.Equal(stub.Entry.Value, fault.Instruction);
    }

    private static void TestPrivilegedInstruction()
    {
        using var stub = new Stub(PrivilegedInstruction);
        stub.Start();
        UserFault fault = stub.WaitForFault();
#if ARCH_ARM64
        // A trapped system-register read may be reported as undefined or as a system-register trap.
        Assert.True(fault.Reason is 0 or 0x18);
#else
        Assert.Equal(13UL, fault.Reason); // #GP
#endif
        Assert.Equal(stub.Entry.Value, fault.Instruction);
    }

    private static void TestWriteCode()
    {
        using var stub = new Stub(WriteCode);
        stub.Start();
        UserFault fault = stub.WaitForFault();
        Assert.Equal(ProhibitedWrite, fault.Reason);
        Assert.Equal(stub.Entry.Value + WriteFaultOffset, fault.Instruction);
        Assert.Equal(stub.Entry.Value, fault.Address);
    }

    private static void TestUserAccessFixup()
    {
        const ulong unmapped = Pager.PageSize;
        UserAddressSpace space = Pager.CreateIsolated() ?? throw new InvalidOperationException("Could not create a user address space");
        ulong instruction, resume;
        AccessLabels(&instruction, &resume);
        int result;
        bool consumed;
        using (InternalCpu.DisableInterruptsScope())
        {
            SchedulerThread thread = SchedulerManager.CurrentCpuState!.CurrentThread!;
            Assert.True(Pager.Activate(space));
            try
            {
                thread.AccessFixup = new(instruction, unmapped, 1, resume);
                result = ReadUserByte(unmapped);
                consumed = thread.AccessFixup.Resume == 0;
            }
            finally
            {
                thread.AccessFixup = default;
                Pager.Activate(null);
                space.Destroy();
            }
        }

        Assert.Equal(-1, result);
        Assert.True(consumed);
    }

    private static void TestSharedProcess()
    {
        using var stub = new Stub(Count);
        UserAddressSpace space = stub.Process.AddressSpace;
        Assert.True(space.Reserve(1, out VirtualAddress counters, VirtualAddress.From(CounterPage)));
        Assert.True(space.MapAnonymous(counters, 1, PageFlags.Writable));
        Assert.True(space.Query(counters, out UserPageMapping counterMapping));
        uint* values = (uint*)(counterMapping.Frame.Value + AddressSpace.HhdmOffset);
        VirtualAddress secondStack = MapStack(space, out byte* secondStackEnd);
        VirtualAddress secondTop = VirtualAddress.From(secondStack.Value + Pager.PageSize);
        byte* firstArgs = stub.StackEnd - CounterStackOffset;
        byte* secondArgs = secondStackEnd - CounterStackOffset;
        *(uint*)secondArgs = sizeof(uint);
        VirtualAddress firstSp = VirtualAddress.From(stub.StackTop.Value - CounterStackOffset);
        VirtualAddress secondSp = VirtualAddress.From(secondTop.Value - CounterStackOffset);
        Assert.True(stub.Process.TryStartThread(stub.Entry, stub.StackBase, firstSp, out stub.Thread));
        Assert.False(stub.Process.TryStartThread(stub.Entry, stub.StackBase, stub.StackTop, out _));
        Assert.True(stub.Process.TryStartThread(stub.Entry, secondStack, secondSp, out SchedulerThread? sibling));

        long deadline = Stopwatch.GetTimestamp() + 5 * Stopwatch.Frequency;
        while ((Volatile.Read(ref values[0]) == 0 || Volatile.Read(ref values[1]) == 0) &&
            Stopwatch.GetTimestamp() < deadline)
        {
        }

        Assert.True(Volatile.Read(ref values[0]) != 0 && Volatile.Read(ref values[1]) != 0);
        Assert.True(stub.Thread!.Process == sibling!.Process);
        Assert.True(stub.Thread.StackBase != sibling.StackBase);
        Assert.Equal(secondTop.Value, sibling.UserStackEnd.Value);
        Assert.False(stub.Process.WaitForExit(0, out _));

        Volatile.Write(ref firstArgs[CounterStopOffset], (byte)1);
        stub.WaitForFault();
        deadline = Stopwatch.GetTimestamp() + 5 * Stopwatch.Frequency;
        while (space.Query(stub.StackBase, out _) && Stopwatch.GetTimestamp() < deadline)
        {
        }

        Assert.False(space.Query(stub.StackBase, out _));
        Assert.Equal((nuint)0, stub.Thread.StackBase);
        Assert.True(stub.Process.State == UserProcessState.Running);

        Volatile.Write(ref secondArgs[CounterStopOffset], (byte)1);
        Assert.True(stub.Process.WaitForExit(5000, out int status));
        Assert.Equal(UserThread.FaultExitStatus, status);
        Assert.False(space.Query(stub.Entry, out _));
    }

    private static void TestIsolationAndCollection()
    {
        using var first = new Stub(Spin);
        using var second = new Stub(Spin);
        Assert.True(first.Process.Id != second.Process.Id);
        Assert.Equal(first.Entry.Value, second.Entry.Value);
        Assert.Equal(first.StackBase.Value, second.StackBase.Value);
        first.Start();
        second.Start();
        WaitForMarker(first.StackEnd);
        WaitForMarker(second.StackEnd);

        Volatile.Write(ref *(first.StackEnd - StackMarkerOffset), (byte)(Running - 1));
        GarbageCollector.Collect();
        Assert.Equal((byte)(Running - 1), Volatile.Read(ref *(first.StackEnd - StackMarkerOffset)));
        Assert.Equal(Running, Volatile.Read(ref *(second.StackEnd - StackMarkerOffset)));

        Volatile.Write(ref *(first.StackEnd - StackMarkerOffset), StopSpinning);
        Assert.True(first.Process.WaitForExit(5000, out _));
        Assert.True(second.Process.State == UserProcessState.Running);
        Volatile.Write(ref *(second.StackEnd - StackMarkerOffset), StopSpinning);
        Assert.True(second.Process.WaitForExit(5000, out _));
    }

    private static void TestProcessExit()
    {
        ulong freeBefore = GetFreePageCount();
        using var stub = new Stub(Spin);
        UserAddressSpace space = stub.Process.AddressSpace;
        VirtualAddress secondStack = MapStack(space, out _);
        VirtualAddress secondTop = VirtualAddress.From(secondStack.Value + Pager.PageSize);
        nuint kernelStack;
        SchedulerThread? sibling;
        stub.Start();
        WaitForMarker(stub.StackEnd);
        using (InternalCpu.DisableInterruptsScope())
        {
            Assert.True(stub.Process.TryStartThread(stub.Entry, secondStack, secondTop, out sibling));
            kernelStack = stub.Thread!.StackBase;
            Assert.True(stub.Process.TryExit(37));
            Assert.True(stub.Process.State == UserProcessState.Exiting);
            Assert.False(stub.Process.TryStartThread(stub.Entry, secondStack, secondTop, out _));
            Assert.True(stub.Thread.State == SchedulerThreadState.Dead);
            Assert.True(sibling!.ExitStatus == 37);
        }

        Assert.True(stub.Process.WaitForExit(5000, out int status));
        Assert.Equal(37, status);
        Assert.True(stub.Process.State == UserProcessState.Exited);
        Assert.Equal(freeBefore, GetFreePageCount());
        Assert.False(space.Reserve(1, out _), "The process root must already be destroyed");
        Assert.True(PageAllocator.GetPageType((void*)kernelStack) == PageType.Empty);
        Assert.Equal((nuint)0, sibling!.StackBase);
    }

    private static ulong GetFreePageCount()
    {
        PageAllocator.GetPageCountsByType(out ulong free, out _, out _, out _, out _, out _, out _, out _,
            out _, out _, out _);
        return free;
    }

    private static void WaitForMarker(byte* stackEnd)
    {
        long deadline = Stopwatch.GetTimestamp() + 5 * Stopwatch.Frequency;
        while (Volatile.Read(ref *(stackEnd - StackMarkerOffset)) != Running && Stopwatch.GetTimestamp() < deadline)
        {
        }

        Assert.Equal(Running, Volatile.Read(ref *(stackEnd - StackMarkerOffset)));
    }

    private static VirtualAddress MapStack(UserAddressSpace space, out byte* stackEnd)
    {
        Assert.True(space.Reserve(1, out VirtualAddress stack));
        Assert.True(space.MapAnonymous(stack, 1, PageFlags.Writable));
        Assert.True(space.Query(stack, out UserPageMapping data));
        stackEnd = (byte*)(data.Frame.Value + AddressSpace.HhdmOffset + Pager.PageSize);
        return stack;
    }

    private sealed class Stub : IDisposable
    {
        internal readonly UserProcess Process;
        internal readonly VirtualAddress StackBase;
        internal readonly VirtualAddress StackTop;
        internal readonly VirtualAddress Entry;
        internal readonly byte* StackEnd;
        internal SchedulerThread? Thread;

        internal Stub(ReadOnlySpan<byte> code)
        {
            Process = UserProcess.Create() ?? throw new InvalidOperationException("Could not create a user process");
            UserAddressSpace space = Process.AddressSpace;
            try
            {
                Assert.True(space.Reserve(1, out Entry));
                Assert.True(space.MapAnonymous(Entry, 1, PageFlags.Writable));
                Assert.True(space.Query(Entry, out UserPageMapping text));
                code.CopyTo(new Span<byte>((void*)(text.Frame.Value + AddressSpace.HhdmOffset), code.Length));
                Assert.True(space.Protect(Entry, 1, PageFlags.Executable));
                StackBase = MapStack(space, out StackEnd);
                StackTop = VirtualAddress.From(StackBase.Value + Pager.PageSize);
            }
            catch
            {
                Process.TryExit(1);
                throw;
            }
        }

        internal void Start(ulong argument = 0)
        {
            Assert.True(Process.TryStartThread(Entry, StackBase, StackTop, out Thread, argument));
        }

        internal UserFault WaitForFault()
        {
            SchedulerThread thread = Thread!;
            long deadline = Stopwatch.GetTimestamp() + 5 * Stopwatch.Frequency;
            while (thread.State != SchedulerThreadState.Dead && Stopwatch.GetTimestamp() < deadline)
            {
            }

            Assert.True(thread.State == SchedulerThreadState.Dead, "The faulting thread must exit");
            Assert.True(thread.ExitStatus == UserThread.FaultExitStatus);
            return thread.Fault;
        }

        public void Dispose()
        {
            if (Process.State is UserProcessState.Created or UserProcessState.Running)
            {
                Process.TryExit(1);
            }

            Assert.True(Process.WaitForExit(5000, out _), "The scheduler must restore the kernel root before reaping");
        }
    }
}
