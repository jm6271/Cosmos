// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Kernel.SystemCall;

/// <summary>Declares a native user-mode syscall and its optional name in the C ABI.</summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class SystemCallAttribute(ulong number, string? name = null) : Attribute
{
    public ulong Number { get; } = number;
    public string? Name { get; } = name;
}
