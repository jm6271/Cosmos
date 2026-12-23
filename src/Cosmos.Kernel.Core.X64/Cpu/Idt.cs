// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.Core.IO;
using Cosmos.Kernel.Core.Memory;
using Cosmos.Kernel.Core.X64.Bridge;
using Cosmos.Kernel.Core.X64.Cpu.Data;

namespace Cosmos.Kernel.Core.X64.Cpu;

/// <summary>
/// Handles Interrupt Descriptor Table initialization for x86_64.
/// Native imports live in Cosmos.Kernel.Core.X64/Bridge/Import/IdtNative.cs.
/// </summary>
public static unsafe class Idt
{
    public static ulong GetCurrentCodeSelector() => IdtNative.GetCurrentCodeSelector();

    private static IdtEntry[]? s_idtEntries;
    private const ushort KernelCodeSelector = 0x08;
    private const ulong CpuTablePages = 1 + 3 * 4;

    /// <summary>
    /// Registers all IRQ stubs in the IDT.
    /// </summary>
    public static void RegisterAllInterrupts()
    {
        // Allocate IDT entries array if not already done
        if (s_idtEntries == null)
        {
            Serial.WriteString("[IDT] Allocating s_idtEntries array...\n");
            s_idtEntries = new IdtEntry[256];
        }
        Serial.WriteString("[IDT] s_idtEntries length: ");
        Serial.WriteNumber((ulong)s_idtEntries.Length);
        Serial.WriteString("\n");

        // Initialize all 256 IDT entries
        for (int i = 0; i < 256; i++)
        {
            if (i == 0 || i == 255)
            {
                Serial.WriteString("[IDT] Setting entry ");
                Serial.WriteNumber((ulong)i);
                Serial.WriteString("\n");
            }
            s_idtEntries[i].Selector = KernelCodeSelector;
            ushort ist = i switch { 8 => 1, 2 => 2, 18 => 3, _ => 0 };
            s_idtEntries[i].RawFlags = (ushort)(0x8E00 | ist); // DPL 0 interrupt gate
            s_idtEntries[i].Offset = (ulong)GetStub(i);
        }

        // Load the IDT into the CPU
        fixed (void* ptr = &s_idtEntries[0])
        {
            IdtPointer idtPtr = new IdtPointer
            {
                Limit = (ushort)(256 * 16 - 1),
                Base = (ulong)ptr
            };

            Serial.Write("[IDT] IDT base: 0x", idtPtr.Base.ToString("X"), "\n");
            Serial.Write("[IDT] IDT Limit: 0x", ((ulong)idtPtr.Limit).ToString("X"), "\n");

            // Each CPU loads a private GDT, TSS and IST stacks on bring-up.
            void* cpuTables = PageAllocator.AllocPages(PageType.Unmanaged, CpuTablePages, zero: true);
            if (cpuTables is null)
            {
                Panic.Halt("Could not allocate x64 interrupt tables and exception stacks");
            }

            IdtNative.InitInterruptTables(&idtPtr, cpuTables);
            Serial.Write("[IDT] Loaded 256 interrupt vectors at 0x", idtPtr.Base.ToString("X"), "\n");
        }

        Serial.Write("[IDT] IDT loaded.\n");
    }

    public static delegate* unmanaged<void> GetStub(int index)
    {
        if ((uint)index >= 256)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        nint stubAddr = IdtNative.GetIrqStub(index);

        return (delegate* unmanaged<void>)stubAddr;
    }
}
