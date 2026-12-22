// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Runtime.CompilerServices;

namespace Cosmos.Kernel.Core.Memory;

[InlineArray(AddressSpaceDescriptor.MaxRegionCount)]
internal struct AddressSpaceRegionStore
{
    private AddressSpaceRegion _element0;
}

/// <summary>
/// A list of mappings staged against the current page tables.
/// The root fields are interpreted by the backend.
/// </summary>
internal struct AddressSpaceDescriptor
{
    public const int MaxRegionCount = 64;

    public ulong RootFrame;
    public ulong LowRootFrame;
    public int RegionCount;
    public AddressSpaceRegionStore Regions;
}
