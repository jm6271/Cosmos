// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Diagnostics.CodeAnalysis;
using static System.Buffers.Binary.BinaryPrimitives;
using Cosmos.Kernel.Core.Memory;
using Cosmos.Kernel.System.Processes.Elf;
using NUnit.Framework;

namespace Cosmos.Kernel.Tests.System.Processes;

[TestFixture]
public sealed class ElfImageTests
{
    private const ulong UserLimit = 1UL << 47;

    [TestCase(62, true)]
    [TestCase(183, false)]
    public void AcceptsStaticElf64WithAdjacentPages(int machine, bool mapHeaders)
    {
        byte[] file = ElfTestImage.Create((ushort)machine, [1, 2, 3, 4], mapHeaders);
        Assert.That(Parse(file, (ElfMachine)machine, out ElfImage? image), Is.True);
        Assert.That(image!.Entry, Is.EqualTo(ElfTestImage.Entry));
        Assert.That(image.ProgramHeaderAddress, Is.EqualTo(mapHeaders ? 0x400040UL : 0UL));
        Assert.That(image.Segments, Has.Count.EqualTo(2));
        Assert.That(image.Segments[0].PageEnd, Is.EqualTo(image.Segments[1].PageStart));
        Assert.That(image.Segments[0].Permissions, Is.EqualTo(PageFlags.Executable));
        Assert.That(image.Segments[1].Permissions, Is.EqualTo(PageFlags.Writable));
        Assert.That(image.Segments[1].FileSize, Is.EqualTo(ElfTestImage.DataFileSize));
    }

    [TestCase(0)]
    [TestCase(63)]
    [TestCase(64 + 3 * 56 - 1)]
    [TestCase(ElfTestImage.DataOffset + ElfTestImage.DataFileSize - 1)]
    public void RejectsTruncatedFile(int length)
    {
        byte[] file = ElfTestImage.Create(62, [1, 2, 3, 4]);
        Assert.That(Parse(file[..length], ElfMachine.X64, out _), Is.False);
    }

    [Test]
    public void RejectsWrongMachineAndMisalignedArm64Entry()
    {
        byte[] file = ElfTestImage.Create(183, [1, 2, 3, 4]);
        Assert.That(Parse(file, ElfMachine.X64, out _), Is.False);
        WriteUInt64LittleEndian(file.AsSpan(24), ElfTestImage.Entry + 1);
        Assert.That(Parse(file, ElfMachine.Arm64, out _), Is.False);
    }

    [TestCase(0, 0u)] // Bad magic.
    [TestCase(4, 0x00010202u)] // Big endian.
    [TestCase(16, 0x003e0003u)] // ET_DYN.
    [TestCase(52, 0x00380020u)] // Invalid ELF header size.
    [TestCase(52, 0x00080040u)] // Invalid program header size.
    [TestCase(ElfTestImage.TableOffset + 4, 7u)] // Writable and executable text.
    [TestCase(ElfTestImage.StackHeader + 4, 7u)] // Executable stack.
    [TestCase(ElfTestImage.StackHeader, 2u)] // PT_DYNAMIC.
    [TestCase(ElfTestImage.StackHeader, 3u)] // PT_INTERP.
    [TestCase(ElfTestImage.StackHeader, 7u)] // PT_TLS.
    public void RejectsInvalidHeaders(int offset, uint value)
    {
        byte[] file = ElfTestImage.Create(62, [1, 2, 3, 4]);
        WriteUInt32LittleEndian(file.AsSpan(offset), value);
        Assert.That(Parse(file, ElfMachine.X64, out _), Is.False);
    }

    [TestCase(32, ulong.MaxValue)] // Program header table offset wraps.
    [TestCase(24, ElfTestImage.Entry - 4)] // Executable page padding is outside the segment.
    [TestCase(24, ElfTestImage.DataAddress)] // Entry points into non-executable data.
    [TestCase(ElfTestImage.TableOffset + 16, (ulong)ElfTestImage.TextOffset)] // Page zero.
    [TestCase(ElfTestImage.DataHeader + 8, ulong.MaxValue)] // File range wraps.
    [TestCase(ElfTestImage.DataHeader + 16, ElfTestImage.DataAddress - 0x1000)] // Overlapping text and data pages.
    [TestCase(ElfTestImage.DataHeader + 16, ElfTestImage.DataAddress + 1)] // File and virtual page offsets differ.
    [TestCase(ElfTestImage.DataHeader + 40, 1UL)] // File size exceeds memory size.
    [TestCase(ElfTestImage.DataHeader + 40, UserLimit)] // Segment exceeds the user window.
    [TestCase(ElfTestImage.DataHeader + 48, 3UL)] // Alignment is not a power of two.
    [TestCase(ElfTestImage.DataHeader + 48, 0x800000UL)] // Valid alignment, incongruent addresses.
    public void RejectsInvalidRangesAndAlignment(int offset, ulong value)
    {
        byte[] file = ElfTestImage.Create(62, [1, 2, 3, 4]);
        WriteUInt64LittleEndian(file.AsSpan(offset), value);
        Assert.That(Parse(file, ElfMachine.X64, out _), Is.False);
    }

    private static bool Parse(byte[] bytes, ElfMachine machine, [NotNullWhen(true)] out ElfImage? image)
    {
        return ElfImage.TryParse(Read, (ulong)bytes.Length, machine, UserLimit, out image);

        bool Read(ulong offset, Span<byte> destination)
        {
            Assert.That(offset, Is.LessThanOrEqualTo((ulong)bytes.Length));
            Assert.That((ulong)destination.Length, Is.LessThanOrEqualTo((ulong)bytes.Length - offset));
            bytes.AsSpan((int)offset, destination.Length).CopyTo(destination);
            return true;
        }
    }
}
