# Cosmos Gen3 userland implementation plan

An independently built, static ELF64 program runs in its own address space at x64 ring 3 or ARM64 EL0. Cosmos loads it through the VFS, schedules its native thread, dispatches its system calls through generated code, and reclaims the process when it exits. The first program prints `Hello from userland!` and exits with status 0. [Epic #3271](https://github.com/CosmosOS/Cosmos/issues/3271)

## Delivery sequence

Start with the existing pager draft. All ten attached issues are open. The draft is also open and GitHub reports merge conflicts with `gen3`. Coordinate the rebase and the ownership of isolated address spaces with the existing contributors. Use the current `gen3` as the integration baseline and aim for one or two focused PRs per phase, with the existing suites green. [Phase breakdown](https://github.com/CosmosOS/Cosmos/issues/3271#issuecomment-6415281304) · [Pager draft #3329](https://github.com/CosmosOS/Cosmos/pull/3329) · [Contributor coordination](https://github.com/CosmosOS/Cosmos/issues/3271#issuecomment-7908932596)

| Phase | Sub-issue | Prerequisites |
| --- | --- | --- |
| 1a | [#3350 Pager API and backends](https://github.com/CosmosOS/Cosmos/issues/3350) | Reconcile draft #3329 with current `gen3`. |
| 1b | [#3351 ARM64 higher-half kernel memory](https://github.com/CosmosOS/Cosmos/issues/3351) | Merge 1a. The DMA and firmware audit can start during the rebase. |
| 1c | [#3352 Isolated address spaces](https://github.com/CosmosOS/Cosmos/issues/3352) | Start the x64 backend after 1a. ARM64 integration also needs 1b. |
| 2 | [#3353 User-mode entry and faults](https://github.com/CosmosOS/Cosmos/issues/3353) | 1c and [#3348](https://github.com/CosmosOS/Cosmos/issues/3348) for ARM64 exception stacks. Coordinate x64 per-CPU entry with [#3338](https://github.com/CosmosOS/Cosmos/issues/3338). |
| 3 | [#3354 Native user threads and processes](https://github.com/CosmosOS/Cosmos/issues/3354) | 1c and 2. |
| 4a | [#3355 Syscall ABI, entry and dispatch](https://github.com/CosmosOS/Cosmos/issues/3355) | 2 and 3 for runtime integration. Document the ABI and establish the package contracts early. |
| 4b | [#3356 Initial syscall handlers](https://github.com/CosmosOS/Cosmos/issues/3356) | 4a. Use 1c for mappings and 3 for thread and process operations. |
| 5 | [#3357 Syscall source generator](https://github.com/CosmosOS/Cosmos/issues/3357) | 4a for the generator contract. Develop alongside 4b and finish by migrating the common handlers. |
| 6 | [#3358 Static ELF64 loader](https://github.com/CosmosOS/Cosmos/issues/3358) | Start the host-tested parser immediately. Filesystem launch integration needs 3. The first real program also needs 4b and 5. |
| 7 | [#3359 First program and CI](https://github.com/CosmosOS/Cosmos/issues/3359) | 4b, 5 and 6. |

## Phase acceptance criteria

### 1a. Land the pager API and shared-table backends

- Rebase #3329 and resolve the formatting failure. Recheck its `MemoryBlock` and `PageAllocator` cleanup against current callers and allocator changes. Preserve the current `VirtualToPhysical` handling of higher-half direct-map aliases and kernel-image addresses.
- Land `Pager.Create/Add/Commit/Translate` and `IPagerBackend` in `Cosmos.Kernel.Core/Memory`, with backend registration in each platform initializer. Verify that pager and device-mapper edits to the live tables use the same synchronization and that page-size changes invalidate affected translations.
- Merge when the pager cases in `Cosmos.Kernel.Tests.Memory` and all existing suites pass on both architectures. At this stage descriptors are views of the shared kernel tables. [#3350](https://github.com/CosmosOS/Cosmos/issues/3350) · [Draft memory test results](https://github.com/CosmosOS/Cosmos/pull/3329#issuecomment-6203110298)

### 1b. Move ARM64 allocator memory into the higher half

- Return higher-half direct-map addresses for ARM64 allocator pages and retain the shared virtual-to-physical conversion. Audit device mappings, GIC/ITS/LPI addresses, driver DMA, GC stack scanning and UEFI RTC access. Choose how firmware runtime services will retain their required mappings before making TTBR0 process-owned.
- Prove that an allocator page and a managed object sit in the higher half and translate correctly. Run collection and a virtio-blk read with TTBR0 walks disabled for the test, then run the full ARM64 regression suite. [#3351](https://github.com/CosmosOS/Cosmos/issues/3351)

### 1c. Add private roots and address-space lifetime

- Add private user roots, permission queries and changes, unmap, user virtual-range allocation with page zero reserved and guard pages, activation, and teardown. Share the supervisor-only kernel half through x64's upper PML4 entries and ARM64's TTBR1. Ensure kernel mappings added after process creation remain visible and track which frames a process owns or borrows.
- Finish TLB invalidation before returning frames to the allocator. Coordinate with the SMP epic so a space can be live on multiple CPUs only once cross-CPU invalidation and teardown synchronization are in place.
- On both architectures verify shared kernel translations, isolation at the same user virtual address, unmap and protect behavior, activation round trips, and recovery of owned frames and page tables after destroy. This covers the teardown from #3302. [#3352](https://github.com/CosmosOS/Cosmos/issues/3352) · [#3302](https://github.com/CosmosOS/Cosmos/issues/3302) · [SMP epic #3336](https://github.com/CosmosOS/Cosmos/issues/3336)

### 2. Run a user-mode stub and contain faults

- Add the x64 kernel-owned GDT, user segments, per-CPU TSS and exception stacks. Return to ring 3 through the architecture's interrupt-return path and set the incoming thread's kernel stack for transitions. Reconcile GS handling with #3338.
- Give ARM64 a kernel-owned `SP_EL1` before lower-EL exceptions can arrive. Add the EL0 return path and save lower-EL user context on a kernel stack. Route user faults to thread termination and keep ordinary kernel fault handling. Provide the fault recovery hook that the syscall copy helpers will use.
- Start `Cosmos.Kernel.Tests.Userland` with hand-built user stubs. Verify a timer tick can preempt a user thread, and that an invalid opcode, privileged instruction or prohibited memory access terminates the thread while the kernel continues. [#3353](https://github.com/CosmosOS/Cosmos/issues/3353) · [#3348](https://github.com/CosmosOS/Cosmos/issues/3348)

### 3. Extend the current scheduler with processes

- Reuse `SchedulerThread`, which already supports kernel threads without a `System.Threading.Thread`. Add process association, distinct user and kernel stacks, a user entry context, and exit status. Add the Core process object, thread membership, lifecycle states, bounded `WaitForExit`, and a place for the later handle table.
- Switch address spaces and kernel entry stacks with scheduler context. Remove exiting threads from the run queues, switch away, and reclaim their stacks and address space from a reaper after execution has stopped. Have the kernel GC scan only the applicable kernel-side state for a user thread.
- Verify two threads in one process both run, two processes see distinct memory at the same address, exit status is visible, and the space is reclaimed. Keep Threading and GarbageCollector suites green, including a collection with a user process running. This covers the lifecycle portion of #3303. [#3354](https://github.com/CosmosOS/Cosmos/issues/3354) · [#3303](https://github.com/CosmosOS/Cosmos/issues/3303)

### 4a. Establish the syscall ABI and dispatch path

- Document the Linux register convention, Cosmos-owned syscall numbering, result and error encoding, clobbers and exit semantics in `docs/articles/dev/syscalls.md`. Implement x64 `syscall` entry and safe return, ARM64 `svc` entry and `eret`, and one preemptible dispatcher with `ENOSYS` for an unknown number. Keep architecture entry mechanics in Core/Native and expose shared syscall types and services through `SystemCall`.
- Validate the entire user address range and access direction. Route all accesses through checked copy helpers that return `EFAULT` when access fails, including when mappings change during the operation. Use `UserMemory<T>` for bounded buffers, `UserPointer<T>` for individual values, and supported CPU protections.
- Exercise the path with `debug_echo`, invalid and cross-page buffers, register preservation, unknown call numbers, and preemption during a handler on both targets. [#3355](https://github.com/CosmosOS/Cosmos/issues/3355)

### 4b. Implement the optional common handlers

- Put the standard handlers in the optional `SystemCall.Common` package and register them explicitly. Back per-process handles with the existing System console and VFS APIs, including console descriptors 0, 1 and 2. Implement `exit` and `write` first to unblock the first program, then `read`, `open`, `close`, `seek`, anonymous `mmap`/`munmap`, `yield`, `sleep`, `thread_create` and `thread_exit`.
- Verify valid and invalid arguments for each call, descriptor and mapping cleanup on process exit, VFS I/O, scheduler behavior and visible exit status. Exercise a kernel that omits the common handlers and supplies its own. [#3356](https://github.com/CosmosOS/Cosmos/issues/3356) · [Package direction](https://github.com/CosmosOS/Cosmos/issues/3355#issuecomment-7072727738)

### 5. Generate the kernel and C sides from one declaration

- Build `SystemCall.SourceGenerator` using the existing Roslyn generator and SDK packaging patterns. In the consuming kernel, generate IDs, argument decoding, error and return conversion, and dispatch registration from attributed declarations. Diagnose duplicate numbers, kernel extensions claiming numbers reserved for Cosmos, unsupported types, wrong method shape and more than six arguments.
- Have an SDK build target produce `cosmos_syscalls.h` from the same ABI definitions for both architectures. Migrate the common handlers to generated declarations. Verify compilation from packaged references, deterministic outputs, diagnostics, and a syscall declared in the test kernel that works end to end on each target. [#3357](https://github.com/CosmosOS/Cosmos/issues/3357)

### 6. Load and launch static ELF64 executables

- Start with a host-tested parser for little-endian `ET_EXEC` files for the running architecture. Validate header bounds, segment ranges and alignment, entry in executable memory, and page overlap. Load `PT_LOAD`, zero-fill BSS, and reject load segments that request both write and execute access. Map the initial stack writable and non-executable. Reject images that request an executable stack via `PT_GNU_STACK` or require an interpreter.
- Add a System-layer start-by-path API over the VFS with format selection by magic number. Build the aligned initial stack with arguments, environment, auxiliary vector and a guard page. Start the first user thread at `e_entry` after the image is ready, and release all partially allocated resources on failure.
- Cover malformed and wrong-architecture files, writable-executable segments, and executable-stack requests in host tests. Test segment permissions, BSS, the initial stack and rollback on both architectures. Keep the format-selection boundary available for the later WASM executor. [#3358](https://github.com/CosmosOS/Cosmos/issues/3358) · [WASM epic #3306](https://github.com/CosmosOS/Cosmos/issues/3306)

### 7. Put the complete filesystem-to-userspace path in CI

- Use the existing Clang/LLD cross-toolchain to build a freestanding static C ELF per architecture, with a custom `_start` and the generated C header. Put it on a test volume available through VFS on both targets. Use the Fat/File test setup as the starting point for the disk profile and fixture.
- Register Userland in `.github/workflows/kernel-tests.yml` for both architectures and verify `make test KERNEL=Userland ARCH=x64` and `make test KERNEL=Userland ARCH=arm64`. Document how to build, launch and extend a program in `docs/articles/user/userland.md`.
- Close the epic when CI shows a file-backed ELF entering user mode, returning successfully from `write` through the generated dispatcher, then exiting with code 0. Require two consecutive runs, recovery of process resources, and continued kernel execution after a separate faulting program. [#3359](https://github.com/CosmosOS/Cosmos/issues/3359) · [#3271 definition of done](https://github.com/CosmosOS/Cosmos/issues/3271)

## Implementation decisions

| Decision | Implementation |
| --- | --- |
| Syscall numbering and semantics | Cosmos owns the syscall numbers and reserves a range for the common calls. Kernels assign custom calls above that range. Both architectures use Linux register conventions and return errors as negative values. Phase 4a defines and documents the numeric boundaries and ABI details. [Epic decisions](https://github.com/CosmosOS/Cosmos/issues/3271#issuecomment-6415281304) |
| Optional syscall packages | `SystemCall` provides shared types and services. Cosmos ships common handlers through the opt-in `SystemCall.Common` package. `SystemCall.SourceGenerator` supplies the consuming-kernel analyzer and generation so kernels can define their own handlers. Use `UserMemory<T>` for bounded buffers and `UserPointer<T>` for individual values. [Package split](https://github.com/CosmosOS/Cosmos/issues/3355#issuecomment-7072727738) · [User memory type](https://github.com/CosmosOS/Cosmos/issues/3357#issuecomment-6415394947) |
| Initial executable policy | Enforce W^X from the first release. Reject writable-executable load segments and executable-stack requests. The first release targets static non-PIE native ELF. Dynamic linking, TLS, signals, WASM and a managed application runtime are follow-up work. [Epic decisions](https://github.com/CosmosOS/Cosmos/issues/3271#issuecomment-6415281304) · [Loader scope](https://github.com/CosmosOS/Cosmos/issues/3358) |

Repository references were checked against local Cosmos commit `e6170363`. The merge sequence and phase gates are proposed. Test results linked from #3329 are historical, and the commands above are implementation acceptance checks.
