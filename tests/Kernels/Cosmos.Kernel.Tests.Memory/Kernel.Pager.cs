// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Threading;
using Cosmos.Kernel.Core.Memory;
using Cosmos.TestRunner.Framework;

namespace Cosmos.Kernel.Tests.Memory;

public unsafe partial class Kernel
{
    private const ulong SmallMappingAlias = 0xFFFF_9000_0000_0000;
    private const ulong LargeMappingAlias = SmallMappingAlias + (1UL << 21);

    private static void TestPagerTranslatesKernelAndHeapRoots()
    {
        AddressSpaceDescriptor* space = Pager.Create();
        Assert.True(space is not null, "the platform must register its pager");
        void* page = PageAllocator.AllocPages(PageType.Unmanaged, 1);
        Assert.True(page is not null, "heap page allocation must succeed");
        try
        {
            if (Assert.Failed)
            {
                return;
            }

            var kernelPage = VirtualAddress.From(V2PProbeAddress() & ~(Pager.PageSize - 1));
            Assert.True(Pager.Translate(kernelPage, out PhysicalAddress liveFrame), "kernel image must be mapped");
            Assert.True(Pager.Translate(space, kernelPage, out PhysicalAddress capturedFrame) &&
                        liveFrame == capturedFrame, "the descriptor must share the live kernel image mapping");
            Assert.True(Pager.Translate(space, VirtualAddress.From((ulong)page), out PhysicalAddress heapFrame) &&
                        heapFrame.Value == PageAllocator.VirtualToPhysical((ulong)page),
                "the descriptor must use the heap's page-table root");
        }
        finally
        {
            if (page is not null)
            {
                PageAllocator.Free(page);
            }

            Pager.Release(space);
        }
    }

    private static void TestPagerRejectsInvalidRanges()
    {
        AddressSpaceDescriptor* space = Pager.Create();
        Assert.True(space is not null, "descriptor allocation must succeed");
        if (space is null)
        {
            return;
        }

        try
        {
            Assert.True(!Pager.Add(space, VirtualAddress.From(1), PhysicalAddress.None, 1, PageFlags.None),
                "a mapping must start at a virtual page boundary");
            Assert.True(!Pager.Add(space, VirtualAddress.From(ulong.MaxValue & ~(Pager.PageSize - 1)),
                    PhysicalAddress.None, 2, PageFlags.None),
                "a mapping must not wrap the address space");
            Assert.True(!Pager.Add(space, VirtualAddress.From(0),
                    PhysicalAddress.From(ulong.MaxValue & ~(Pager.PageSize - 1)), 2, PageFlags.None),
                "a mapping must not wrap the physical range");
            Assert.True(space->RegionCount == 0, "invalid ranges must not be staged");
        }
        finally
        {
            Pager.Release(space);
        }
    }

    private static void TestPagerRejectsNonCanonicalAddress()
    {
        ulong invalidAlias = SmallMappingAlias & 0x7FFF_FFFF_FFFF_FFFF;
        Assert.True(!Pager.Translate(VirtualAddress.From(invalidAlias), out _),
            "the walk must reject virtual addresses outside the translated ranges");

        AddressSpaceDescriptor* space = Pager.Create();
        Assert.True(space is not null, "descriptor allocation must succeed");
        try
        {
            Assert.True(Pager.Add(space, VirtualAddress.From(invalidAlias), PhysicalAddress.None, 1, PageFlags.None),
                "the common descriptor can stage a range for architecture validation");
            Assert.True(!Pager.Commit(space), "commit must reject a virtual address outside the translated ranges");
        }
        finally
        {
            Pager.Release(space);
        }
    }

    private static void TestPagerMapsAndRetries()
    {
        var alias = VirtualAddress.From(SmallMappingAlias);
        AddressSpaceDescriptor* space = Pager.Create();
        AddressSpaceDescriptor* conflict = Pager.Create();
        Assert.True(space is not null && conflict is not null, "descriptors must be available");
        void* page = PageAllocator.AllocPages(PageType.Unmanaged, 1, zero: true);
        Assert.True(page is not null, "backing frame allocation must succeed");
        try
        {
            Assert.True(!Pager.Translate(alias, out _), "the test alias must be unused");
            if (Assert.Failed)
            {
                return;
            }

            var frame = PhysicalAddress.From(PageAllocator.VirtualToPhysical((ulong)page));
            Assert.True(Pager.Add(space, alias, frame, 1, PageFlags.Writable), "stage a writable alias");
            Assert.True(Pager.Commit(space) && Pager.Commit(space), "committing the same mapping is idempotent");
            Assert.True(Pager.Translate(conflict, alias, out PhysicalAddress otherFrame) && frame == otherFrame,
                "the mapping must be visible to descriptors sharing the root");
            if (Assert.Failed)
            {
                return;
            }

            Volatile.Write(ref *(byte*)SmallMappingAlias, 0xA5);
            Assert.True(Volatile.Read(ref *(byte*)page) == 0xA5, "the MMU must resolve the alias to the backing page");

            Assert.True(Pager.Add(conflict, alias, frame, 1, PageFlags.None), "stage a permission conflict");
            Assert.True(!Pager.Commit(conflict), "commit must reject replacement of a live mapping");
            Assert.True(Pager.Translate(alias, out PhysicalAddress after) && after == frame,
                "a rejected replacement must preserve the original mapping");
        }
        finally
        {
            // A successful live alias remains installed until the test kernel shuts down.
            Pager.Release(conflict);
            Pager.Release(space);
        }
    }

    private static void TestPagerTranslatesLargeMapping()
    {
        const ulong largeSize = 1UL << 21;
        const ulong pageCount = largeSize / Pager.PageSize;
        const ulong mask = largeSize - 1;
        ulong ramStart = PageAllocator.VirtualToPhysical((ulong)PageAllocator.RamStart);
        ulong alignedFrame = (ramStart + mask) & ~mask;
        Assert.True(alignedFrame - ramStart + largeSize <= PageAllocator.RamSize,
            "the mapping must point within allocator RAM");

        AddressSpaceDescriptor* space = Pager.Create();
        Assert.True(space is not null, "descriptor allocation must succeed");
        try
        {
            var alias = VirtualAddress.From(LargeMappingAlias);
            var last = VirtualAddress.From(alias.Value + largeSize - Pager.PageSize);
            Assert.True(Pager.Add(space, alias, PhysicalAddress.From(alignedFrame), pageCount, PageFlags.None),
                "stage an aligned large-page alias");
            Assert.True(Pager.Commit(space), "large mapping must commit");
            Assert.True(Pager.Translate(alias, out PhysicalAddress first) && first.Value == alignedFrame,
                "the first page must translate to the large mapping's base");
            Assert.True(Pager.Translate(last, out PhysicalAddress end) &&
                        end.Value == alignedFrame + largeSize - Pager.PageSize,
                "the last page must include the offset within the large mapping");
        }
        finally
        {
            Pager.Release(space);
        }
    }
}
