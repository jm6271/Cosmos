using System.Runtime.InteropServices;
using Cosmos.Kernel.Core.CPU;

namespace Cosmos.Kernel.Core.Bridge;

/// <summary>
/// Native entry point invoked from the architecture-specific IRQ assembly stubs.
/// Routes saved syscall frames and interrupt frames to their respective handlers.
/// </summary>
internal static unsafe class IrqNative
{
    [UnmanagedCallersOnly(EntryPoint = "__managed__irq")]
    public static void Handler(IRQContext* ctx)
    {
        if (!UserSyscall.TryDispatch(ref *ctx))
        {
            InterruptManager.Dispatch(ref *ctx);
        }
    }
}
