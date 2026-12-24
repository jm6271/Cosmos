// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Diagnostics.CodeAnalysis;
using Cosmos.Kernel.Core.Memory;
using Cosmos.Kernel.Core.Scheduler;
using Cosmos.Kernel.System.FileSystem;
using Cosmos.Kernel.System.Processes.Elf;

namespace Cosmos.Kernel.System.Processes;

/// <summary>A native user process started from the virtual filesystem.</summary>
public sealed class ExecutableProcess
{
    private ExecutableProcess(UserProcess process) => Process = process;

    internal UserProcess Process { get; }

    /// <summary>The kernel-assigned process ID.</summary>
    public uint Id => Process.Id;

    /// <summary>The exit status once the process has been reaped, or null while it is still active.</summary>
    public int? ExitStatus => Process.ExitStatus;

    /// <summary>Waits up to the specified number of milliseconds for exit and resource reclamation.</summary>
    public bool WaitForExit(uint timeoutMilliseconds, out int status) =>
        Process.WaitForExit(timeoutMilliseconds, out status);

    /// <summary>Starts a static native ELF64 file at <paramref name="path"/> in a fresh user address space.</summary>
    /// <param name="path">The VFS path to open. It is placed in <c>argv[0]</c>.</param>
    /// <param name="process">The running process on success.</param>
    /// <param name="arguments">Additional arguments, encoded as NUL-terminated UTF-8 strings.</param>
    /// <param name="environment">Environment entries (usually <c>NAME=value</c>), encoded as NUL-terminated UTF-8 strings.</param>
    /// <returns>True if the first thread was started. False if the file or startup data is invalid,
    /// the format is unsupported, or the process could not be started.</returns>
    public static bool TryStart(string path, [NotNullWhen(true)] out ExecutableProcess? process,
        ReadOnlySpan<string> arguments = default, ReadOnlySpan<string> environment = default)
    {
        process = null;
        if (!VfsManager.TryOpenFile(path, out IVfsFileHandle? file))
        {
            return false;
        }

        UserProcess? pending = null;
        try
        {
            VirtualAddress stackBase;
            VirtualAddress stackPointer;
            VirtualAddress entry;
            using (file)
            {
                ReadExecutable read = (offset, destination) => ReadAt(file, offset, destination);
                Span<byte> magic = stackalloc byte[4];
                if (!file.TryStat(out VfsStat stat) || !stat.IsRegularFile || stat.Size > long.MaxValue ||
                    stat.Size < (ulong)magic.Length || !read(0, magic))
                {
                    return false;
                }

                // Format selection belongs here so a future executor can use the same VFS entry point.
                if (!ElfImage.HasMagic(magic) || !ElfImage.TryParse(read, stat.Size, NativeMachine, Pager.UserLimit, out ElfImage? image))
                {
                    return false;
                }

                pending = UserProcess.Create();
                if (pending is null || !ElfLoader.TryLoad(image, read, pending.AddressSpace, out ulong programHeaders) ||
                    !ElfInitialStack.TryBuild(pending.AddressSpace, image, programHeaders, path, arguments, environment,
                        out stackBase, out stackPointer))
                {
                    return false;
                }

                entry = VirtualAddress.From(image.Entry);
            }

            var started = new ExecutableProcess(pending);
            if (!pending.TryStartThread(entry, stackBase, stackPointer, out _))
            {
                return false;
            }

            process = started;
            pending = null;
            return true;
        }
        finally
        {
            pending?.TryExit(UserThread.KilledExitStatus);
        }
    }

#if ARCH_ARM64
    internal const ElfMachine NativeMachine = ElfMachine.Arm64;
#else
    internal const ElfMachine NativeMachine = ElfMachine.X64;
#endif

    private static bool ReadAt(IVfsFileHandle file, ulong offset, Span<byte> destination)
    {
        if (file.Position != (long)offset && !file.TrySeek((long)offset, SeekWhence.Set))
        {
            return false;
        }

        while (!destination.IsEmpty)
        {
            long count = file.Read(destination);
            if (count <= 0 || count > destination.Length)
            {
                return false;
            }

            destination = destination[(int)count..];
        }

        return true;
    }
}
