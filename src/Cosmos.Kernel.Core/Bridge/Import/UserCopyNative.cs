// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Runtime.InteropServices;

namespace Cosmos.Kernel.Core.Bridge;

internal static unsafe partial class UserCopyNative
{
    [LibraryImport("*", EntryPoint = "_native_user_copy_labels")]
    [SuppressGCTransition]
    internal static partial void GetLabels(ulong* read, ulong* write, ulong* resume);

    [LibraryImport("*", EntryPoint = "_native_copy_user")]
    [SuppressGCTransition]
    internal static partial int Copy(ulong userAddress, byte* kernelBuffer, nuint length, int write);
}
