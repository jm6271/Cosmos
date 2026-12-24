// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Kernel.Core.Memory;

/// <summary>
/// Stages mappings for the kernel address space. Descriptors share the kernel roots;
/// releasing one frees its region list and leaves the installed mappings in place.
/// </summary>
internal static unsafe class Pager
{
    public const ulong PageSize = PageAllocator.PageSize;
    private const ulong PageMask = PageSize - 1;

    private static IPagerBackend? s_backend;

    internal static ulong UserLimit => s_backend?.UserLimit ?? 0;

    public static void RegisterBackend(IPagerBackend backend)
    {
        s_backend = backend;
    }

    /// <summary>Captures the kernel roots in a caller-owned descriptor.</summary>
    public static AddressSpaceDescriptor* Create()
    {
        if (s_backend is not { } backend)
        {
            return null;
        }

        AddressSpaceDescriptor* space = (AddressSpaceDescriptor*)Heap.Heap.Alloc((uint)sizeof(AddressSpaceDescriptor));
        if (space is null)
        {
            return null;
        }

        *space = default;
        backend.CaptureKernelRoots(out space->RootFrame, out space->LowRootFrame);
        return space;
    }

    public static UserAddressSpace? CreateIsolated()
    {
        return s_backend is { } backend ? UserAddressSpace.Create(backend) : null;
    }

    /// <summary>Switches this CPU to a private root, or restores the boot roots for null.</summary>
    public static bool Activate(UserAddressSpace? space)
    {
        return s_backend is { } backend && UserAddressSpace.Activate(backend, space);
    }

    /// <summary>Frees the descriptor. The caller owns the lifetime of any mapped frames.</summary>
    public static void Release(AddressSpaceDescriptor* space)
    {
        if (space is not null)
        {
            Heap.Heap.Free(space);
        }
    }

    /// <summary>Stages a mapping. Misaligned, overflowing and over-capacity ranges are rejected.</summary>
    public static bool Add(AddressSpaceDescriptor* space, VirtualAddress virt, PhysicalAddress phys,
        ulong pageCount, PageFlags flags)
    {
        if (space is null || space->RegionCount == AddressSpaceDescriptor.MaxRegionCount)
        {
            return false;
        }

        if ((virt.Value & PageMask) != 0 ||
            pageCount > (ulong.MaxValue - virt.Value) / PageSize + 1 ||
            pageCount > (ulong.MaxValue - phys.Value) / PageSize + 1)
        {
            return false;
        }

        space->Regions[space->RegionCount++] = new AddressSpaceRegion(virt, phys, pageCount, flags);
        return true;
    }

    /// <summary>
    /// Installs staged mappings. A matching mapping is idempotent. On failure,
    /// any successfully installed prefix remains mapped, and a retry may resume it.
    /// The caller serializes access to the descriptor itself.
    /// </summary>
    public static bool Commit(AddressSpaceDescriptor* space)
    {
        if (space is null || s_backend is not { } backend)
        {
            return false;
        }

        using var pageTables = PageTableLock.Acquire();
        for (int i = 0; i < space->RegionCount; i++)
        {
            ref readonly AddressSpaceRegion region = ref space->Regions[i];
            if (region.PageCount != 0 && !backend.Map(space, in region))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Resolves an aligned page in the descriptor's captured roots.</summary>
    public static bool Translate(AddressSpaceDescriptor* space, VirtualAddress virt, out PhysicalAddress phys)
    {
        if (space is null || (virt.Value & PageMask) != 0 || s_backend is not { } backend)
        {
            phys = PhysicalAddress.None;
            return false;
        }

        using var pageTables = PageTableLock.Acquire();
        return backend.Translate(space, virt, out phys);
    }

    /// <summary>Resolves an aligned page in the active tables.</summary>
    public static bool Translate(VirtualAddress virt, out PhysicalAddress phys)
    {
        if ((virt.Value & PageMask) != 0 || s_backend is not { } backend)
        {
            phys = PhysicalAddress.None;
            return false;
        }

        using var pageTables = PageTableLock.Acquire();
        AddressSpaceDescriptor space = default;
        backend.CaptureRoots(out space.RootFrame, out space.LowRootFrame);
        return backend.Translate(&space, virt, out phys);
    }
}
