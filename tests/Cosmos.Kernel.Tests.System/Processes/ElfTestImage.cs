// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using static System.Buffers.Binary.BinaryPrimitives;

namespace Cosmos.Kernel.Tests.System.Processes;

internal static class ElfTestImage
{
    internal const int TableOffset = 64;
    internal const int HeaderSize = 56;
    internal const int DataHeader = TableOffset + HeaderSize;
    internal const int StackHeader = DataHeader + HeaderSize;
    internal const int TextOffset = 0x200;
    internal const ulong Entry = 0x400200;
    internal const int DataOffset = 0x1080;
    internal const ulong DataAddress = 0x401080;
    internal const int DataFileSize = 12;
    internal const int DataMemorySize = 0x1010;

    internal static byte[] Create(ushort machine, ReadOnlySpan<byte> code, bool mapHeaders = false)
    {
        byte[] file = new byte[DataOffset + DataFileSize];
        Span<byte> header = file;
        header[0] = 0x7f;
        "ELF"u8.CopyTo(header[1..]);
        header[4] = 2;
        header[5] = 1;
        header[6] = 1;
        WriteUInt16LittleEndian(header[16..], 2);
        WriteUInt16LittleEndian(header[18..], machine);
        WriteUInt32LittleEndian(header[20..], 1);
        WriteUInt64LittleEndian(header[24..], Entry);
        WriteUInt64LittleEndian(header[32..], TableOffset);
        WriteUInt16LittleEndian(header[52..], TableOffset);
        WriteUInt16LittleEndian(header[54..], HeaderSize);
        WriteUInt16LittleEndian(header[56..], 3);

        ulong textStart = mapHeaders ? 0UL : TextOffset;
        ulong textLength = TextOffset - textStart + (ulong)code.Length;
        WriteSegment(header[TableOffset..], 1, 5, textStart, Entry - TextOffset + textStart, textLength, textLength);
        WriteSegment(header[DataHeader..], 1, 6, DataOffset, DataAddress, DataFileSize, DataMemorySize);
        WriteSegment(header[StackHeader..], 0x6474e551, 6, 0, 0, 0, 0);
        code.CopyTo(header[TextOffset..]);
        "data"u8.CopyTo(header[(DataOffset + 8)..]);
        return file;
    }

    private static void WriteSegment(Span<byte> header, uint type, uint flags, ulong offset, ulong address,
        ulong fileSize, ulong memorySize)
    {
        WriteUInt32LittleEndian(header, type);
        WriteUInt32LittleEndian(header[4..], flags);
        WriteUInt64LittleEndian(header[8..], offset);
        WriteUInt64LittleEndian(header[16..], address);
        WriteUInt64LittleEndian(header[32..], fileSize);
        WriteUInt64LittleEndian(header[40..], memorySize);
        WriteUInt64LittleEndian(header[48..], 0x1000);
    }
}
