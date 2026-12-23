// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.Boot.Limine;
using Cosmos.Kernel.Core.ARM64.Bridge;
using Cosmos.Kernel.Core.Memory;

namespace Cosmos.Kernel.Core.ARM64.Memory;

internal sealed unsafe class Arm64PagerBackend : IPagerBackend
{
    private const ulong Valid = 1UL;
    private const ulong TableOrPage = 1UL << 1;
    private const ulong UserAccess = 1UL << 6;
    private const ulong ReadOnly = 1UL << 7;
    private const ulong InnerShareable = 3UL << 8;
    private const ulong AccessFlag = 1UL << 10;
    private const ulong NotGlobal = 1UL << 11;
    private const ulong PrivilegedExecuteNever = 1UL << 53;
    private const ulong UserExecuteNever = 1UL << 54;
    private const ulong Owned = 1UL << 55;
    private const ulong TablePermissions = 0x1FUL << 59;
    private const ulong AddressMask = 0x0000_FFFF_FFFF_F000;
    private const ulong RootAddressMask = 0x0000_FFFF_FFFF_FFFE;
    private const ulong HighBit = 1UL << 63;
    private const ulong BlockSize = 1UL << 21;

    private readonly ulong _kernelTtbr0 = DeviceMapperNative.ReadTtbr0();

    public ulong UserLimit
    {
        get
        {
            ulong tcr = DeviceMapperNative.ReadTcr();
            int vaBits = 64 - (int)(tcr & 0x3F);
            return vaBits is >= 31 and <= 48 && (tcr & (3UL << 14)) == 0 ? 1UL << vaBits : 0;
        }
    }

    private int UserRootShift => UserLimit > (1UL << 39) ? 39 : 30;

    public void CaptureKernelRoots(out ulong rootFrame, out ulong lowRootFrame)
    {
        rootFrame = DeviceMapperNative.ReadTtbr1() & RootAddressMask;
        lowRootFrame = _kernelTtbr0 & RootAddressMask;
    }

    public ulong CreateUserRoot()
    {
        if (UserLimit == 0 || (DeviceMapperNative.ReadTcr() & (1UL << 7)) != 0 || Limine.HHDM.Response is null)
        {
            return 0;
        }

        void* root = PageAllocator.AllocPages(PageType.PageDirectory, 1, zero: true);
        return root is null ? 0 : PageAllocator.VirtualToPhysical((ulong)root);
    }

    public void ActivateUserRoot(ulong rootFrame)
    {
        DeviceMapperNative.SwitchTtbr0(rootFrame == 0 ? _kernelTtbr0 : rootFrame);
    }

    public void FreeUserRoot(ulong rootFrame)
    {
        UserAddressSpace.FreeTables(rootFrame, (UserRootShift - 12) / 9 + 1, 512, AddressMask, Owned);
    }

    public bool MapUserPage(ulong rootFrame, ulong va, ulong frame, PageFlags flags, bool owned)
    {
        if ((frame & ~AddressMask) != 0 || !TryEncodeFlags(flags, out ulong bits))
        {
            return false;
        }

        ulong offset = AddressSpace.HhdmOffset;
        ulong* table = (ulong*)(rootFrame + offset);
        for (int shift = UserRootShift; shift > 12; shift -= 9)
        {
            table = GetOrCreateTable(table + Index(va, shift), offset);
            if (table is null)
            {
                return false;
            }
        }

        if (owned && (flags & PageFlags.Executable) != 0)
        {
            DeviceMapperNative.SyncUserCodePage(frame + offset);
        }

        return InstallLeaf(table + Index(va, 12), frame | bits | TableOrPage | (owned ? Owned : 0), va);
    }

    public bool QueryUserPage(ulong rootFrame, ulong va, out UserPageMapping mapping)
    {
        mapping = default;
        ulong* leaf = FindUserLeaf(rootFrame, va);
        if (leaf is null)
        {
            return false;
        }

        ulong entry = *leaf;
        PageFlags flags = PageFlags.User;
        if ((entry & ReadOnly) == 0)
        {
            flags |= PageFlags.Writable;
        }

        if ((entry & UserExecuteNever) == 0)
        {
            flags |= PageFlags.Executable;
        }

        int attrIndex = (int)((entry >> 2) & 7);
        byte attr = (byte)(DeviceMapperNative.ReadMair() >> (attrIndex * 8));
        flags |= attr is 0x00 or 0x04 ? PageFlags.Device : attr == 0x44 ? PageFlags.Uncached : PageFlags.Cacheable;
        mapping = new UserPageMapping(PhysicalAddress.From(entry & AddressMask), flags, (entry & Owned) != 0);
        return true;
    }

    public void UpdateUserPage(ulong rootFrame, ulong va, PageFlags? permissions)
    {
        ulong* leaf = FindUserLeaf(rootFrame, va);
        ulong old = *leaf;
        *leaf = 0;
        DeviceMapperNative.CleanCacheLine((ulong)leaf);
        DeviceMapperNative.FlushTlb(va >> 12);

        if (permissions is { } flags)
        {
            if ((old & Owned) != 0 && (flags & PageFlags.Executable) != 0)
            {
                DeviceMapperNative.SyncUserCodePage((old & AddressMask) + AddressSpace.HhdmOffset);
            }

            ulong replacement = old & ~(ReadOnly | UserExecuteNever);
            replacement |= (flags & PageFlags.Writable) == 0 ? ReadOnly : 0;
            replacement |= (flags & PageFlags.Executable) == 0 ? UserExecuteNever : 0;
            InstallLeaf(leaf, replacement, va);
        }
    }

    private ulong* FindUserLeaf(ulong rootFrame, ulong va)
    {
        ulong offset = AddressSpace.HhdmOffset;
        ulong* table = (ulong*)(rootFrame + offset);
        for (int shift = UserRootShift; shift > 12; shift -= 9)
        {
            ulong entry = table[Index(va, shift)];
            if ((entry & Valid) == 0)
            {
                return null;
            }

            table = (ulong*)((entry & AddressMask) + offset);
        }

        ulong* leaf = table + Index(va, 12);
        return (*leaf & Valid) != 0 ? leaf : null;
    }

    public void CaptureRoots(out ulong rootFrame, out ulong lowRootFrame)
    {
        rootFrame = DeviceMapperNative.ReadTtbr1() & RootAddressMask;
        lowRootFrame = DeviceMapperNative.ReadTtbr0() & RootAddressMask;
    }

    public bool Map(AddressSpaceDescriptor* space, in AddressSpaceRegion region)
    {
        ulong va = region.Virt.Value;
        ulong frame = region.Phys.Value;
        ulong lastOffset = (region.PageCount - 1) * Pager.PageSize;
        bool upper = (va & HighBit) != 0;
        if ((upper && (region.Flags & PageFlags.User) != 0) ||
            !TryGetRoot(space, va, va + lastOffset, out ulong* root, out int rootShift, out ulong vaMask) ||
            ((frame + lastOffset) & ~AddressMask) != 0 ||
            !TryEncodeFlags(region.Flags, out ulong flags))
        {
            return false;
        }

        ulong offset = AddressSpace.HhdmOffset;
        ulong remaining = region.PageCount;
        while (remaining != 0)
        {
            ulong* directory = root;
            for (int shift = rootShift; shift > 21; shift -= 9)
            {
                directory = GetOrCreateTable(directory + Index(va & vaMask, shift), offset);
                if (directory is null)
                {
                    return false;
                }
            }

            ulong* entry = directory + Index(va, 21);
            ulong pages = 1;
            if (remaining >= BlockSize / Pager.PageSize && ((va | frame) & (BlockSize - 1)) == 0 &&
                ((*entry & Valid) == 0 || (*entry & TableOrPage) == 0))
            {
                pages = BlockSize / Pager.PageSize;
                if (!InstallLeaf(entry, frame | flags, va))
                {
                    return false;
                }
            }
            else
            {
                ulong* table = GetOrCreateTable(entry, offset);
                if (table is null || !InstallLeaf(table + Index(va, 12), frame | flags | TableOrPage, va))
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
        if (!TryGetRoot(space, va, va, out ulong* table, out int rootShift, out ulong vaMask))
        {
            return false;
        }

        ulong offset = AddressSpace.HhdmOffset;
        for (int shift = rootShift; shift >= 12; shift -= 9)
        {
            ulong entry = table[Index(va & vaMask, shift)];
            if ((entry & Valid) == 0)
            {
                return false;
            }

            bool isTableOrPage = (entry & TableOrPage) != 0;
            if (shift == 12 || !isTableOrPage)
            {
                if ((shift == 12 && !isTableOrPage) || shift == 39)
                {
                    return false;
                }

                ulong mask = (1UL << shift) - 1;
                ulong frame = (entry & AddressMask & ~mask) + (va & mask);
                phys = PhysicalAddress.From(frame);
                return true;
            }

            table = (ulong*)((entry & AddressMask) + offset);
        }

        return false;
    }

    private static bool TryGetRoot(AddressSpaceDescriptor* space, ulong first, ulong last,
        out ulong* root, out int rootShift, out ulong vaMask)
    {
        root = null;
        rootShift = 0;
        vaMask = 0;
        bool upper = (first & HighBit) != 0;
        ulong rootFrame = upper ? space->RootFrame : space->LowRootFrame;
        if (rootFrame == 0 || Limine.HHDM.Response is null)
        {
            return false;
        }

        ulong tcr = DeviceMapperNative.ReadTcr();
        int vaBits = 64 - (int)((tcr >> (upper ? 16 : 0)) & 0x3F);
        ulong granule = (tcr >> (upper ? 30 : 14)) & 3;
        ulong disableWalk = 1UL << (upper ? 23 : 7);
        if (vaBits is < 31 or > 48 || granule != (upper ? 2UL : 0) || (tcr & disableWalk) != 0)
        {
            return false;
        }

        ulong extensionMask = ulong.MaxValue << vaBits;
        ulong extension = upper ? extensionMask : 0;
        if ((first & extensionMask) != extension || (last & extensionMask) != extension)
        {
            return false;
        }

        rootShift = vaBits > 39 ? 39 : 30;
        vaMask = ~extensionMask;
        root = (ulong*)(rootFrame + AddressSpace.HhdmOffset);
        return true;
    }

    private static int Index(ulong va, int shift) => (int)((va >> shift) & 0x1FF);

    private static ulong* GetOrCreateTable(ulong* entry, ulong offset)
    {
        if ((*entry & Valid) != 0)
        {
            return (*entry & (TablePermissions | TableOrPage)) == TableOrPage
                ? (ulong*)((*entry & AddressMask) + offset)
                : null;
        }

        ulong* page = (ulong*)PageAllocator.AllocPages(PageType.PageDirectory, 1, zero: true);
        if (page is null)
        {
            return null;
        }

        ulong frame = PageAllocator.VirtualToPhysical((ulong)page);
        DeviceMapperNative.DsbIsb();
        *entry = frame | Valid | TableOrPage;
        DeviceMapperNative.CleanCacheLine((ulong)entry);
        return (ulong*)(frame + offset);
    }

    private static bool InstallLeaf(ulong* entry, ulong value, ulong va)
    {
        if ((*entry & Valid) != 0)
        {
            return *entry == value;
        }

        *entry = value;
        DeviceMapperNative.CleanCacheLine((ulong)entry);
        DeviceMapperNative.FlushTlb(va >> 12);
        return true;
    }

    private static bool TryEncodeFlags(PageFlags flags, out ulong bits)
    {
        bool user = (flags & PageFlags.User) != 0;
        bool executable = (flags & PageFlags.Executable) != 0;
        bits = Valid | AccessFlag | InnerShareable;
        if ((flags & PageFlags.Writable) == 0)
        {
            bits |= ReadOnly;
        }
        if ((flags & PageFlags.Global) == 0)
        {
            bits |= NotGlobal;
        }
        if (user)
        {
            bits |= UserAccess;
        }
        if (!executable || user)
        {
            bits |= PrivilegedExecuteNever;
        }
        if (!executable || !user)
        {
            bits |= UserExecuteNever;
        }

        ulong mair = DeviceMapperNative.ReadMair();
        for (int i = 0; i < 8; i++)
        {
            byte attr = (byte)(mair >> (i * 8));
            bool matches = (flags & PageFlags.Device) != 0 ? attr is 0x00 or 0x04 :
                (flags & PageFlags.Uncached) != 0 ? attr == 0x44 :
                attr is 0xFF or 0xFE or 0xFC;
            if (matches)
            {
                bits |= (ulong)i << 2;
                return true;
            }
        }

        return false;
    }
}
