// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Cosmos.Kernel.Core.Memory;
using Cosmos.Kernel.System.FileSystem;
using Cosmos.Kernel.System.FileSystem.Fat;
using Cosmos.Kernel.System.Input;
using Cosmos.Kernel.System.Sessions;
using Cosmos.Kernel.SystemCall;
using Cosmos.Kernel.Tests.Fat;
using Cosmos.TestRunner.Framework;

namespace Cosmos.Kernel.Tests.Userland;

public sealed unsafe partial class Kernel
{
    private const ulong DebugEchoNumber = SyscallNumbers.FirstExtension;
    private const ulong CustomExitNumber = SyscallNumbers.FirstExtension + 1;
    private const ulong PauseNumber = SyscallNumbers.FirstExtension + 2;
    private const ulong DebugValueNumber = SyscallNumbers.FirstExtension + 3;
    private const ulong DataBase = 0x20000;
    private const ulong Source = DataBase + Pager.PageSize - 4;
    private const ulong Target = DataBase + 0xc00;
    private const ulong Path = DataBase + 0xd00;
    private const int ExitCode = 73;

    private static int s_pause;

    [LibraryImport("*", EntryPoint = "_test_syscall_code")]
    [SuppressGCTransition]
    private static partial void SyscallCode(byte** start, nuint* length, ulong* childOffset);

    private static long DebugEcho(SyscallContext context, SyscallArguments args)
    {
        if (args.Arg2 > 32)
        {
            return SyscallError.InvalidArgument;
        }

        int length = (int)args.Arg2;
        UserMemory<byte> source = context.GetMemory<byte>(args.Arg0, length);
        UserMemory<byte> destination = context.GetMemory<byte>(args.Arg1, length);
        if (!source.IsReadable || !destination.IsWritable)
        {
            return SyscallError.BadAddress;
        }

        if (args.Arg5 == 1)
        {
            Pause(context, args);
        }

        Span<byte> buffer = stackalloc byte[length];
        return source.TryRead(buffer) && destination.TryWrite(buffer) ? length : SyscallError.BadAddress;
    }

    private static long Pause(SyscallContext context, SyscallArguments _)
    {
        Volatile.Write(ref s_pause, 1);
        long start = Stopwatch.GetTimestamp();
        while (Volatile.Read(ref s_pause) == 1 && !context.IsExitRequested &&
            Stopwatch.GetElapsedTime(start).TotalMilliseconds < 4000)
        {
        }

        return Volatile.Read(ref s_pause) == 2 ? 0 : SyscallError.TryAgain;
    }

    private static void WaitForPausedHandler()
    {
        long start = Stopwatch.GetTimestamp();
        while (Volatile.Read(ref s_pause) != 1 && Stopwatch.GetElapsedTime(start).TotalMilliseconds < 3000)
        {
        }

        Assert.Equal(1, Volatile.Read(ref s_pause), "The timer must preempt a syscall with its handler still active");
    }

    private static void TestCustomSyscalls()
    {
        SyscallDispatcher.Register(DebugEchoNumber, DebugEcho);
        SyscallDispatcher.Register(PauseNumber, Pause);
        SyscallDispatcher.Register(DebugValueNumber, static (context, args) =>
            context.GetPointer<ulong>(args.Arg0).TryRead(out ulong value) &&
            context.GetPointer<ulong>(args.Arg1).TryWrite(value) ? 0 : SyscallError.BadAddress);
        SyscallDispatcher.Register(CustomExitNumber, static (context, args) =>
        {
            context.ExitThread((int)args.Arg0);
            return 0;
        });

        using var program = new SyscallProgram();
        "crossing"u8.CopyTo(program.Bytes(Source, 8));
        program.Run(ExitCode,
            new(SyscallNumbers.Write, 1, Source, 8),
            new(ulong.MaxValue),
            new(DebugEchoNumber, Source, Target, 8, 42, 93),
            new(DebugEchoNumber, 0, Target, 1),
            new(DebugEchoNumber, DataBase + 2 * Pager.PageSize - 4, Target, 8),
            new(DebugEchoNumber, ulong.MaxValue - 3, Target, 8),
            new(DebugEchoNumber, Source, program.Entry, 8),
            new(DebugEchoNumber, 0, 0),
            new(DebugValueNumber, Source, Target),
            new(CustomExitNumber, ExitCode));
        program.Check(SyscallError.NotImplemented, SyscallError.NotImplemented, 8,
            SyscallError.BadAddress, SyscallError.BadAddress, SyscallError.BadAddress, SyscallError.BadAddress, 0, 0);
        Assert.True(program.Bytes(Target, 8).SequenceEqual("crossing"u8));
    }

    private static void TestSyscallMappingChange()
    {
        using var program = new SyscallProgram();
        const ulong protectedTarget = DataBase + Pager.PageSize + 32;
        program.Bytes(protectedTarget, 8).Fill(0xa5);
        Volatile.Write(ref s_pause, 0);
        program.Start(new(DebugEchoNumber, Source, protectedTarget, 8, arg5: 1), new(CustomExitNumber, ExitCode));
        WaitForPausedHandler();
        try
        {
            // Change the output range's permission after the handler has validated it.
            Assert.True(program.Space.Protect(VirtualAddress.From(DataBase + Pager.PageSize), 1, PageFlags.None));
        }
        finally
        {
            Volatile.Write(ref s_pause, 2);
        }

        program.Wait(ExitCode);
        program.Check(SyscallError.BadAddress);
        ReadOnlySpan<byte> unchanged = [0xa5, 0xa5, 0xa5, 0xa5, 0xa5, 0xa5, 0xa5, 0xa5];
        Assert.True(program.Bytes(protectedTarget, 8).SequenceEqual(unchanged));
    }

    private static void TestConsoleSyscalls()
    {
        using var program = new SyscallProgram();
        "Hello from userland!\n"u8.CopyTo(program.Bytes(Source, 21));
        ConsoleSession console = SessionManager.Primary ?? throw new InvalidOperationException("No kernel console");
        console.EnqueueInput(new KeyEvent { KeyChar = '\u00e9' });
        program.Run(ExitCode,
            new(SyscallNumbers.Write, 1, Source, 21),
            new(SyscallNumbers.Write, 2, 0, 0),
            new(SyscallNumbers.Write, 0, Source, 1),
            new(SyscallNumbers.Write, 1, 0, 1),
            new(SyscallNumbers.Read, 1, Target, 1),
            new(SyscallNumbers.Read, 0, program.Entry, 1),
            new(SyscallNumbers.Read, 0, 0, 0),
            new(SyscallNumbers.Read, 0, Target, 1),
            new(SyscallNumbers.Read, 0, Target + 1, 1),
            new(SyscallNumbers.Read, 0, Target + 2, 1),
            new(SyscallNumbers.Seek, 1, 0, 0),
            new(SyscallNumbers.Close, 1),
            new(SyscallNumbers.Write, 1, Source, 1),
            new(SyscallNumbers.Close, 1),
            new(SyscallNumbers.Exit, ExitCode));
        program.Check(21, 0, SyscallError.BadFileDescriptor, SyscallError.BadAddress,
            SyscallError.BadFileDescriptor, SyscallError.BadAddress, 0, 1, 1, SyscallError.TryAgain, SyscallError.IllegalSeek, 0,
            SyscallError.BadFileDescriptor, SyscallError.BadFileDescriptor);
        Assert.True(program.Bytes(Target, 2).SequenceEqual("\u00e9"u8));
    }

    private static void TestMappingSyscalls()
    {
        const ulong mapping = 5 * Pager.PageSize;
        using var program = new SyscallProgram();
        program.Bytes(Target, 8).Fill(0xa5);
        program.Run(ExitCode,
            new(SyscallNumbers.Mmap, 1, 7),
            new(SyscallNumbers.Mmap, 0, 3),
            new(SyscallNumbers.Mmap, 2 * Pager.PageSize + 1, 3),
            new(DebugEchoNumber, mapping, Target, 8),
            new(SyscallNumbers.Munmap, mapping + Pager.PageSize, Pager.PageSize),
            new(DebugEchoNumber, mapping + Pager.PageSize - 4, Target, 8),
            new(SyscallNumbers.Munmap, mapping + 1, 1),
            new(SyscallNumbers.Munmap, program.Entry, Pager.PageSize),
            new(SyscallNumbers.Munmap, mapping, 1),
            new(SyscallNumbers.Exit, ExitCode));
        program.Check(SyscallError.InvalidArgument, SyscallError.InvalidArgument, (long)mapping, 8, 0,
            SyscallError.BadAddress, SyscallError.InvalidArgument, SyscallError.InvalidArgument, 0);
        Assert.True(program.Bytes(Target, 8).SequenceEqual(new byte[8]));
        Assert.False(program.Space.Query(VirtualAddress.From(mapping + 2 * Pager.PageSize), out _));
    }

    private static void TestThreadSyscalls()
    {
        using (var program = new SyscallProgram())
        {
            *(ulong*)program.BytesPointer(Target + 8) = 200;
            program.Run(23,
                new(SyscallNumbers.ThreadCreate, 0, Target, Pager.PageSize),
                new(SyscallNumbers.ThreadCreate, program.Child, Target, 0),
                new(SyscallNumbers.Yield),
                new(SyscallNumbers.Sleep, 1UL << 32),
                new(SyscallNumbers.ThreadCreate, program.Child, Target, Pager.PageSize),
                new(SyscallNumbers.ThreadExit, ExitCode));
            program.Check(SyscallError.InvalidArgument, SyscallError.InvalidArgument, 0, SyscallError.InvalidArgument);
            Assert.True(program.Result(4) > 0);
        }

        using (var program = new SyscallProgram())
        {
            *(ulong*)program.BytesPointer(Target + 8) = uint.MaxValue;
            program.Run(ExitCode,
                new(SyscallNumbers.ThreadCreate, program.Child, Target, Pager.PageSize),
                new(SyscallNumbers.Sleep, 60),
                new(SyscallNumbers.Exit, ExitCode));
            Assert.True(program.Result(0) > 0);
            Assert.Equal(0L, program.Result(1));
        }
    }

    private static void TestVfsSyscalls()
    {
        const string mountPoint = "/userland";
        const string path = mountPoint + "/io.txt";
        ReadOnlySpan<byte> utf8Path = "/userland/io.txt"u8;
        FatFileSystemType fat = new(new MemoryBlockDevice("userland-vfs", 512, 8192));
        Assert.True(fat.TryFormat(default, new FatFormatOptions { Type = FatType.Fat12 }));
        Assert.True(VfsManager.RegisterFileSystem("userland-vfs", fat));
        Assert.True(VfsManager.TryMount("userland-vfs", "", MountFlags.None, mountPoint, out _));

        try
        {
            using var program = new SyscallProgram();
            utf8Path.CopyTo(program.Bytes(Path, utf8Path.Length));
            "vfs data"u8.CopyTo(program.Bytes(Source, 8));
            ulong pathLength = (ulong)utf8Path.Length;
            Volatile.Write(ref s_pause, 0);
            program.Start(
                new(SyscallNumbers.Open, 0, pathLength, 2),
                new(SyscallNumbers.Open, Path, pathLength, 3),
                new(SyscallNumbers.Open, Path, pathLength),
                new(SyscallNumbers.Open, Path, pathLength, 0x42, 0x180),
                new(SyscallNumbers.Write, 3, Source, 8),
                new(SyscallNumbers.Seek, 3, 0, 3),
                new(SyscallNumbers.Seek, 3, 0, 0),
                new(SyscallNumbers.Read, 3, Target, 8),
                new(SyscallNumbers.Read, 3, Target, 8),
                new(SyscallNumbers.Close, 3),
                new(SyscallNumbers.Open, Path, pathLength),
                new(SyscallNumbers.Write, 3, Source, 1),
                new(PauseNumber),
                new(SyscallNumbers.Exit, ExitCode));
            WaitForPausedHandler();
            try
            {
                Assert.True(VfsManager.TryUnlink(path));
                Assert.True(VfsManager.TryStat(path, out _), "Unlink must wait for the open descriptor to close");
            }
            finally
            {
                Volatile.Write(ref s_pause, 2);
            }

            program.Wait(ExitCode);
            program.Check(SyscallError.BadAddress, SyscallError.InvalidArgument, SyscallError.NoEntry,
                3, 8, SyscallError.InvalidArgument, 0, 8, 0, 0, 3, SyscallError.BadFileDescriptor, 0);
            Assert.True(program.Bytes(Target, 8).SequenceEqual("vfs data"u8));
            Assert.False(VfsManager.TryStat(path, out _), "Process exit must close the last open file");
        }
        finally
        {
            Assert.True(VfsManager.TryUnmount(mountPoint));
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Call(ulong number, ulong arg0 = 0, ulong arg1 = 0, ulong arg2 = 0,
        ulong arg3 = 0, ulong arg4 = 0, ulong arg5 = 0)
    {
        public ulong Number = number;
        public ulong Arg0 = arg0;
        public ulong Arg1 = arg1;
        public ulong Arg2 = arg2;
        public ulong Arg3 = arg3;
        public ulong Arg4 = arg4;
        public ulong Arg5 = arg5;
        public long Result = long.MinValue;
    }

    private sealed class SyscallProgram : IDisposable
    {
        private readonly Stub _stub;
        private readonly byte* _data;

        internal ulong Entry => _stub.Entry.Value;
        internal ulong Child { get; }
        internal UserAddressSpace Space => _stub.Process.AddressSpace;

        internal SyscallProgram()
        {
            byte* code;
            nuint length;
            ulong childOffset;
            SyscallCode(&code, &length, &childOffset);
            _stub = new Stub(new ReadOnlySpan<byte>(code, (int)length));
            Child = Entry + childOffset;
            _data = (byte*)PageAllocator.AllocPages(PageType.Unmanaged, 2, zero: true);
            if (_data is null)
            {
                _stub.Dispose();
                throw new InvalidOperationException("Could not allocate syscall test data");
            }

            try
            {
                Assert.True(Space.Reserve(2, out VirtualAddress address, VirtualAddress.From(DataBase)));
                Assert.True(Space.MapBorrowed(address, 2, PhysicalAddress.From(PageAllocator.VirtualToPhysical((ulong)_data)),
                    PageFlags.Writable));
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal byte* BytesPointer(ulong address) => _data + (address - DataBase);
        internal Span<byte> Bytes(ulong address, int length) => new(BytesPointer(address), length);

        internal void Start(params Call[] calls)
        {
            *(ulong*)_data = (ulong)calls.Length;
            calls.CopyTo(new Span<Call>(_data + sizeof(ulong), calls.Length));
            _stub.Start(DataBase);
        }

        internal void Run(int status, params Call[] calls)
        {
            Start(calls);
            Wait(status);
        }

        internal void Wait(int expectedStatus)
        {
            Assert.True(_stub.Process.WaitForExit(5000, out int status));
            Assert.Equal(expectedStatus, status);
        }

        internal long Result(int index) => ((Call*)(_data + sizeof(ulong)))[index].Result;

        internal void Check(params long[] expected)
        {
            for (int i = 0; i < expected.Length; i++)
            {
                Assert.Equal(expected[i], Result(i), $"Call {i}");
            }
        }

        public void Dispose()
        {
            _stub.Dispose();
            PageAllocator.Free(_data);
        }
    }
}
