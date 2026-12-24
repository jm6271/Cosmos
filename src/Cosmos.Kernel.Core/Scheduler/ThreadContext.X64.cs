using System.Runtime.InteropServices;

namespace Cosmos.Kernel.Core.Scheduler;

/// <summary>
/// Complete thread context saved on stack during interrupt.
/// This represents the full stack layout after IRQ stub saves all registers.
/// RSP points to the start of this structure after save.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal unsafe struct ThreadContext
{
    public const int FloatingPointSize = 512;
    public const int IrqContextOffset = FloatingPointSize;
    private fixed byte FloatingPoint[FloatingPointSize]; // FXSAVE64 image

    // General purpose registers (pushed in reverse order)
    public ulong R15;
    public ulong R14;
    public ulong R13;
    public ulong R12;
    public ulong R11;
    public ulong R10;
    public ulong R9;
    public ulong R8;
    public ulong Rdi;
    public ulong Rsi;
    public ulong Rbp;
    public ulong Rbx;
    public ulong Rdx;
    public ulong Rcx;
    public ulong Rax;

    // Interrupt info
    public ulong Interrupt;
    public ulong CpuFlags;
    public ulong Cr2;

    // Temp storage (skipped during restore with add rsp, 32)
    public ulong TempRcx;

    // CPU interrupt frame / Thread entry point setup
    // iretq restores these fields for resumed threads and for first user entry.
    // First kernel entry loads RSP and RFLAGS, then jumps to RIP.
    public ulong Rip;     // Return address / entry point
    public ulong Cs;      // Code segment
    public ulong Rflags;  // Flags register
    public ulong Rsp;     // Saved or initial stack pointer
    public ulong Ss;      // Stack segment

    internal readonly bool ReturnsToUser => (Cs & 3) == 3;

    /// <summary>
    /// Size of the complete context in bytes.
    /// </summary>
    public const int Size = FloatingPointSize + (15 * 8) + (4 * 8) + (5 * 8);

    /// <summary>
    /// Sets up initial context for a new thread.
    /// </summary>
    /// <param name="entryPoint">Thread entry point address.</param>
    /// <param name="codeSegment">Code segment selector.</param>
    /// <param name="arg">Optional argument passed in RDI.</param>
    /// <param name="stackTop">Top of the usable stack (for RSP after iretq).</param>
    public void Initialize(nuint entryPoint, ushort codeSegment, nuint arg = 0, nuint stackTop = 0)
    {
        // Clear everything
        R15 = R14 = R13 = R12 = R11 = R10 = R9 = R8 = 0;
        Rdi = arg;  // First argument in x64 calling convention
        Rsi = Rbx = Rdx = Rcx = Rax = 0;
        Interrupt = 0;
        CpuFlags = 0;
        Cr2 = 0;
        TempRcx = 0;

        // Set up entry point and flags
        Rip = entryPoint;
        Cs = codeSegment;
        Rflags = 0x202;  // IF=1 (interrupts enabled), bit 1 always set

        // Set up stack for the new thread
        // RSP should be 16-byte aligned, then 8 off for call convention
        Rsp = (stackTop & ~(nuint)0xF) - 8;  // Align and subtract 8 for call ABI
        Ss = 0;  // Unused

        // Set RBP to 0 (clean frame pointer for new thread)
        Rbp = 0;

        fixed (byte* fp = FloatingPoint)
        {
            new Span<byte>(fp, FloatingPointSize).Clear();
            *(ushort*)fp = 0x037F;       // x87 control word
            *(uint*)(fp + 24) = 0x1F80; // MXCSR
        }
    }

    internal void InitializeUser(nuint entryPoint, nuint stackTop, nuint argument)
    {
        // Selectors match the kernel-owned GDT in Interrupts.s.
        Initialize(entryPoint, codeSegment: 0x23, arg: argument, stackTop: stackTop);
        Ss = 0x1B;
        Rsp = stackTop;
    }
}
