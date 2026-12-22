// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Kernel.Core.Memory;

/// <summary>Page permissions and memory attributes independent of their hardware encoding.</summary>
[Flags]
internal enum PageFlags : ushort
{
    /// <summary>Supervisor read-only, non-executable, cacheable memory.</summary>
    None = 0,
    Writable = 1 << 0,
    User = 1 << 1,
    Executable = 1 << 2,
    Global = 1 << 3,
    Device = 1 << 4,
    Cacheable = 1 << 5,
    Uncached = 1 << 6,
}
