// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.Core.Bridge;
using Cosmos.Kernel.Core.Scheduler;

namespace Cosmos.Kernel.Core.Memory;

internal readonly record struct UserPageMapping(PhysicalAddress Frame, PageFlags Flags, bool Owned);

/// <summary>
/// Owns a private user page-table tree and virtual reservations. All access is
/// serialized with the kernel page-table lock. Callers keep borrowed frames
/// allocated until their last mapping is removed.
/// </summary>
internal sealed unsafe class UserAddressSpace
{
    private const ulong PageSize = Pager.PageSize;
    private const PageFlags Permissions = PageFlags.Writable | PageFlags.Executable;
    private const PageFlags MemoryTypes = PageFlags.Device | PageFlags.Uncached | PageFlags.Cacheable;

    private sealed class Reservation
    {
        public ulong Start;
        public ulong End;
        public ulong MappedPages;
        public bool IsThreadStack;
        public bool IsSyscallMapping;
        public Reservation? Next;
    }

    // Shared by the scheduler and pager on the one supported CPU. SMP needs
    // per-CPU activation tracking and remote invalidation before using these roots.
    private static UserAddressSpace? s_active;

    private readonly IPagerBackend _backend;
    private ulong _root;
    private Reservation? _reservations;
    private int _threadCount;

    internal ulong UserLimit => _backend.UserLimit;

    private UserAddressSpace(IPagerBackend backend) => _backend = backend;

    internal static UserAddressSpace? Create(IPagerBackend backend)
    {
        var space = new UserAddressSpace(backend);
        using var pageTables = PageTableLock.Acquire();
        space._root = backend.CreateUserRoot();
        return space._root == 0 ? null : space;
    }

    internal static bool Activate(IPagerBackend backend, UserAddressSpace? space)
    {
        using var pageTables = PageTableLock.Acquire();
        if (space is not null &&
            (space._root == 0 || space._backend != backend || SchedulerManager.CpuCount > 1))
        {
            return false;
        }

        if (s_active != space)
        {
            backend.ActivateUserRoot(space?._root ?? 0);
            s_active = space;
        }

        return true;
    }

    /// <summary>
    /// Reserves an unmapped range. A zero requested address selects the first free
    /// range. Page zero and at least one page between reservations stay unmapped.
    /// </summary>
    public bool Reserve(ulong pageCount, out VirtualAddress address, VirtualAddress requested = default,
        bool syscallMapping = false)
    {
        address = default;
        var reservation = new Reservation();
        using var pageTables = PageTableLock.Acquire();
        ulong limit = _backend.UserLimit;
        if (_root == 0 || limit <= PageSize || pageCount == 0 || pageCount > (limit - PageSize) / PageSize ||
            (requested.Value & (PageSize - 1)) != 0)
        {
            return false;
        }

        ulong length = pageCount * PageSize;
        ulong start = requested.Value == 0 ? PageSize : requested.Value;
        ref Reservation? link = ref _reservations;
        while (link is { } next)
        {
            if (start < next.Start && length + PageSize <= next.Start - start)
            {
                break;
            }

            ulong afterGuard = next.End + PageSize;
            if (requested.Value != 0 && start < afterGuard)
            {
                return false;
            }

            start = Math.Max(start, afterGuard);
            link = ref next.Next;
        }

        if (start >= limit || length > limit - start)
        {
            return false;
        }

        reservation.Start = start;
        reservation.End = start + length;
        reservation.IsSyscallMapping = syscallMapping;
        reservation.Next = link;
        link = reservation;
        address = VirtualAddress.From(start);
        return true;
    }

    /// <summary>Releases an empty reservation by its start address.</summary>
    public bool Release(VirtualAddress address)
    {
        using var pageTables = PageTableLock.Acquire();
        ref Reservation? link = ref _reservations;
        while (link is { } reservation && reservation.Start <= address.Value)
        {
            if (reservation.Start == address.Value)
            {
                if (reservation.MappedPages != 0)
                {
                    return false;
                }

                link = reservation.Next;
                return true;
            }

            link = ref reservation.Next;
        }

        return false;
    }

    public bool MapAnonymous(VirtualAddress address, ulong pageCount, PageFlags permissions)
    {
        return Map(address, pageCount, permissions, default, owned: true);
    }

    public bool MapBorrowed(VirtualAddress address, ulong pageCount, PhysicalAddress frame, PageFlags flags)
    {
        return Map(address, pageCount, flags, frame, owned: false);
    }

    private bool Map(VirtualAddress address, ulong pageCount, PageFlags flags, PhysicalAddress firstFrame, bool owned)
    {
        using var pageTables = PageTableLock.Acquire();
        Reservation? reservation = FindReservation(address, pageCount, out ulong end);
        PageFlags allowed = Permissions | PageFlags.User | (owned ? PageFlags.None : MemoryTypes);
        if (reservation is null || (flags & ~allowed) != 0 || (flags & Permissions) == Permissions ||
            pageCount - 1 > (ulong.MaxValue - firstFrame.Value) / PageSize ||
            !HasMappingState(address.Value, end, mapped: false))
        {
            return false;
        }

        for (ulong va = address.Value; va < end; va += PageSize)
        {
            void* page = owned ? PageAllocator.AllocPages(PageType.Unmanaged, 1, zero: true) : null;
            ulong frame = page is null ? firstFrame.Value + (va - address.Value) :
                PageAllocator.VirtualToPhysical((ulong)page);
            if ((!owned || page is not null) && _backend.MapUserPage(_root, va, frame, flags | PageFlags.User, owned))
            {
                continue;
            }

            if (page is not null)
            {
                PageAllocator.Free(page);
            }

            UnmapPages(address.Value, va);
            return false;
        }

        reservation.MappedPages += pageCount;
        return true;
    }

    public bool Unmap(VirtualAddress address, ulong pageCount)
    {
        using var pageTables = PageTableLock.Acquire();
        Reservation? reservation = FindReservation(address, pageCount, out ulong end);
        if (reservation is null || reservation.IsThreadStack || !HasMappingState(address.Value, end, mapped: true))
        {
            return false;
        }

        UnmapPages(address.Value, end);
        reservation.MappedPages -= pageCount;
        return true;
    }

    internal bool UnmapSyscallMemory(VirtualAddress address, ulong pageCount)
    {
        // Allocate any split descriptor before taking the page-table lock.
        var right = new Reservation();
        using var pageTables = PageTableLock.Acquire();
        ref Reservation? link = ref _reservations;
        while (link is { } next && next.End <= address.Value)
        {
            link = ref next.Next;
        }

        if (link is not { IsSyscallMapping: true, IsThreadStack: false } region ||
            FindReservation(address, pageCount, out ulong end) != region ||
            !HasMappingState(address.Value, end, mapped: true))
        {
            return false;
        }

        UnmapPages(address.Value, end);
        if (address.Value == region.Start)
        {
            region.Start = end;
            region.MappedPages -= pageCount;
            if (region.Start == region.End)
            {
                link = region.Next;
            }
        }
        else
        {
            if (end != region.End)
            {
                right.Start = end;
                right.End = region.End;
                right.MappedPages = (right.End - right.Start) / PageSize;
                right.IsSyscallMapping = true;
                right.Next = region.Next;
                region.Next = right;
            }

            region.End = address.Value;
            region.MappedPages = (region.End - region.Start) / PageSize;
        }

        return true;
    }

    internal bool ValidateUserRange(ulong address, ulong length, bool write)
    {
        using var pageTables = PageTableLock.Acquire();
        return ValidateUserRangeLocked(address, length, write);
    }

    private bool ValidateUserRangeLocked(ulong address, ulong length, bool write)
    {
        if (_root == 0 || s_active != this)
        {
            return false;
        }

        if (length == 0)
        {
            return true;
        }

        if (address < PageSize || address >= UserLimit || length > UserLimit - address)
        {
            return false;
        }

        PageFlags required = PageFlags.User | (write ? PageFlags.Writable : PageFlags.None);
        ulong end = address + length;
        for (ulong page = address & ~(PageSize - 1); page < end; page += PageSize)
        {
            if (!_backend.QueryUserPage(_root, page, out UserPageMapping mapping) ||
                (mapping.Flags & (required | PageFlags.Device)) != required)
            {
                return false;
            }
        }

        return true;
    }

    internal bool ReadUser(ulong address, Span<byte> destination)
    {
        fixed (byte* buffer = destination)
        {
            return CopyUser(address, buffer, destination.Length, write: false);
        }
    }

    internal bool WriteUser(ulong address, ReadOnlySpan<byte> source)
    {
        fixed (byte* buffer = source)
        {
            return CopyUser(address, buffer, source.Length, write: true);
        }
    }

    // Image construction writes through the direct map before any thread owns the space.
    // The loader discards the space if a write cannot be completed.
    internal bool WriteInitialMemory(ulong address, ReadOnlySpan<byte> source)
    {
        using var pageTables = PageTableLock.Acquire();
        if (_root == 0 || _threadCount != 0 || s_active == this ||
            address < PageSize || address >= UserLimit || (ulong)source.Length > UserLimit - address)
        {
            return false;
        }

        while (!source.IsEmpty)
        {
            ulong offset = address & (PageSize - 1);
            if (!_backend.QueryUserPage(_root, address - offset, out UserPageMapping mapping) ||
                !mapping.Owned || (mapping.Flags & (PageFlags.Writable | PageFlags.Device)) != PageFlags.Writable)
            {
                return false;
            }

            int count = Math.Min(source.Length, (int)(PageSize - offset));
            void* target = (void*)(mapping.Frame.Value + AddressSpace.HhdmOffset + offset);
            source[..count].CopyTo(new Span<byte>(target, count));
            source = source[count..];
            address += (ulong)count;
        }

        return true;
    }

    private bool CopyUser(ulong address, byte* buffer, int length, bool write)
    {
        // Keep translations stable from the full permission check to the
        // last byte. A fixup still covers hardware faults in the access itself.
        using var pageTables = PageTableLock.Acquire();
        if (!ValidateUserRangeLocked(address, (ulong)length, write))
        {
            return false;
        }

        if (length == 0)
        {
            return true;
        }

        if (SchedulerManager.CurrentCpuState?.CurrentThread is not { } thread || thread.AccessFixup.Resume != 0)
        {
            return false;
        }

        ulong read, store, resume;
        UserCopyNative.GetLabels(&read, &store, &resume);
        thread.AccessFixup = new(write ? store : read, address, (ulong)length, resume);
        try
        {
            return UserCopyNative.Copy(address, buffer, (nuint)length, write ? 1 : 0) == 0;
        }
        finally
        {
            thread.AccessFixup = default;
        }
    }

    public bool Protect(VirtualAddress address, ulong pageCount, PageFlags permissions)
    {
        using var pageTables = PageTableLock.Acquire();
        if ((permissions & ~(Permissions | PageFlags.User)) != 0 || (permissions & Permissions) == Permissions ||
            FindReservation(address, pageCount, out ulong end) is not { IsThreadStack: false } ||
            !HasMappingState(address.Value, end, mapped: true))
        {
            return false;
        }

        for (ulong va = address.Value; va < end; va += PageSize)
        {
            _backend.UpdateUserPage(_root, va, permissions);
        }

        return true;
    }

    public bool Query(VirtualAddress address, out UserPageMapping mapping)
    {
        using var pageTables = PageTableLock.Acquire();
        mapping = default;
        return _root != 0 && address.Value < _backend.UserLimit &&
            _backend.QueryUserPage(_root, address.Value, out mapping);
    }

    public bool Translate(VirtualAddress address, out PhysicalAddress frame)
    {
        using var pageTables = PageTableLock.Acquire();
        frame = PhysicalAddress.None;
        if (_root == 0 || (address.Value & (PageSize - 1)) != 0)
        {
            return false;
        }

        if (address.Value < _backend.UserLimit)
        {
            if (!_backend.QueryUserPage(_root, address.Value, out UserPageMapping mapping))
            {
                return false;
            }

            frame = mapping.Frame;
            return true;
        }

        AddressSpaceDescriptor kernel = default;
        _backend.CaptureKernelRoots(out kernel.RootFrame, out _);
        return _backend.Translate(&kernel, address, out frame);
    }

    /// <summary>Destroys an inactive space and returns all its owned pages.</summary>
    public bool Destroy()
    {
        using var pageTables = PageTableLock.Acquire();
        if (_root == 0 || s_active == this || _threadCount != 0)
        {
            return false;
        }

        _backend.FreeUserRoot(_root);
        _root = 0;
        _reservations = null;
        return true;
    }

    internal bool TryAttachThread(VirtualAddress entry, VirtualAddress stackBase, VirtualAddress stackPointer,
        out VirtualAddress stackEnd)
    {
        using var pageTables = PageTableLock.Acquire();
        stackEnd = default;
        Reservation? stack = FindReservation(stackBase, 1, out _);
        if (_root == 0 || entry.Value >= _backend.UserLimit ||
            stack is null || stack.Start != stackBase.Value || stack.IsThreadStack || stack.IsSyscallMapping ||
            stackPointer.Value <= stack.Start || stackPointer.Value > stack.End ||
            !_backend.QueryUserPage(_root, entry.Value, out UserPageMapping code) ||
            (code.Flags & PageFlags.Executable) == 0)
        {
            return false;
        }

        for (ulong va = stack.Start; va < stack.End; va += PageSize)
        {
            if (!_backend.QueryUserPage(_root, va, out UserPageMapping page) ||
                !page.Owned || (page.Flags & PageFlags.Writable) == 0)
            {
                return false;
            }
        }

        stack.IsThreadStack = true;
        _threadCount++;
        stackEnd = VirtualAddress.From(stack.End);
        return true;
    }

    internal void ReleaseThreadStack(VirtualAddress stackBase)
    {
        using var pageTables = PageTableLock.Acquire();
        ref Reservation? link = ref _reservations;
        while (link is { } stack)
        {
            if (stack.Start == stackBase.Value && stack.IsThreadStack)
            {
                UnmapPages(stack.Start, stack.End);
                link = stack.Next;
                _threadCount--;
                return;
            }

            link = ref stack.Next;
        }

        Panic.Halt("Could not release the user thread's stack reservation");
    }

    private Reservation? FindReservation(VirtualAddress address, ulong count, out ulong end)
    {
        end = 0;
        if (_root == 0 || count == 0 || (address.Value & (PageSize - 1)) != 0)
        {
            return null;
        }

        for (Reservation? reservation = _reservations; reservation is not null; reservation = reservation.Next)
        {
            if (address.Value >= reservation.Start && address.Value < reservation.End &&
                count <= (reservation.End - address.Value) / PageSize)
            {
                end = address.Value + count * PageSize;
                return reservation;
            }
        }

        return null;
    }

    private bool HasMappingState(ulong start, ulong end, bool mapped)
    {
        for (ulong va = start; va < end; va += PageSize)
        {
            if (_backend.QueryUserPage(_root, va, out _) != mapped)
            {
                return false;
            }
        }

        return true;
    }

    private void UnmapPages(ulong start, ulong end)
    {
        for (ulong va = start; va < end; va += PageSize)
        {
            _backend.QueryUserPage(_root, va, out UserPageMapping mapping);
            _backend.UpdateUserPage(_root, va, permissions: null);
            if (mapping.Owned)
            {
                PageAllocator.Free((void*)(mapping.Frame.Value + AddressSpace.HhdmOffset));
            }
        }
    }

    // Both backends use 4 KiB tables, bit zero for validity and only 4 KiB
    // leaves in private trees. The x64 caller skips the shared upper entries.
    internal static void FreeTables(ulong frame, int levels, int entries, ulong addressMask, ulong ownedBit)
    {
        ulong* table = (ulong*)(frame + AddressSpace.HhdmOffset);
        for (int i = 0; i < entries; i++)
        {
            ulong entry = table[i];
            if ((entry & 1) == 0)
            {
                continue;
            }

            ulong child = entry & addressMask;
            if (levels > 1)
            {
                FreeTables(child, levels - 1, 512, addressMask, ownedBit);
            }
            else if ((entry & ownedBit) != 0)
            {
                PageAllocator.Free((void*)(child + AddressSpace.HhdmOffset));
            }
        }

        PageAllocator.Free(table);
    }
}
