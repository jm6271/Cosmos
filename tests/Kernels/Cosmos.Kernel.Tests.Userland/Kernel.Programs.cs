// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System;
using System.Linq;
using System.Runtime.InteropServices;
using Cosmos.Kernel.Core.Scheduler;
using Cosmos.Kernel.HAL.Devices.Storage;
using Cosmos.Kernel.System.FileSystem;
using Cosmos.Kernel.System.FileSystem.Fat;
using Cosmos.Kernel.System.Processes;
using Cosmos.Kernel.System.Storage;
using Cosmos.TestRunner.Framework;

namespace Cosmos.Kernel.Tests.Userland;

public sealed unsafe partial class Kernel
{
    private const string ProgramMount = "/programs";
    private const string HelloPath = ProgramMount + "/hello.elf";
    private const string FaultPath = ProgramMount + "/fault.elf";

    static partial void InstallNewlibFixture(ProgramFixture* fixtures);
    static partial void RunNewlibFixture(bool writable);

    [LibraryImport("*", EntryPoint = "_test_userland_fixtures")]
    [SuppressGCTransition]
    private static partial ProgramFixture* GetProgramFixtures();

    private static void TestFileBackedPrograms()
    {
        const string driver = "userland-programs";
        IBlockDevice disk = StorageManager.Devices.FirstOrDefault(device => device.Name == "vblk0")
            ?? throw new InvalidOperationException("The Userland profile must attach a virtio-blk disk");
        var fat = new FatFileSystemType(disk);
        Assert.True(fat.TryFormat(default, new FatFormatOptions { Type = FatType.Fat16 }));
        Assert.True(VfsManager.RegisterFileSystem(driver, fat));
        Assert.True(VfsManager.TryMount(driver, "", MountFlags.None, ProgramMount, out _));
        try
        {
            ProgramFixture* fixtures = GetProgramFixtures();
            WriteProgram(HelloPath, fixtures[0].Image);
            WriteProgram(FaultPath, fixtures[1].Image);
            InstallNewlibFixture(fixtures);
            RunNewlibFixture(writable: true);
        }
        finally
        {
            Assert.True(VfsManager.TryUnmount(ProgramMount));
        }

        Assert.True(VfsManager.TryMount(driver, "", MountFlags.ReadOnly, ProgramMount, out _));
        try
        {
            RunProgram(HelloPath, 0);
            RunProgram(HelloPath, 0);
            RunProgram(FaultPath, UserThread.FaultExitStatus);
            RunProgram(HelloPath, 0);
            RunNewlibFixture(writable: false);
        }
        finally
        {
            Assert.True(VfsManager.TryUnmount(ProgramMount));
        }
    }

    private static void WriteProgram(string path, ReadOnlySpan<byte> image)
    {
        Assert.True(VfsManager.TryCreateFile(path, VfsMode.OwnerRead | VfsMode.OwnerWrite));
        Assert.True(VfsManager.TryOpenFile(path, out IVfsFileHandle? file));
        using (file!)
        {
            Assert.Equal((long)image.Length, file!.Write(image));
        }
    }

    private static void RunProgram(string path, int expectedStatus,
        ReadOnlySpan<string> arguments = default, ReadOnlySpan<string> environment = default)
    {
        var before = GetProcessPageCounts();
        Assert.True(ExecutableProcess.TryStart(path, out ExecutableProcess? process, arguments, environment), $"Could not launch {path}");
        if (!process!.WaitForExit(5000, out int status))
        {
            process.Process.TryExit(UserThread.KilledExitStatus);
            throw new InvalidOperationException($"{path} did not exit and release its resources within five seconds");
        }

        Assert.Equal(expectedStatus, status, $"{path} exited with status {status}, expected {expectedStatus}");
        CheckProcessPageCounts(before);
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct ProgramFixture
    {
        private readonly byte* _start;
        private readonly nuint _length;

        internal ReadOnlySpan<byte> Image => new(_start, checked((int)_length));
    }
}
