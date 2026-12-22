// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Kernel.Core.Memory;

/// <summary>Architecture-specific page-table operations. The caller holds the page-table lock.</summary>
internal unsafe interface IPagerBackend
{
    void CaptureRoots(out ulong rootFrame, out ulong lowRootFrame);

    void CaptureKernelRoots(out ulong rootFrame, out ulong lowRootFrame);
    bool Map(AddressSpaceDescriptor* space, in AddressSpaceRegion region);

    bool Translate(AddressSpaceDescriptor* space, VirtualAddress virt, out PhysicalAddress phys);

    ulong UserLimit { get; }
    ulong CreateUserRoot();
    void ActivateUserRoot(ulong rootFrame);
    void FreeUserRoot(ulong rootFrame);
    bool MapUserPage(ulong rootFrame, ulong va, ulong frame, PageFlags flags, bool owned);
    bool QueryUserPage(ulong rootFrame, ulong va, out UserPageMapping mapping);
    void UpdateUserPage(ulong rootFrame, ulong va, PageFlags? permissions);
}
