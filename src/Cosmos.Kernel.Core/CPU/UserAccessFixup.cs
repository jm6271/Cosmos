// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.Core.Scheduler;

namespace Cosmos.Kernel.Core.CPU;

/// <summary>
/// A thread may arm one recovery for an intentional kernel access to user memory.
/// The access routine supplies the exact instruction, accessed range and resume label.
/// It clears the fixup after a successful access. A matching fault consumes it.
/// </summary>
internal readonly record struct UserAccessFixup(ulong Instruction, ulong Address, ulong Length, ulong Resume)
{
    internal static bool TryRecover(ulong address, ref ulong instruction)
    {
        if (SchedulerManager.CurrentCpuState?.CurrentThread is not { } thread)
        {
            return false;
        }

        UserAccessFixup fixup = thread.AccessFixup;
        if (fixup.Resume == 0 || fixup.Instruction != instruction || address < fixup.Address ||
            address - fixup.Address >= fixup.Length)
        {
            return false;
        }

        thread.AccessFixup = default;
        instruction = fixup.Resume;
        return true;
    }
}
