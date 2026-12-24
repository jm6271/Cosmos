// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Threading;
using Cosmos.Kernel.Core.Memory;
using Cosmos.TestRunner.Framework;

namespace Cosmos.Kernel.Tests.Memory;

public unsafe partial class Kernel
{
    private static void TestIsolatedPagerSharesKernelHalf()
    {
        UserAddressSpace? space = Pager.CreateIsolated();
        Assert.True(space is not null, "a private root must be available");
        if (space is null)
        {
            return;
        }

        AddressSpaceDescriptor* kernel = Pager.Create();
        try
        {
            ulong heap = (ulong)PageAllocator.RamStart;
            Assert.True(space.Translate(VirtualAddress.From(heap), out PhysicalAddress frame) &&
                frame.Value == PageAllocator.VirtualToPhysical(heap), "private roots must share the kernel heap");

            // Use an upper root entry distinct from the preceding pager tests.
            var lateAlias = VirtualAddress.From(SmallMappingAlias + (1UL << 39));
            Assert.True(Pager.Add(kernel, lateAlias, frame, 1, PageFlags.Writable) && Pager.Commit(kernel),
                "install a shared mapping after creating the private root");
            Assert.True(space.Translate(lateAlias, out PhysicalAddress shared) && shared == frame,
                "the existing space must resolve the late mapping");

            if (!Assert.Failed && Pager.Activate(space))
            {
                Assert.Equal(Volatile.Read(ref *(byte*)heap), Volatile.Read(ref *(byte*)lateAlias.Value),
                    "the active hardware root must contain the late mapping");
            }
            else
            {
                Assert.True(false, "the private root must activate");
            }
        }
        finally
        {
            Pager.Activate(null);
            space.Destroy();
            Pager.Release(kernel);
        }
    }

    private static void TestIsolatedPagerActivation()
    {
        var address = VirtualAddress.From(0x20_0000_0000);
        UserAddressSpace? first = Pager.CreateIsolated();
        UserAddressSpace? second = Pager.CreateIsolated();
        try
        {
            Assert.True(first is not null && second is not null, "both roots must be created");
            if (first is null || second is null)
            {
                return;
            }

            Assert.True(first.Reserve(1, out _, address) && second.Reserve(1, out _, address),
                "two spaces can reserve the same user address");
            Assert.True(first.MapAnonymous(address, 1, PageFlags.Writable), "map the first frame");
            Assert.True(!second.Translate(address, out _) && !Pager.Translate(address, out _),
                "the first frame must be private");
            Assert.True(second.MapAnonymous(address, 1, PageFlags.Writable), "map the second frame");
            Assert.True(first.Translate(address, out PhysicalAddress firstFrame) &&
                second.Translate(address, out PhysicalAddress secondFrame) && firstFrame != secondFrame,
                "the same virtual address must resolve to distinct frames");
            if (Assert.Failed)
            {
                return;
            }

            Span<byte> value = stackalloc byte[1];
            if (Pager.Activate(first))
            {
                Assert.True(!first.Destroy(), "the active space cannot be destroyed");
                Assert.True(first.WriteUser(address.Value, [0xA5]));
            }
            else
            {
                Assert.True(false, "activate the first space");
                return;
            }

            if (Pager.Activate(second))
            {
                Assert.True(second.ReadUser(address.Value, value));
                Assert.Equal((byte)0, value[0], "the second frame must be zeroed and private");
                Assert.True(second.WriteUser(address.Value, [0x5A]));
            }
            else
            {
                Assert.True(false, "activate the second space");
                return;
            }

            if (Pager.Activate(first))
            {
                Assert.True(first.ReadUser(address.Value, value));
                Assert.Equal((byte)0xA5, value[0], "switching back must restore the first frame");
                bool replaced = second.Translate(address, out PhysicalAddress replacement) &&
                    first.Unmap(address, 1) &&
                    first.MapBorrowed(address, 1, replacement, PageFlags.None);
                Assert.True(replaced, "replace the active mapping with a borrowed frame");
                if (replaced)
                {
                    Assert.True(first.ReadUser(address.Value, value));
                    Assert.Equal((byte)0x5A, value[0], "the active root must discard the stale translation");
                }
            }
            else
            {
                Assert.True(false, "reactivate the first space");
            }

            Assert.True(Pager.Activate(null) && !Pager.Translate(address, out _),
                "switching back to the kernel must remove the private translation");
        }
        finally
        {
            Pager.Activate(null);
            first?.Destroy();
            second?.Destroy();
        }
    }

    private static void TestIsolatedPagerProtectAndUnmap()
    {
        UserAddressSpace? space = Pager.CreateIsolated();
        Assert.True(space is not null, "a private root must be available");
        if (space is null)
        {
            return;
        }

        try
        {
            Assert.True(space.Reserve(2, out VirtualAddress first) && first.Value == Pager.PageSize,
                "allocation must skip page zero");
            Assert.True(space.Reserve(1, out VirtualAddress next) && next.Value == 4 * Pager.PageSize,
                "the allocator must leave an unmapped guard page");
            var guard = VirtualAddress.From(3 * Pager.PageSize);
            var second = VirtualAddress.From(2 * Pager.PageSize);
            Assert.True(!space.MapAnonymous(default, 1, PageFlags.Writable) &&
                !space.MapAnonymous(guard, 1, PageFlags.Writable) &&
                !space.Reserve(1, out _, guard), "page zero and the guard cannot be mapped");
            Assert.True(space.MapAnonymous(first, 2, PageFlags.Writable) && !space.Release(first),
                "a populated reservation stays allocated");
            Assert.True(space.Protect(first, 2, PageFlags.Executable) &&
                space.Query(second, out UserPageMapping mapping) && mapping.Owned &&
                (mapping.Flags & (PageFlags.User | PageFlags.Writable | PageFlags.Executable)) ==
                (PageFlags.User | PageFlags.Executable), "protection must clear writable and allow execution");
            Assert.True(space.Unmap(second, 1) && !space.Translate(second, out _) &&
                space.Translate(first, out _), "unmap must remove only the selected page");
            Assert.True(!space.Unmap(first, 2) && space.Translate(first, out _),
                "an unmap over a hole must preserve the existing page");
            Assert.True(space.Unmap(first, 1) && space.Release(first) &&
                space.Reserve(2, out VirtualAddress reused) && reused == first,
                "an empty reservation can be released and reused");
        }
        finally
        {
            space.Destroy();
        }
    }

    private static void TestIsolatedPagerReclaimsOwnedFrames()
    {
        void* borrowed = PageAllocator.AllocPages(PageType.Unmanaged, 1);
        Assert.True(borrowed is not null, "allocate a borrowed frame");
        if (borrowed is null)
        {
            return;
        }

        ulong free = PageAllocator.FreePageCount;
        UserAddressSpace? space = Pager.CreateIsolated();
        try
        {
            Assert.True(space is not null, "a private root must be available");
            if (space is null)
            {
                return;
            }

            Assert.True(space.Reserve(3, out VirtualAddress range), "reserve three pages");
            var frame = PhysicalAddress.From(PageAllocator.VirtualToPhysical((ulong)borrowed));
            Assert.True(space.MapBorrowed(range, 1, frame, PageFlags.Writable) &&
                space.Query(range, out UserPageMapping mapping) && !mapping.Owned, "borrow the first frame");
            var anonymous = VirtualAddress.From(range.Value + Pager.PageSize);
            Assert.True(space.MapAnonymous(anonymous, 2, PageFlags.Writable), "own the other two frames");
            ulong mappedFree = PageAllocator.FreePageCount;
            Assert.True(space.Unmap(anonymous, 1), "unmap one owned frame");
            Assert.Equal(mappedFree + 1, PageAllocator.FreePageCount, "unmap must return the owned frame");
            Assert.True(space.Destroy() && !space.Destroy() && !Pager.Activate(space), "teardown invalidates the root");
            Assert.Equal(free, PageAllocator.FreePageCount, "teardown must reclaim the table tree and owned frames");
            Assert.True(PageAllocator.GetPageType(borrowed) == PageType.Unmanaged, "the lender retains its frame");
        }
        finally
        {
            space?.Destroy();
            PageAllocator.Free(borrowed);
        }
    }
}
