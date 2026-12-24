# Running native user programs

Cosmos can load a static, little-endian ELF64 executable from a mounted filesystem. It runs in its own address space at ring 3 on x64 or EL0 on ARM64. Build the executable for the same architecture as the kernel and use the Cosmos syscall ABI for I/O and exit.

## Build the executable

Follow the [syscall declaration guide](syscalls.md) to reference the syscall packages and set `CosmosGenerateSyscallHeader` to `true` in your kernel project. Reference `Cosmos.Kernel.SystemCall.Common` so the generated `cosmos_syscalls.h` includes `cosmos_write` and `cosmos_exit`. Build the kernel to generate the header. The SDK writes it to the project's intermediate output directory unless you set `CosmosSyscallHeaderPath`.

Save this program as `hello.c`.

```c
#include "cosmos_syscalls.h"

#if defined(__x86_64__)
__attribute__((force_align_arg_pointer))
#endif
_Noreturn void _start(void)
{
    static const char message[] = "Hello from userland!\n";
    int64_t written = cosmos_write(1, message, sizeof(message) - 1);
    cosmos_exit(written == (int64_t)(sizeof(message) - 1) ? 0 : 1);
    __builtin_trap();
}
```

Use the Clang and LLD from the Cosmos toolchain. Set `header_dir` to the directory containing the generated header and select the target pair for your kernel.

| Kernel | Clang target | LLD emulation |
| --- | --- | --- |
| x64 | `x86_64-none-elf` | `elf_x86_64` |
| ARM64 | `aarch64-none-elf` | `aarch64elf` |

```sh
header_dir=/path/to/generated/header/directory
target=x86_64-none-elf
emulation=elf_x86_64

clang --target="$target" -std=c11 -O2 -ffreestanding -fno-pic -fno-pie \
  -fno-stack-protector -I "$header_dir" -c hello.c -o hello.o
ld.lld -m "$emulation" -nostdlib -static --entry=_start \
  -z noexecstack -z max-page-size=0x1000 -z separate-loadable-segments \
  hello.o -o hello.elf
```

The loader accepts `ET_EXEC` files whose load segments occupy distinct pages. Writable segments and the stack must be non-executable. Programs provide their own entry point and use the generated header for system calls.

## Launch the executable

Copy `hello.elf` to a filesystem Cosmos can mount. For example, put it in the root of a FAT volume and [mount that volume](filesystem.md) at `/mnt`. In your kernel startup code, register the common handlers once and launch the program by its VFS path.

```csharp
using Cosmos.Kernel.System.Processes;
using Cosmos.Kernel.SystemCall.Common;

CommonSyscalls.Register();

if (!ExecutableProcess.TryStart("/mnt/hello.elf", out var process))
{
    throw new InvalidOperationException("Could not start hello.elf");
}

if (!process.WaitForExit(5000, out int status) || status != 0)
{
    throw new InvalidOperationException("hello.elf did not exit successfully");
}
```

The program writes to standard output on the kernel console. A successful `WaitForExit` returns the exit status after the kernel has reclaimed the process resources. `TryStart` also accepts arguments and environment entries. The initial stack holds `argc`, `argv`, the environment and the auxiliary vector. Cosmos supplies the executable path as `argv[0]`.

## Extend and test

Use the generated `cosmos_*` wrappers for the common calls and check their return values for negative syscall errors. To add a kernel-specific call, [declare and register it in the kernel](syscalls.md), rebuild the kernel to regenerate the header, then rebuild the user executable.

From a configured Cosmos checkout, run the Userland suite on either target.

```sh
make test KERNEL=Userland ARCH=x64
make test KERNEL=Userland ARCH=arm64
```

The suite builds `hello.elf` and `fault.elf` from C with the kernel's generated header available, writes both files to a FAT volume on a QEMU virtio disk, and remounts it read-only. It checks two consecutive successful launches, verifies page reclamation after each process, then launches the hello program again after the faulting program exits.
