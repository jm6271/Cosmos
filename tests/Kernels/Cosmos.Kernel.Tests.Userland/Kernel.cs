// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Cosmos.Kernel.Core.CPU;
using Cosmos.Kernel.Core.Memory;
using Cosmos.Kernel.Core.Scheduler;
using Cosmos.TestRunner.Framework;
using TR = Cosmos.TestRunner.Framework.TestRunner;

namespace Cosmos.Kernel.Tests.Userland;

public sealed unsafe partial class Kernel : System.Kernel
{
    private const byte Running = 42;
    private const byte StopSpinning = 43;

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
#endif

    protected override void BeforeRun()
    {
        TR.Start("User-mode entry and fault containment", expectedTests: 5);
        TR.Run("UserThread_TimerPreemptsAndResumes", TestPreemption);
        TR.Run("UserThread_InvalidInstructionTerminates", () => CheckFault(InvalidInstruction, InvalidOpcode));
        TR.Run("UserThread_PrivilegedInstructionTerminates", TestPrivilegedInstruction);
        TR.Run("UserThread_WriteToExecutablePageTerminates", TestWriteCode);
        TR.Run("KernelUserAccess_RecoversFromUnmappedRead", TestUserAccessFixup);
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

    private sealed class Stub : IDisposable
    {
        private readonly UserAddressSpace _space;
        private readonly VirtualAddress _stackTop;
        internal readonly VirtualAddress Entry;
        internal readonly byte* StackEnd;
        internal SchedulerThread? Thread;

        internal Stub(ReadOnlySpan<byte> code)
        {
            _space = Pager.CreateIsolated() ?? throw new InvalidOperationException("Could not create a user address space");
            try
            {
                Assert.True(_space.Reserve(1, out Entry));
                Assert.True(_space.MapAnonymous(Entry, 1, PageFlags.Writable));
                Assert.True(_space.Query(Entry, out UserPageMapping text));
                code.CopyTo(new Span<byte>((void*)(text.Frame.Value + AddressSpace.HhdmOffset), code.Length));
                Assert.True(_space.Protect(Entry, 1, PageFlags.Executable));
                Assert.True(_space.Reserve(1, out VirtualAddress stack));
                Assert.True(_space.MapAnonymous(stack, 1, PageFlags.Writable));
                Assert.True(_space.Query(stack, out UserPageMapping data));
                _stackTop = VirtualAddress.From(stack.Value + Pager.PageSize);
                StackEnd = (byte*)(data.Frame.Value + AddressSpace.HhdmOffset + Pager.PageSize);
            }
            catch
            {
                _space.Destroy();
                throw;
            }
        }

        internal void Start()
        {
            Assert.True(UserThread.TryStart(_space, Entry, _stackTop, out Thread));
        }

        internal UserFault WaitForFault()
        {
            SchedulerThread thread = Thread!;
            long deadline = Stopwatch.GetTimestamp() + 5 * Stopwatch.Frequency;
            while (thread.State != SchedulerThreadState.Dead && Stopwatch.GetTimestamp() < deadline)
            {
            }

            Assert.True(thread.State == SchedulerThreadState.Dead, "The faulting thread must exit");
            return thread.Fault;
        }

        public void Dispose()
        {
            if (Thread is not null && !UserThread.TryReap(Thread))
            {
                return;
            }

            Assert.True(_space.Destroy(), "The scheduler must have restored the kernel root before reaping");
        }
    }
}
