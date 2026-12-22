// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

#if ARCH_ARM64
using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Cosmos.Kernel.Core.Memory;
using Cosmos.Kernel.HAL.Devices.Storage;
using Cosmos.Kernel.System.Storage;
using Cosmos.TestRunner.Framework;
using CoreGC = Cosmos.Kernel.Core.Memory.GarbageCollector.GarbageCollector;

namespace Cosmos.Kernel.Tests.Memory;

public unsafe partial class Kernel
{
    private const ulong DisableTtbr0Walks = 1UL << 7;

    [LibraryImport("*", EntryPoint = "_native_arm64_read_tcr_el1")]
    [SuppressGCTransition]
    private static partial ulong ReadTcr();

    [LibraryImport("*", EntryPoint = "_native_arm64_write_tcr_el1")]
    [SuppressGCTransition]
    private static partial void WriteTcr(ulong value);

    [LibraryImport("*", EntryPoint = "_native_arm64_va_to_pa")]
    [SuppressGCTransition]
    private static partial ulong TranslatePage(ulong address);

    private static void TestArm64HeapIsHigherHalf()
    {
        void* page = PageAllocator.AllocPages(PageType.Unmanaged, 1, zero: true);
        Assert.True(page != null, "The allocator must provide a test page");

        try
        {
            object instance = new();
            AssertArm64DirectMapAddress((ulong)page);
            AssertArm64DirectMapAddress(Unsafe.As<object, ulong>(ref instance));
            GC.KeepAlive(instance);
        }
        finally
        {
            PageAllocator.Free(page);
        }
    }

    private static void AssertArm64DirectMapAddress(ulong address)
    {
        Assert.True(address >= AddressSpace.KernelSpaceStart, "Address must lie in TTBR1 space");
        ulong physical = PageAllocator.VirtualToPhysical(address);
        ulong expectedPage = physical & ~(PageAllocator.PageSize - 1);
        Assert.True(expectedPage != 0 && TranslatePage(address) == expectedPage,
            "The DMA address must agree with the CPU translation");
    }

    private static void TestArm64CollectAndReadVirtioWithTtbr0Disabled()
    {
        IBlockDevice? disk = null;
        foreach (IBlockDevice device in StorageManager.Devices)
        {
            if (device.Name == "vblk0")
            {
                disk = device;
                break;
            }
        }

        Assert.True(disk != null, "The Memory QEMU profile must attach a virtio-blk disk");
        IBlockDevice virtioDisk = disk!;
        byte[] expected = new byte[virtioDisk.BlockSize];
        byte[] actual = new byte[expected.Length];
        Array.Fill(expected, (byte)0xA5);
        Array.Fill(actual, (byte)0x5A);
        virtioDisk.ReadBlock(0, 1, expected);

        ulong lowAlias = PageAllocator.VirtualToPhysical((ulong)PageAllocator.RamStart);
        Assert.True(lowAlias != 0 && TranslatePage(lowAlias) == lowAlias,
            "The identity alias must translate before the test disables TTBR0 walks");
        ulong savedTcr = ReadTcr();
        long ticksBefore = DateTime.UtcNow.Ticks;
        CoreGC.GetStats(out int collectionsBefore, out _);

        // Leave IRQs enabled so the boot thread, timer and virtio completion path
        // all use their normal stacks and device mappings during the read.
        try
        {
            WriteTcr(savedTcr | DisableTtbr0Walks);
            Assert.True(TranslatePage(lowAlias) == 0, "The CPU must reject the low identity alias");
            CoreGC.Collect();
            virtioDisk.ReadBlock(0, 1, actual);
            Assert.True(DateTime.UtcNow.Ticks >= ticksBefore, "The clock must remain readable without the EFI identity map");
            Assert.True((ReadTcr() & DisableTtbr0Walks) != 0, "TTBR0 must stay disabled throughout the test");
        }
        finally
        {
            WriteTcr(savedTcr);
        }

        CoreGC.GetStats(out int collectionsAfter, out _);
        Assert.True(collectionsAfter > collectionsBefore, "A collection must complete with TTBR0 disabled");
        Assert.True(expected.AsSpan().SequenceEqual(actual), "Virtio must return the same block through DMA with TTBR0 disabled");
    }
}
#endif
