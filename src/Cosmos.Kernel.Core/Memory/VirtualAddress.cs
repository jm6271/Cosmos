// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Kernel.Core.Memory;

/// <summary>A virtual address whose valid range is determined by the active backend.</summary>
internal readonly record struct VirtualAddress(ulong Value)
{
    public static VirtualAddress From(ulong value) => new(value);
}
