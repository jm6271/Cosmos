// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.Boot.Limine;
using Cosmos.Kernel.Core.Memory;
using Cosmos.Kernel.Core.X64.Bridge;

namespace Cosmos.Kernel.Core.X64.Memory;

internal sealed unsafe class X64PagerBackend : IPagerBackend
{
    private const ulong Present = 1UL << 0;
    private const ulong Writable = 1UL << 1;
    private const ulong User = 1UL << 2;
    private const ulong Accessed = 1UL << 5;
    private const ulong Dirty = 1UL << 6;
    private const ulong Large = 1UL << 7;
    private const ulong Global = 1UL << 8;
    private const ulong NoExecute = 1UL << 63;
    private const ulong AddressMask = 0x000F_FFFF_FFFF_F000;
    private const ulong LowMax = 0x0000_7FFF_FFFF_FFFF;
    private const ulong HighMin = 0xFFFF_8000_0000_0000;
    private const ulong LargeSize = 1UL << 21;
    private const uint PatMsr = 0x277;

    public void CaptureRoots(out ulong rootFrame, out ulong lowRootFrame)
    {
        rootFrame = X64CpuNative.ReadCr3() & AddressMask;
        lowRootFrame = rootFrame;
    }

    public bool Map(AddressSpaceDescriptor* space, in AddressSpaceRegion region)
    {
        ulong va = region.Virt.Value;
        ulong frame = region.Phys.Value;
        ulong lastOffset = (region.PageCount - 1) * Pager.PageSize;
        if (space->RootFrame == 0 || Limine.HHDM.Response is null ||
            !IsCanonical(va) || !IsCanonical(va + lastOffset) ||
            (va <= LowMax && va + lastOffset > LowMax) ||
            ((frame + lastOffset) & ~AddressMask) != 0 ||
            (va >= HighMin && (region.Flags & PageFlags.User) != 0) ||
            !TryEncodeFlags(region.Flags, out ulong flags, out int patIndex))
        {
            return false;
        }

        ulong offset = AddressSpace.HhdmOffset;
        ulong* root = (ulong*)(space->RootFrame + offset);
        ulong remaining = region.PageCount;
        while (remaining != 0)
        {
            ulong* directory = GetDirectory(root, va, flags, offset);
            if (directory is null)
            {
                return false;
            }

            ulong* entry = directory + Index(va, 21);
            ulong pages = 1;
            if (remaining >= LargeSize / Pager.PageSize && ((va | frame) & (LargeSize - 1)) == 0 &&
                ((*entry & Present) == 0 || (*entry & Large) != 0))
            {
                pages = LargeSize / Pager.PageSize;
                if (!InstallLeaf(entry, frame | flags | Large | EncodePat(patIndex, large: true), va))
                {
                    return false;
                }
            }
            else
            {
                ulong* table = GetOrCreateTable(entry, va, flags, offset);
                if (table is null ||
                    !InstallLeaf(table + Index(va, 12), frame | flags | EncodePat(patIndex, large: false), va))
                {
                    return false;
                }
            }

            remaining -= pages;
            va += pages * Pager.PageSize;
            frame += pages * Pager.PageSize;
        }

        return true;
    }

    public bool Translate(AddressSpaceDescriptor* space, VirtualAddress virt, out PhysicalAddress phys)
    {
        phys = PhysicalAddress.None;
        ulong va = virt.Value;
        if (!IsCanonical(va) || space->RootFrame == 0 || Limine.HHDM.Response is null)
        {
            return false;
        }

        ulong offset = AddressSpace.HhdmOffset;
        ulong* table = (ulong*)(space->RootFrame + offset);
        for (int shift = 39; shift >= 12; shift -= 9)
        {
            ulong entry = table[Index(va, shift)];
            if ((entry & Present) == 0)
            {
                return false;
            }

            if (shift == 12 || (entry & Large) != 0)
            {
                if (shift == 39)
                {
                    return false;
                }

                ulong mask = (1UL << shift) - 1;
                // A large leaf's PAT bit lies below the physical base.
                ulong frame = (entry & AddressMask & ~mask) + (va & mask);
                phys = PhysicalAddress.From(frame);
                return true;
            }

            table = (ulong*)((entry & AddressMask) + offset);
        }

        return false;
    }

    private static bool IsCanonical(ulong va) => va <= LowMax || va >= HighMin;

    private static int Index(ulong va, int shift) => (int)((va >> shift) & 0x1FF);

    private static ulong* GetDirectory(ulong* root, ulong va, ulong flags, ulong offset)
    {
        ulong* pdpt = GetOrCreateTable(root + Index(va, 39), va, flags, offset);
        return pdpt is null ? null : GetOrCreateTable(pdpt + Index(va, 30), va, flags, offset);
    }

    private static ulong* GetOrCreateTable(ulong* entry, ulong va, ulong flags, ulong offset)
    {
        ulong required = flags & (Writable | User);
        if ((*entry & Present) != 0)
        {
            // Existing parent permissions are left intact, including Limine's kernel mappings.
            if ((*entry & Large) != 0 || (*entry & required) != required ||
                ((*entry & NoExecute) != 0 && (flags & NoExecute) == 0))
            {
                return null;
            }

            return (ulong*)((*entry & AddressMask) + offset);
        }

        ulong* page = (ulong*)PageAllocator.AllocPages(PageType.PageDirectory, 1, zero: true);
        if (page is null)
        {
            return null;
        }

        // Lower-half tables can host both supervisor and user leaves.
        ulong permissions = Writable | (va <= LowMax ? User : 0);
        *entry = PageAllocator.VirtualToPhysical((ulong)page) | Present | permissions;
        return page;
    }

    private static bool InstallLeaf(ulong* entry, ulong value, ulong va)
    {
        if ((*entry & Present) != 0)
        {
            return (*entry & ~(Accessed | Dirty)) == value;
        }

        *entry = value;
        X64CpuNative.InvalidatePage(va);
        return true;
    }

    private static bool TryEncodeFlags(PageFlags flags, out ulong bits, out int patIndex)
    {
        bits = Present;
        if ((flags & PageFlags.Writable) != 0)
        {
            bits |= Writable;
        }
        if ((flags & PageFlags.User) != 0)
        {
            bits |= User;
        }
        if ((flags & PageFlags.Global) != 0)
        {
            bits |= Global;
        }
        if ((flags & PageFlags.Executable) == 0)
        {
            bits |= NoExecute;
        }

        byte memoryType = (flags & (PageFlags.Device | PageFlags.Uncached)) != 0 ? (byte)0 : (byte)6;
        ulong pat = X64CpuNative.ReadMsr(PatMsr);
        for (patIndex = 0; patIndex < 8; patIndex++)
        {
            if ((byte)(pat >> (patIndex * 8)) == memoryType)
            {
                return true;
            }
        }

        return false;
    }

    private static ulong EncodePat(int index, bool large)
    {
        ulong bits = (ulong)(index & 3) << 3;
        return bits | ((index & 4) != 0 ? 1UL << (large ? 12 : 7) : 0);
    }
}
