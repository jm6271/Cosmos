// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Text;
using Cosmos.Kernel.SystemCall;

namespace Cosmos.Kernel.SystemCall.Common;

/// <summary>Explicitly installs the standard Cosmos handlers in the kernel's syscall table.</summary>
public static class CommonSyscalls
{
    private const int MaxTransfer = 64 * 1024;
    private const int MaxPathBytes = 4096;
    private static readonly UTF8Encoding s_pathEncoding = new(false, true);

    public static void Register() => SyscallDispatcher.RegisterBatch([
        (SyscallNumbers.Exit, Exit),
        (SyscallNumbers.Write, Write),
        (SyscallNumbers.Read, Read),
        (SyscallNumbers.Open, Open),
        (SyscallNumbers.Close, Close),
        (SyscallNumbers.Seek, Seek),
        (SyscallNumbers.Mmap, static (context, args) => context.MapAnonymous(args.Arg0, (UserProtection)args.Arg1)),
        (SyscallNumbers.Munmap, static (context, args) => context.Unmap(args.Arg0, args.Arg1)),
        (SyscallNumbers.Yield, static (context, _) => { context.Yield(); return 0; }),
        (SyscallNumbers.Sleep, Sleep),
        (SyscallNumbers.ThreadCreate, static (context, args) => context.StartThread(args.Arg0, args.Arg1, args.Arg2)),
        (SyscallNumbers.ThreadExit, ThreadExit),
    ]);

    private static long Exit(SyscallContext context, SyscallArguments args)
    {
        context.ExitProcess(unchecked((int)args.Arg0));
        return 0;
    }

    private static long ThreadExit(SyscallContext context, SyscallArguments args)
    {
        context.ExitThread(unchecked((int)args.Arg0));
        return 0;
    }

    private static long Sleep(SyscallContext context, SyscallArguments args)
    {
        if (args.Arg0 > uint.MaxValue)
        {
            return SyscallError.InvalidArgument;
        }

        context.Sleep((uint)args.Arg0);
        return 0;
    }

    private static long Read(SyscallContext context, SyscallArguments args)
    {
        if (args.Arg2 > int.MaxValue)
        {
            return SyscallError.InvalidArgument;
        }

        UserMemory<byte> target = context.GetMemory<byte>(args.Arg1, (int)args.Arg2);
        ProcessDescriptors? descriptors = context.GetOrCreateResources(ProcessDescriptors.Create);
        return descriptors?.Read(args.Arg0, target, Math.Min(target.Length, MaxTransfer)) ?? SyscallError.TryAgain;
    }

    private static long Write(SyscallContext context, SyscallArguments args)
    {
        if (args.Arg2 > int.MaxValue)
        {
            return SyscallError.InvalidArgument;
        }

        UserMemory<byte> source = context.GetMemory<byte>(args.Arg1, (int)args.Arg2);
        ProcessDescriptors? descriptors = context.GetOrCreateResources(ProcessDescriptors.Create);
        return descriptors?.Write(args.Arg0, source, Math.Min(source.Length, MaxTransfer)) ?? SyscallError.TryAgain;
    }

    private static long Open(SyscallContext context, SyscallArguments args)
    {
        if (args.Arg1 == 0)
        {
            return SyscallError.InvalidArgument;
        }

        if (args.Arg1 > MaxPathBytes)
        {
            return SyscallError.NameTooLong;
        }

        Span<byte> bytes = stackalloc byte[(int)args.Arg1];
        if (!context.GetMemory<byte>(args.Arg0, bytes.Length).TryRead(bytes))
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
        return descriptors?.Open(path, args.Arg2, args.Arg3) ?? SyscallError.TryAgain;
    }

    private static long Close(SyscallContext context, SyscallArguments args) =>
        context.GetOrCreateResources(ProcessDescriptors.Create)?.Close(args.Arg0) ?? SyscallError.TryAgain;

    private static long Seek(SyscallContext context, SyscallArguments args) =>
        context.GetOrCreateResources(ProcessDescriptors.Create)?.Seek(args.Arg0, unchecked((long)args.Arg1), args.Arg2)
        ?? SyscallError.TryAgain;
}
