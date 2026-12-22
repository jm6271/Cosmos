// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Kernel.Core.Memory;

/// <summary>A contiguous range of virtual pages backed by contiguous physical frames.</summary>
internal readonly record struct AddressSpaceRegion(
    VirtualAddress Virt,
    PhysicalAddress Phys,
    ulong PageCount,
    PageFlags Flags);
