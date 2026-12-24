// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Diagnostics.CodeAnalysis;
using static System.Buffers.Binary.BinaryPrimitives;
using Cosmos.Kernel.Core.Memory;

namespace Cosmos.Kernel.System.Processes.Elf;

internal delegate bool ReadExecutable(ulong offset, Span<byte> destination);

internal enum ElfMachine : ushort
{
    X64 = 62,
    Arm64 = 183,
}

internal readonly record struct ElfSegment(ulong Offset, ulong Address, ulong FileSize,
    ulong PageStart, ulong PageEnd, PageFlags Permissions);

/// <summary>The validated load plan for a static ELF64 image.</summary>
internal sealed record ElfImage(ulong Entry, List<ElfSegment> Segments, byte[] ProgramHeaders,
    ulong ProgramHeaderAddress)
{
    internal const int ProgramHeaderSize = 56;
    private const int HeaderSize = 64;
    private const ulong PageSize = Pager.PageSize;
    private const ulong PageMask = PageSize - 1;
    private const uint Load = 1;
    private const uint Dynamic = 2;
    private const uint Interpreter = 3;
    private const uint Tls = 7;
    private const uint GnuStack = 0x6474e551;
    private const uint Execute = 1;
    private const uint Write = 2;

    internal static bool HasMagic(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= 4 && bytes[0] == 0x7f && bytes[1..4].SequenceEqual("ELF"u8);

    internal static bool TryParse(ReadExecutable read, ulong fileLength, ElfMachine machine,
        ulong userLimit, [NotNullWhen(true)] out ElfImage? image)
    {
        image = null;
        Span<byte> header = stackalloc byte[HeaderSize];
        if (fileLength < HeaderSize || !read(0, header) || !HasMagic(header) ||
            header[4] != 2 || header[5] != 1 || header[6] != 1 || // ELF64, little-endian, current version
            ReadUInt16LittleEndian(header[16..]) != 2 || // ET_EXEC
            machine is not (ElfMachine.X64 or ElfMachine.Arm64) ||
            ReadUInt16LittleEndian(header[18..]) != (ushort)machine ||
            ReadUInt32LittleEndian(header[20..]) != 1 || ReadUInt16LittleEndian(header[52..]) != HeaderSize ||
            ReadUInt16LittleEndian(header[54..]) != ProgramHeaderSize)
        {
            return false;
        }

        ulong entry = ReadUInt64LittleEndian(header[24..]);
        ulong tableOffset = ReadUInt64LittleEndian(header[32..]);
        ushort count = ReadUInt16LittleEndian(header[56..]);
        int tableSize = count * ProgramHeaderSize;
        if (count is 0 or ushort.MaxValue || (machine == ElfMachine.Arm64 && (entry & 3) != 0) ||
            tableOffset < HeaderSize || tableOffset > fileLength || (ulong)tableSize > fileLength - tableOffset)
        {
            return false;
        }

        // Section headers are optional for execution. Extended counts, which require them, are unsupported.
        byte[] table = new byte[tableSize];
        if (!read(tableOffset, table))
        {
            return false;
        }

        List<ElfSegment> segments = [];
        ulong previousEnd = PageSize;
        ulong programHeaderAddress = 0;
        bool executableEntry = false;
        for (int offset = 0; offset < table.Length; offset += ProgramHeaderSize)
        {
            ReadOnlySpan<byte> program = table.AsSpan(offset, ProgramHeaderSize);
            uint type = ReadUInt32LittleEndian(program);
            uint flags = ReadUInt32LittleEndian(program[4..]);
            if (type is Interpreter or Dynamic or Tls || (type == GnuStack && (flags & Execute) != 0))
            {
                return false;
            }

            if (type != Load)
            {
                continue;
            }

            ulong fileOffset = ReadUInt64LittleEndian(program[8..]);
            ulong address = ReadUInt64LittleEndian(program[16..]);
            ulong fileSize = ReadUInt64LittleEndian(program[32..]);
            ulong memorySize = ReadUInt64LittleEndian(program[40..]);
            ulong alignment = ReadUInt64LittleEndian(program[48..]);
            if ((flags & (Write | Execute)) == (Write | Execute) || fileSize > memorySize ||
                fileOffset > fileLength || fileSize > fileLength - fileOffset ||
                ((address ^ fileOffset) & PageMask) != 0 ||
                (alignment > 1 && ((alignment & (alignment - 1)) != 0 ||
                    ((address ^ fileOffset) & (alignment - 1)) != 0)))
            {
                return false;
            }

            if (memorySize == 0)
            {
                continue;
            }

            ulong pageStart = address & ~PageMask;
            // ELF orders PT_LOAD by address. Compare page ranges, including alignment padding.
            if (pageStart < previousEnd || address >= userLimit || memorySize > userLimit - address)
            {
                return false;
            }

            ulong end = address + memorySize;
            ulong pageEnd = ((end - 1) | PageMask) + 1;
            if (pageEnd == 0 || pageEnd > userLimit)
            {
                return false;
            }

            // User pages are readable on both backends. Only write and execute are independent.
            PageFlags permissions = (flags & Write) != 0 ? PageFlags.Writable :
                (flags & Execute) != 0 ? PageFlags.Executable : PageFlags.None;
            executableEntry |= permissions == PageFlags.Executable && entry >= address && entry < end;
            segments.Add(new ElfSegment(fileOffset, address, fileSize, pageStart, pageEnd, permissions));
            previousEnd = pageEnd;

            ulong fileEnd = fileOffset + fileSize;
            if (programHeaderAddress == 0 && tableOffset >= fileOffset &&
                tableOffset <= fileEnd && (ulong)tableSize <= fileEnd - tableOffset)
            {
                programHeaderAddress = address + (tableOffset - fileOffset);
            }
        }

        if (!executableEntry)
        {
            return false;
        }

        image = new ElfImage(entry, segments, table, programHeaderAddress);
        return true;
    }
}
