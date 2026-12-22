// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.Core.Scheduler;
using SpinLock = Cosmos.Kernel.Core.Scheduler.SpinLock;

namespace Cosmos.Kernel.Core.Memory;

/// <summary>
/// Serializes pager and device-mapper access to the live tables. A holder can
/// allocate table pages, so this lock precedes the allocator lock.
/// </summary>
internal static class PageTableLock
{
    private static SpinLock s_lock;

    public static IrqLockScope Acquire() => s_lock.AcquireIrqSafe();
}
