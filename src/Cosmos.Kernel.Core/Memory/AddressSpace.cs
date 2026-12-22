// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.Boot.Limine;

namespace Cosmos.Kernel.Core.Memory;

/// <summary>
/// Virtual address-space layout constants shared across the kernel, and the
/// higher-half direct map offset the bootloader reported.
/// </summary>
internal static class AddressSpace
{
    /// <summary>
    /// Start of the 48-bit kernel address range for this architecture.
    /// ARM64 TTBR1 supplies the high bits independently of bit 47.
    /// </summary>
#if ARCH_ARM64
    public const ulong KernelSpaceStart = 0xFFFF000000000000UL;
#else
    public const ulong KernelSpaceStart = 0xFFFF800000000000UL;
#endif

    /// <summary>
    /// Bits that are sign-extended in a 48-bit canonical virtual address (bits [63:48]).
    /// A higher-half (kernel) address has all of them set: <c>(addr &amp; mask) == mask</c>.
    /// </summary>
    public const ulong KernelSpaceCanonicalMask = 0xFFFF000000000000UL;

    /// <summary>
    /// Base of the kernel-image window (top 2 GiB of the canonical higher half, matching the
    /// linker scripts); addresses at or above it are kernel-image mappings, not HHDM aliases.
    /// </summary>
    public const ulong KernelImageWindow = 0xFFFFFFFF80000000UL;

    /// <summary>
    /// Limine's higher-half direct map offset: a physical address plus it is
    /// the kernel's virtual alias of the same bytes.
    /// <see cref="PageAllocator.DefaultHhdmOffset"/> without a bootloader
    /// response. Any context; allocation-free.
    /// </summary>
    public static unsafe ulong HhdmOffset => Limine.HHDM.Response != null ? Limine.HHDM.Response->Offset : PageAllocator.DefaultHhdmOffset;
}
