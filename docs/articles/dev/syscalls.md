# Cosmos user-mode syscall ABI

Cosmos uses the Linux register conventions on x64 and ARM64. The numbers and argument meanings belong to Cosmos and are identical on both architectures.

| | x64 | ARM64 |
| --- | --- | --- |
| Entry instruction | `syscall` | `svc #0` |
| Call number | `rax` | `x8` |
| Arguments 0–5 | `rdi`, `rsi`, `rdx`, `r10`, `r8`, `r9` | `x0`–`x5` |
| Result | `rax` | `x0` |
| Additional clobbers | `rcx`, `r11` | None |

Arguments occupy 64-bit registers. Unused arguments should be zero. Signed arguments use two's complement and the documented width. Success returns a nonnegative 64-bit value. Errors are negative errno values, so `-38` is `ENOSYS` and `-14` is `EFAULT`. User condition flags and the supported floating-point and SIMD state are restored. x64 uses `iretq` with kernel-selected user selectors and validated lower-half return addresses. ARM64 uses `eret` to EL0.

## Registration

Numbers `0x0000`–`0xffff` are reserved for Cosmos. Kernel extensions start at `0x10000`. Use the [syscall source generator](../user/syscalls.md) to register typed handlers and produce their C wrappers. `SyscallDispatcher.Register` also accepts raw handlers in the extension range. Every unregistered number returns `ENOSYS`.

Reference `Cosmos.Kernel.SystemCall.Common` and call `CommonSyscalls.Register()` to install the generated handlers in the table below. A kernel can reference only `Cosmos.Kernel.SystemCall` and register its own extension handlers. Duplicate numbers fail registration.

Handlers execute on the calling thread's kernel stack with scheduling interrupts enabled. `SyscallContext` provides checked process and thread operations. A request to exit takes effect as the handler unwinds, and a process-wide exit also requests exit for its other threads. A handler that can wait indefinitely must observe `SyscallContext.IsExitRequested` and unwind when it is set. The context's own `Sleep` wakes early on exit.

## User buffers

`SyscallContext.GetMemory<T>` produces a bounded `UserMemory<T>` for array data. `GetPointer<T>` produces a `UserPointer<T>` for one unmanaged value. The `TryRead` and `TryWrite` methods perform checked copies. Report `EFAULT` on failure. The checks reject kernel addresses, wrapping ranges, unmapped pages, device memory, and writes to read-only pages. For an empty buffer the address is ignored.

Validate the full buffer using `IsReadable` or `IsWritable` before I/O when the handler can consume only a prefix. A later copy checks the mappings again, so a sibling that unmaps or protects a buffer during I/O causes `EFAULT` when the affected bytes are copied. The kernel serializes each copy with page-table changes and uses native fault recovery for the access itself. x64 enables SMAP and SMEP on CPUs with those features. ARM64 uses EL0-permission loads and stores and enables PAN when supported.

## Common calls

| Number | Call | Arguments and result |
| --- | --- | --- |
| 0 | `exit` | `status` in the low signed 32 bits. Ends the process and all its threads. |
| 1 | `write` | `fd, buffer, length`. Returns the number of bytes written. |
| 2 | `read` | `fd, buffer, length`. Returns the number of bytes read, or zero at EOF. Console input returns `EAGAIN` when the session has no queued text input. |
| 3 | `open` | `path, path_length, flags, mode`. Reads an absolute UTF-8 path of 1–4096 bytes without a terminator. Access flags are 0 for read, 1 for write and 2 for read/write. Optional flags are `0x40` create, `0x80` exclusive create, `0x200` truncate and `0x400` append. Append moves the file position to the end before each write. The creation mode uses the low nine permission bits. Returns a descriptor. |
| 4 | `close` | `fd`. Releases the descriptor and returns zero. |
| 5 | `seek` | `fd, signed_offset, origin`. Origins 0, 1 and 2 select the start, current position and end. Returns the new byte offset. Console descriptors return `ESPIPE`. |
| 6 | `mmap` | `length, protection`. Returns the base of a zero-filled anonymous mapping. Protection is 1 for read, 3 for read/write or 5 for read/execute. |
| 7 | `munmap` | `page_aligned_address, length`. Removes mapped pages within one anonymous mapping and returns zero. |
| 8 | `yield` | No arguments. Gives another runnable thread a chance to execute and returns zero. |
| 9 | `sleep` | `milliseconds`, an unsigned 32-bit duration. Zero yields. Returns zero. |
| 10 | `thread_create` | `entry, argument, stack_length`. Starts an entry stub with a new guarded stack and `argument` in `rdi` or `x0`. Returns the thread ID. |
| 11 | `thread_exit` | `status` in the low signed 32 bits. Ends the calling thread. If it is the last thread, its status becomes the process status. |
| 12 | `get_wall_clock` | No arguments. Returns the kernel's UTC clock in microseconds since the Unix epoch, or `EIO` when the kernel clock is uninitialized. |

Each process starts with descriptor 0 for console input and descriptors 1 and 2 for console output. The table has 64 entries. Open file descriptors hold VFS handles with independent file positions. Reads and writes accept lengths up to `INT_MAX` and transfer at most 64 KiB per call. Console output accepts UTF-8 across calls.

Mapping and stack lengths are rounded up to whole 4 KiB pages. Page zero and the gaps between reservations remain unmapped. A thread entry point must be executable, and ARM64 requires four-byte alignment. `thread_create` enters with a 16-byte-aligned stack and no return address. The entry stub must terminate with `thread_exit` or `exit`.

Successful `exit` and `thread_exit` calls have no return to user mode. The kernel makes the process status visible after the scheduler has reclaimed the stacks and address space and closed any remaining descriptors.
