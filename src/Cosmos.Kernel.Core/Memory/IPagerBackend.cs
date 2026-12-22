// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Kernel.Core.Memory;

/// <summary>Architecture-specific page-table operations. The caller holds the page-table lock.</summary>
internal unsafe interface IPagerBackend
{
    void CaptureRoots(out ulong rootFrame, out ulong lowRootFrame);

    bool Map(AddressSpaceDescriptor* space, in AddressSpaceRegion region);

    bool Translate(AddressSpaceDescriptor* space, VirtualAddress virt, out PhysicalAddress phys);
}
