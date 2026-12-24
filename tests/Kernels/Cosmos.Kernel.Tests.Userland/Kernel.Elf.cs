// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System;
using System.Runtime.InteropServices;
using System.Threading;
using static System.Buffers.Binary.BinaryPrimitives;
using Cosmos.Kernel.Core.Memory;
using Cosmos.Kernel.System.FileSystem;
using Cosmos.Kernel.System.FileSystem.Fat;
using Cosmos.Kernel.System.Processes;
using Cosmos.Kernel.System.Processes.Elf;
using Cosmos.Kernel.Tests.Fat;
using Cosmos.Kernel.Tests.System.Processes;
using Cosmos.TestRunner.Framework;

namespace Cosmos.Kernel.Tests.Userland;

public sealed unsafe partial class Kernel
{
    private const string ElfMount = "/elf-test";
    private const string ElfPath = ElfMount + "/test.elf";
    private static bool s_elfFileSystemRegistered;

    [LibraryImport("*", EntryPoint = "_test_elf_entry_code")]
    [SuppressGCTransition]
    private static partial void ElfEntryCode(byte** start, nuint* length);

    private static void TestElfLoad()
    {
        byte[] image = CreateTestElf(ExecutableProcess.NativeMachine);
        WithElfFile(image, () =>
        {
            var before = GetProcessPageCounts();
            Volatile.Write(ref s_pause, 0);
            Assert.True(ExecutableProcess.TryStart(ElfPath, out ExecutableProcess? process,
                ["argument", "caf\u00e9"], ["mode=test"]));
            try
            {
                WaitForPausedHandler();
                UserAddressSpace space = process!.Process.AddressSpace;
                AssertPermissions(space, ElfTestImage.Entry, PageFlags.Executable);
                AssertPermissions(space, ElfTestImage.DataAddress, PageFlags.Writable);
                AssertPermissions(space, ElfTestImage.DataAddress + ElfTestImage.DataMemorySize - 1, PageFlags.Writable);
                Assert.True(MappedBytes(space, ElfTestImage.DataAddress + 8, 4).SequenceEqual("data"u8));

                ulong bss = ElfTestImage.DataAddress + ElfTestImage.DataFileSize;
                int firstPage = (int)(Pager.PageSize - (bss & (Pager.PageSize - 1)));
                Assert.True(MappedBytes(space, bss, firstPage).IndexOfAnyExcept((byte)0) < 0);
                Assert.True(MappedBytes(space, bss + (ulong)firstPage,
                    ElfTestImage.DataMemorySize - ElfTestImage.DataFileSize - firstPage).IndexOfAnyExcept((byte)0) < 0);

                ulong sp = ReadUInt64LittleEndian(MappedBytes(space, ElfTestImage.DataAddress, 8));
                CheckElfStack(space, sp, image);
            }
            finally
            {
                Volatile.Write(ref s_pause, 2);
                Assert.True(process!.WaitForExit(5000, out int status));
                Assert.Equal(37, status);
            }

            CheckProcessPageCounts(before);
        });
    }

    private static void CheckElfStack(UserAddressSpace space, ulong sp, byte[] image)
    {
        Assert.Equal(0UL, sp & 15, "The initial stack pointer must be 16-byte aligned");
        AssertPermissions(space, sp, PageFlags.Writable);
        // The test's stack fits in the page below its top. The loader reserves
        // sixteen pages and the preceding page must be unmapped.
        ulong guard = (sp & ~(Pager.PageSize - 1)) - 16 * Pager.PageSize;
        Assert.False(space.Query(VirtualAddress.From(guard), out _));

        ulong cursor = sp;
        ulong ReadWord()
        {
            ulong word = ReadUInt64LittleEndian(MappedBytes(space, cursor, sizeof(ulong)));
            cursor += sizeof(ulong);
            return word;
        }

        Assert.Equal(3UL, ReadWord(), "argc must include the executable path");
        Assert.True(MappedBytes(space, ReadWord(), 19).SequenceEqual("/elf-test/test.elf\0"u8));
        Assert.True(MappedBytes(space, ReadWord(), 9).SequenceEqual("argument\0"u8));
        Assert.True(MappedBytes(space, ReadWord(), 6).SequenceEqual("caf\u00e9\0"u8));
        Assert.Equal(0UL, ReadWord());
        Assert.True(MappedBytes(space, ReadWord(), 10).SequenceEqual("mode=test\0"u8));
        Assert.Equal(0UL, ReadWord());

        Assert.Equal(3UL, ReadWord()); // AT_PHDR
        ulong table = ReadWord();
        AssertPermissions(space, table, PageFlags.None);
        Assert.True(MappedBytes(space, table, 3 * ElfTestImage.HeaderSize).SequenceEqual(
            image.AsSpan(ElfTestImage.TableOffset, 3 * ElfTestImage.HeaderSize)));
        Assert.Equal(4UL, ReadWord()); // AT_PHENT
        Assert.Equal((ulong)ElfTestImage.HeaderSize, ReadWord());
        Assert.Equal(5UL, ReadWord()); // AT_PHNUM
        Assert.Equal(3UL, ReadWord());
        Assert.Equal(6UL, ReadWord()); // AT_PAGESZ
        Assert.Equal(Pager.PageSize, ReadWord());
        Assert.Equal(9UL, ReadWord()); // AT_ENTRY
        Assert.Equal(ElfTestImage.Entry, ReadWord());
        Assert.Equal(25UL, ReadWord()); // AT_RANDOM
        ulong random = ReadWord();
        Assert.True(random > sp && random + 16 <= (sp & ~(Pager.PageSize - 1)) + Pager.PageSize);
        Assert.True(MappedBytes(space, random, 16).IndexOfAnyExcept((byte)0) >= 0);
        Assert.Equal(0UL, ReadWord()); // AT_NULL
        Assert.Equal(0UL, ReadWord());
    }

    private static void TestElfRejection()
    {
        ElfMachine wrongMachine = ExecutableProcess.NativeMachine == ElfMachine.X64 ? ElfMachine.Arm64 : ElfMachine.X64;
        WithElfFile(CreateTestElf(wrongMachine), () => Assert.False(ExecutableProcess.TryStart(ElfPath, out _)));
        WithElfFile([0, 0x61, 0x73, 0x6d], () => Assert.False(ExecutableProcess.TryStart(ElfPath, out _)));
    }

    private static void TestElfRollback()
    {
        WithElfFile(CreateTestElf(ExecutableProcess.NativeMachine), () =>
        {
            // The arguments fail validation during stack construction, after the segments have been mapped.
            var before = GetProcessPageCounts();
            Assert.False(ExecutableProcess.TryStart(ElfPath, out ExecutableProcess? process, ["bad\0argument"]));
            Assert.True(process is null);
            CheckProcessPageCounts(before);
            Assert.True(VfsManager.TryUnlink(ElfPath));
            Assert.False(VfsManager.TryStat(ElfPath, out _), "A failed launch must close the executable file");
        });
    }

    private static byte[] CreateTestElf(ElfMachine machine)
    {
        byte* code;
        nuint length;
        ElfEntryCode(&code, &length);
        return ElfTestImage.Create((ushort)machine, new ReadOnlySpan<byte>(code, (int)length));
    }

    private static void WithElfFile(byte[] image, Action test)
    {
        // Reuse the same filesystem type between tests. Each successful unmount keeps the backing volume.
        const string driver = "userland-elf";
        if (!s_elfFileSystemRegistered)
        {
            var fat = new FatFileSystemType(new MemoryBlockDevice(driver, 512, 8192));
            Assert.True(fat.TryFormat(default, new FatFormatOptions { Type = FatType.Fat12 }));
            Assert.True(VfsManager.RegisterFileSystem(driver, fat));
            s_elfFileSystemRegistered = true;
        }

        Assert.True(VfsManager.TryMount(driver, "", MountFlags.None, ElfMount, out _));
        try
        {
            Assert.True(VfsManager.TryCreateFile(ElfPath, VfsMode.OwnerRead | VfsMode.OwnerWrite));
            Assert.True(VfsManager.TryOpenFile(ElfPath, out IVfsFileHandle? file));
            using (file!)
            {
                Assert.Equal((long)image.Length, file!.Write(image));
            }

            test();
        }
        finally
        {
            VfsManager.TryUnlink(ElfPath);
            Assert.True(VfsManager.TryUnmount(ElfMount));
        }
    }

    private static void AssertPermissions(UserAddressSpace space, ulong address, PageFlags permissions)
    {
        const PageFlags mask = PageFlags.Writable | PageFlags.Executable | PageFlags.User;
        Assert.True(space.Query(VirtualAddress.From(address), out UserPageMapping page));
        Assert.True(page.Owned);
        Assert.Equal((int)(permissions | PageFlags.User), (int)(page.Flags & mask));
    }

    private static ReadOnlySpan<byte> MappedBytes(UserAddressSpace space, ulong address, int length)
    {
        ulong offset = address & (Pager.PageSize - 1);
        Assert.True(offset + (ulong)length <= Pager.PageSize);
        Assert.True(space.Query(VirtualAddress.From(address), out UserPageMapping page));
        return new ReadOnlySpan<byte>((void*)(page.Frame.Value + AddressSpace.HhdmOffset + offset), length);
    }

    private static (ulong Unmanaged, ulong PageTables) GetProcessPageCounts()
    {
        PageAllocator.GetPageCountsByType(out _, out _, out _, out _, out _, out ulong unmanaged,
            out ulong pageTables, out _, out _, out _, out _);
        return (unmanaged, pageTables);
    }

    private static void CheckProcessPageCounts((ulong Unmanaged, ulong PageTables) before)
    {
        var after = GetProcessPageCounts();
        Assert.Equal(before.Unmanaged, after.Unmanaged, $"Unmanaged page allocations changed from {before.Unmanaged} to {after.Unmanaged}");
        Assert.Equal(before.PageTables, after.PageTables, $"Page table allocations changed from {before.PageTables} to {after.PageTables}");
    }
}
