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

## Build with Newlib

Newlib lets a static, single-threaded C program use a standard `main`, formatted console output, heap allocation, file I/O, and normal C process exit. Cosmos supplies the startup code, a 1 MiB heap arena, and the syscall bridge. Newlib's `gettimeofday` and `time` use `cosmos_get_wall_clock()`, which returns the kernel's UTC clock in microseconds since the Unix epoch or `-EIO` when the kernel clock is uninitialized. Use a monotonic clock for elapsed time.

Use absolute UTF-8 paths within a mounted Cosmos filesystem. Open modes support reading, writing, updating, and exclusive creation. For example, use `fopen(path, "rb")` to read an ISO file, or `fopen(path, "w")` to create or truncate a regular file on a writable mount. Read-only mounts reject write modes with `EROFS`. The port also supports descriptor reads, writes, seeks, and close. Append mode returns `ENOTSUP`. Descriptor metadata and thread support remain outside the supported surface.

First build a kernel that generates `cosmos_syscalls.h` and references the common syscall package. The Userland test kernel works for this and builds its freestanding fixtures without a sysroot. The same generated header can build the port for both targets.

From the Cosmos checkout, run the following with Bash, GNU Make, Clang, LLD, LLVM binutils, `patch`, and `sha256sum` on `PATH`. Use a checkout path without spaces for the upstream Newlib build. The script downloads and checks the pinned Newlib source archive. Set `COSMOS_NEWLIB_ARCHIVE` to use a local copy of that archive.

```sh
bash src/Cosmos.Userland.Newlib/build.sh x64 /path/to/cosmos_syscalls.h
bash src/Cosmos.Userland.Newlib/build.sh arm64 /path/to/cosmos_syscalls.h
```

ARM64 needs a bare-metal compiler builtins archive for the floating-point conversions used by `printf`. The script uses Clang's target compiler-rt archive if installed. If the Clang installation does not include it, build it from a matching [LLVM source checkout](https://github.com/llvm/llvm-project) using CMake and Ninja.

```sh
cmake -G Ninja -S /path/to/llvm-project/compiler-rt/lib/builtins -B arm64-builtins \
  -DCMAKE_SYSTEM_NAME=Generic -DCMAKE_BUILD_TYPE=Release \
  -DCMAKE_C_COMPILER=clang -DCMAKE_CXX_COMPILER=clang++ -DCMAKE_ASM_COMPILER=clang \
  -DCMAKE_C_COMPILER_TARGET=aarch64-none-elf -DCMAKE_CXX_COMPILER_TARGET=aarch64-none-elf \
  -DCMAKE_ASM_COMPILER_TARGET=aarch64-none-elf -DCMAKE_AR=llvm-ar -DCMAKE_RANLIB=llvm-ranlib \
  -DCOMPILER_RT_DEFAULT_TARGET_ONLY=ON -DCOMPILER_RT_BAREMETAL_BUILD=ON \
  -DCOMPILER_RT_BUILTINS_ENABLE_PIC=OFF -DCOMPILER_RT_BUILD_CRT=OFF
cmake --build arm64-builtins
export COSMOS_NEWLIB_BUILTINS="$PWD/arm64-builtins/lib/generic/libclang_rt.builtins-aarch64.a"
bash src/Cosmos.Userland.Newlib/build.sh arm64 /path/to/cosmos_syscalls.h
```

After building both sysroots, pack the runtime into the Cosmos local NuGet feed. Supply the license from the LLVM compiler-rt source used to build the bundled archive.

```sh
dotnet pack src/Cosmos.Userland.Newlib/Cosmos.Userland.Newlib.csproj -c Release \
  -p:CosmosNewlibCompilerRtLicense=/path/to/llvm-project/compiler-rt/LICENSE.TXT
```

The package lands in `artifacts/package/release/` and uses the Cosmos SDK version from the checkout. Add that feed to the consumer's NuGet configuration and reference `Cosmos.Userland.Newlib` at the same version as `Cosmos.Sdk`. NuGet imports the build targets, which select the bundled headers and libraries from `CosmosArch`.

```xml
<PropertyGroup>
  <CosmosNewlibExecutableName>hello</CosmosNewlibExecutableName>
</PropertyGroup>
<ItemGroup>
  <PackageReference Include="Cosmos.Userland.Newlib" Version="YOUR_COSMOS_VERSION" PrivateAssets="all" />
  <CosmosNewlibSource Include="hello.c" />
</ItemGroup>
<Target Name="PackageHello" BeforeTargets="CollectCosmosIsoFiles" DependsOnTargets="BuildCosmosNewlibProgram">
  <ItemGroup>
    <CosmosIsoFile Include="$(CosmosNewlibExecutable)" IsoPath="userland/hello.elf" />
  </ItemGroup>
</Target>
```

Register `CommonSyscalls` and launch the ELF as shown above. For multiple C translation units, add each source with a unique base filename. Use `CosmosNewlibInput` for project headers that should trigger a rebuild.

## Extend and test

Use the generated `cosmos_*` wrappers for the common calls and check their return values for negative syscall errors. To add a kernel-specific call, [declare and register it in the kernel](syscalls.md), rebuild the kernel to regenerate the header, then rebuild the user executable.

From a configured Cosmos checkout, run the Userland suite on either target.

```sh
make test KERNEL=Userland ARCH=x64
make test KERNEL=Userland ARCH=arm64
```

The suite builds `hello.elf` and `fault.elf` from C with the kernel's generated header available, writes both files to a FAT volume on a QEMU virtio disk, and remounts it read-only. It checks two consecutive successful launches, verifies page reclamation after each process, then launches the hello program again after the faulting program exits.

To include the Newlib fixture, pack `Cosmos.Userland.Newlib` into the local feed and set `CosmosTestNewlib=true` in the environment before running the suite. The fixture checks file creation, truncation, exclusive open, reads through EOF, seeking, and errors on read-only mounts. It also checks arguments and environment, C constructor and exit handling, console I/O, allocation and recovery after `ENOMEM`, and release of process resources across repeated launches.
