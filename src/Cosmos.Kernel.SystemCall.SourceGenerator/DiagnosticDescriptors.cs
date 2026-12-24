// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Microsoft.CodeAnalysis;

namespace Cosmos.Kernel.SystemCall.SourceGenerator;

internal static class DiagnosticDescriptors
{
    internal static readonly DiagnosticDescriptor DuplicateNumber = Error("COSMOSSYS001", "Duplicate syscall number",
        "Syscall number {0} is declared more than once");
    internal static readonly DiagnosticDescriptor ReservedNumber = Error("COSMOSSYS002", "Reserved syscall number",
        "Syscall number {0} is reserved by Cosmos; extensions start at {1}");
    internal static readonly DiagnosticDescriptor UnsupportedType = Error("COSMOSSYS003", "Unsupported syscall type",
        "Syscall '{0}' cannot use type '{1}' for {2}");
    internal static readonly DiagnosticDescriptor InvalidMethod = Error("COSMOSSYS004", "Invalid syscall method",
        "Syscall '{0}' must be a static, implemented partial method in a non-generic top-level partial class and use by-value parameters and return");
    internal static readonly DiagnosticDescriptor TooManyArguments = Error("COSMOSSYS005", "Too many syscall arguments",
        "Syscall '{0}' uses {1} argument registers; the ABI supports six");
    internal static readonly DiagnosticDescriptor InvalidName = Error("COSMOSSYS006", "Invalid or duplicate syscall name",
        "C syscall name '{0}' must be unique and use lowercase ASCII letters, digits and underscores, starting with a letter");

    private static DiagnosticDescriptor Error(string id, string title, string message) =>
        new(id, title, message, "Cosmos.SystemCall", DiagnosticSeverity.Error, isEnabledByDefault: true);
}
