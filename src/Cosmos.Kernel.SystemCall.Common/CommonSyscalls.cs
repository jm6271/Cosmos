// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Text;
using Cosmos.Kernel.SystemCall;
using Cosmos.Kernel.SystemCall.Generated;

namespace Cosmos.Kernel.SystemCall.Common;

/// <summary>Explicitly installs the standard Cosmos handlers in the kernel's syscall table.</summary>
public static partial class CommonSyscalls
{
    private const int MaxTransfer = 64 * 1024;
    private const int MaxPathBytes = 4096;
    private static readonly UTF8Encoding s_pathEncoding = new(false, true);

    public static void Register() => Syscalls.Register();

    [SystemCall(SyscallNumbers.Exit)]
    private static partial void Exit(SyscallContext context, int status);
    private static partial void Exit(SyscallContext context, int status) => context.ExitProcess(status);

    [SystemCall(SyscallNumbers.ThreadExit)]
    private static partial void ThreadExit(SyscallContext context, int status);
    private static partial void ThreadExit(SyscallContext context, int status) => context.ExitThread(status);

    [SystemCall(SyscallNumbers.Sleep)]
    private static partial long Sleep(SyscallContext context, ulong milliseconds);
    private static partial long Sleep(SyscallContext context, ulong milliseconds)
    {
        if (milliseconds > uint.MaxValue)
        {
            return SyscallError.InvalidArgument;
        }

        context.Sleep((uint)milliseconds);
        return 0;
    }

    // The kernel's UTC clock returns the Unix epoch when no timer is initialized.
    [SystemCall(SyscallNumbers.GetWallClock)]
    private static partial long GetWallClock(SyscallContext context);
    private static partial long GetWallClock(SyscallContext context)
    {
        long ticks = DateTime.UtcNow.Ticks - DateTime.UnixEpoch.Ticks;
        return ticks > 0 ? ticks / TimeSpan.TicksPerMicrosecond : SyscallError.Io;
    }

    [SystemCall(SyscallNumbers.Read)]
    private static partial long Read(SyscallContext context, ulong fd, UserMemory<byte> target);
    private static partial long Read(SyscallContext context, ulong fd, UserMemory<byte> target)
    {
        ProcessDescriptors? descriptors = context.GetOrCreateResources(ProcessDescriptors.Create);
        return descriptors?.Read(fd, target, Math.Min(target.Length, MaxTransfer)) ?? SyscallError.TryAgain;
    }

    [SystemCall(SyscallNumbers.Write)]
    private static partial long Write(SyscallContext context, ulong fd, UserMemory<byte> source);
    private static partial long Write(SyscallContext context, ulong fd, UserMemory<byte> source)
    {
        ProcessDescriptors? descriptors = context.GetOrCreateResources(ProcessDescriptors.Create);
        return descriptors?.Write(fd, source, Math.Min(source.Length, MaxTransfer)) ?? SyscallError.TryAgain;
    }

    [SystemCall(SyscallNumbers.Open)]
    private static partial long Open(SyscallContext context, UserPointer<byte> name, ulong length, ulong flags, ulong mode);
    private static partial long Open(SyscallContext context, UserPointer<byte> name, ulong length, ulong flags, ulong mode)
    {
        if (length == 0)
        {
            return SyscallError.InvalidArgument;
        }

        if (length > MaxPathBytes)
        {
            return SyscallError.NameTooLong;
        }

        Span<byte> bytes = stackalloc byte[(int)length];
        if (!name.GetMemory(bytes.Length).TryRead(bytes))
        {
            return SyscallError.BadAddress;
        }

        if (bytes[0] != '/' || bytes.Contains((byte)0))
        {
            return SyscallError.InvalidArgument;
        }

        string path;
        try
        {
            path = s_pathEncoding.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return SyscallError.InvalidArgument;
        }

        ProcessDescriptors? descriptors = context.GetOrCreateResources(ProcessDescriptors.Create);
        return descriptors?.Open(path, flags, mode) ?? SyscallError.TryAgain;
    }

    [SystemCall(SyscallNumbers.Close)]
    private static partial long Close(SyscallContext context, ulong fd);
    private static partial long Close(SyscallContext context, ulong fd) =>
        context.GetOrCreateResources(ProcessDescriptors.Create)?.Close(fd) ?? SyscallError.TryAgain;

    [SystemCall(SyscallNumbers.Seek)]
    private static partial long Seek(SyscallContext context, ulong fd, long offset, ulong origin);
    private static partial long Seek(SyscallContext context, ulong fd, long offset, ulong origin) =>
        context.GetOrCreateResources(ProcessDescriptors.Create)?.Seek(fd, offset, origin) ?? SyscallError.TryAgain;

    [SystemCall(SyscallNumbers.Mmap)]
    private static partial long Mmap(SyscallContext context, ulong length, UserProtection protection);
    private static partial long Mmap(SyscallContext context, ulong length, UserProtection protection) =>
        context.MapAnonymous(length, protection);

    [SystemCall(SyscallNumbers.Munmap)]
    private static partial long Munmap(SyscallContext context, ulong address, ulong length);
    private static partial long Munmap(SyscallContext context, ulong address, ulong length) =>
        context.Unmap(address, length);

    [SystemCall(SyscallNumbers.Yield)]
    private static partial void Yield(SyscallContext context);
    private static partial void Yield(SyscallContext context) => context.Yield();

    [SystemCall(SyscallNumbers.ThreadCreate)]
    private static partial long ThreadCreate(SyscallContext context, ulong entry, ulong argument, ulong stackLength);
    private static partial long ThreadCreate(SyscallContext context, ulong entry, ulong argument, ulong stackLength) =>
        context.StartThread(entry, argument, stackLength);
}
