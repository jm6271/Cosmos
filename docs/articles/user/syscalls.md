# Declaring user-mode system calls

Add `Cosmos.Kernel.SystemCall` as a package reference and `Cosmos.Kernel.SystemCall.SourceGenerator` as a build-time package reference in your C# kernel. Use the version that matches your Cosmos SDK.

```xml
<PropertyGroup>
  <CosmosGenerateSyscallHeader>true</CosmosGenerateSyscallHeader>
</PropertyGroup>
<ItemGroup>
  <PackageReference Include="Cosmos.Kernel.SystemCall" Version="YOUR_COSMOS_VERSION" />
  <PackageReference Include="Cosmos.Kernel.SystemCall.SourceGenerator" Version="YOUR_COSMOS_VERSION" PrivateAssets="all" />
</ItemGroup>
```

Declare a static partial method and supply its implementation in a top-level, non-generic partial class. Numbers below `0x10000` belong to Cosmos. The method name becomes the snake_case C name by default. Supply a lowercase ASCII name in the attribute to keep that name stable if you rename the C# handler.

```csharp
using Cosmos.Kernel.SystemCall;

internal static partial class MySyscalls
{
    [SystemCall(SyscallNumbers.FirstExtension, "read_value")]
    private static partial long ReadValue(UserPointer<int> source);

    private static partial long ReadValue(UserPointer<int> source) =>
        !source.TryRead(out int value) ? SyscallError.BadAddress :
        value < 0 ? SyscallError.InvalidArgument : value;
}
```

Call `Cosmos.Kernel.SystemCall.Generated.Syscalls.Register()` once during kernel startup before running user programs. The generated class also exposes an ID for each call declared in your project, such as `Syscalls.read_value`. For the optional standard calls, reference `Cosmos.Kernel.SystemCall.Common` and call `CommonSyscalls.Register()` too.

An optional first `SyscallContext` parameter gives a handler access to the calling thread and process. It uses no argument registers. The argument limit is six registers.

- Fixed-width and native-sized signed and unsigned integers, and enums with those underlying types, occupy one register each. The adapter uses their declared width.
- `UserPointer<T>` consumes one address register. `UserMemory<T>` consumes an address followed by an element count. Counts greater than `int.MaxValue` return `EINVAL`. Use checked copies and report `EFAULT` if a copy fails.
- A `void` handler returns zero to user mode. Integer and enum results use the 64-bit ABI result. Return a negative `SyscallError` value from a signed handler to report an error. An unsigned result above `long.MaxValue` returns `EOVERFLOW`.

With `CosmosGenerateSyscallHeader` enabled, building the kernel writes `cosmos_syscalls.h` under its intermediate output directory. Set `CosmosSyscallHeaderPath` to choose a different destination. Add the header's directory to your user program's C include path.

```c
#include "cosmos_syscalls.h"

int64_t read_value(const int32_t *source)
{
    return cosmos_read_value(source);
}
```

The same header works for x64 and ARM64. It provides `COSMOS_SYS_*` number macros and `cosmos_*` inline functions that return the signed 64-bit syscall result. It includes declarations from referenced syscall assemblies, including the common calls when the common package is referenced. Registration still controls which calls the running kernel accepts.

See the [syscall ABI](../dev/syscalls.md) for the register layout, common calls, and user memory rules.
