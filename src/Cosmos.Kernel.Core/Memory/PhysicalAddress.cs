// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Kernel.Core.Memory;

/// <summary>A page-aligned physical address for use in a page-table entry.</summary>
internal readonly record struct PhysicalAddress
{
    private PhysicalAddress(ulong value)
    {
        Value = value;
    }

    public ulong Value { get; }
    public static PhysicalAddress None => default;

    public static PhysicalAddress From(ulong value)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(value & (PageAllocator.PageSize - 1), 0UL, nameof(value));
        return new PhysicalAddress(value);
    }
}
