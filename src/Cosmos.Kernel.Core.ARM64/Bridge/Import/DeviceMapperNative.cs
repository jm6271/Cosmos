using System.Runtime.InteropServices;

namespace Cosmos.Kernel.Core.ARM64.Bridge;

internal static partial class DeviceMapperNative
{
    [LibraryImport("*", EntryPoint = "_native_arm64_read_ttbr0_el1")]
    [SuppressGCTransition]
    public static partial ulong ReadTtbr0();

    [LibraryImport("*", EntryPoint = "_native_arm64_switch_ttbr0_el1")]
    [SuppressGCTransition]
    public static partial void SwitchTtbr0(ulong value);

    [LibraryImport("*", EntryPoint = "_native_arm64_read_ttbr1_el1")]
    [SuppressGCTransition]
    public static partial ulong ReadTtbr1();

    [LibraryImport("*", EntryPoint = "_native_arm64_read_tcr_el1")]
    [SuppressGCTransition]
    public static partial ulong ReadTcr();

    [LibraryImport("*", EntryPoint = "_native_arm64_read_mair_el1")]
    [SuppressGCTransition]
    public static partial ulong ReadMair();

    [LibraryImport("*", EntryPoint = "_native_arm64_tlbi_vale1")]
    [SuppressGCTransition]
    public static partial void FlushTlb(ulong vaShifted);

    /// <summary>
    /// Invalidate the EL1 translation regime on inner-shareable CPUs.
    /// </summary>
    [LibraryImport("*", EntryPoint = "_native_arm64_tlbi_all")]
    [SuppressGCTransition]
    public static partial void FlushAllTlb();

    [LibraryImport("*", EntryPoint = "_native_arm64_va_to_pa")]
    [SuppressGCTransition]
    public static partial ulong VirtToPhys(ulong va);

    [LibraryImport("*", EntryPoint = "_native_arm64_spare_l2_table_addr")]
    [SuppressGCTransition]
    public static partial ulong GetSpareL2TableAddr();

    [LibraryImport("*", EntryPoint = "_native_arm64_dsb_isb")]
    [SuppressGCTransition]
    public static partial void DsbIsb();

    /// <summary>
    /// Publish a modified descriptor's cache line to the point of coherency.
    /// </summary>
    [LibraryImport("*", EntryPoint = "_native_arm64_dc_civac")]
    [SuppressGCTransition]
    public static partial void CleanCacheLine(ulong address);

    [LibraryImport("*", EntryPoint = "_native_arm64_sync_user_code_page")]
    [SuppressGCTransition]
    public static partial void SyncUserCodePage(ulong kernelAlias);
}
