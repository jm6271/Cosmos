// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Text;
using static System.Buffers.Binary.BinaryPrimitives;
using Cosmos.Kernel.Core.Memory;
using Cosmos.Kernel.Core.Security;

namespace Cosmos.Kernel.System.Processes.Elf;

internal static class ElfInitialStack
{
    private const int StackSize = 64 * 1024;
    private const int RandomBytes = 16;
    private const ulong AtNull = 0;
    private const ulong AtPhdr = 3;
    private const ulong AtPhent = 4;
    private const ulong AtPhnum = 5;
    private const ulong AtPagesz = 6;
    private const ulong AtEntry = 9;
    private const ulong AtRandom = 25;

    internal static bool TryBuild(UserAddressSpace space, ElfImage image, ulong programHeaders,
        string path, ReadOnlySpan<string> arguments, ReadOnlySpan<string> environment,
        out VirtualAddress stackBase, out VirtualAddress stackPointer)
    {
        stackBase = stackPointer = default;
        // argc, argv (including the path), envp, their two terminators, and seven auxv pairs.
        long vectorSize = (4L + arguments.Length + environment.Length + 14) * sizeof(ulong);
        if (vectorSize + RandomBytes > StackSize ||
            !space.Reserve(StackSize / Pager.PageSize, out stackBase))
        {
            return false;
        }

        // Reserve leaves a guard page below the stack, including when the stack follows page zero.
        byte[] buffer = new byte[StackSize];
        Span<byte> vector = buffer.AsSpan(0, (int)vectorSize);
        Span<byte> strings = buffer.AsSpan((int)vectorSize);
        ulong stringsBase = stackBase.Value + (ulong)vectorSize;
        int cursor = strings.Length - RandomBytes;
        KernelRandom.Fill(strings[cursor..]);
        ulong randomAddress = stringsBase + (ulong)cursor;

        PushWord(ref vector, (ulong)arguments.Length + 1);
        if (!PushString(ref vector, strings, stringsBase, ref cursor, path))
        {
            return false;
        }

        foreach (string argument in arguments)
        {
            if (!PushString(ref vector, strings, stringsBase, ref cursor, argument))
            {
                return false;
            }
        }

        PushWord(ref vector, 0);
        foreach (string variable in environment)
        {
            if (!PushString(ref vector, strings, stringsBase, ref cursor, variable))
            {
                return false;
            }
        }

        PushWord(ref vector, 0);
        PushAux(ref vector, AtPhdr, programHeaders);
        PushAux(ref vector, AtPhent, ElfImage.ProgramHeaderSize);
        PushAux(ref vector, AtPhnum, (ulong)(image.ProgramHeaders.Length / ElfImage.ProgramHeaderSize));
        PushAux(ref vector, AtPagesz, Pager.PageSize);
        PushAux(ref vector, AtEntry, image.Entry);
        PushAux(ref vector, AtRandom, randomAddress);
        PushAux(ref vector, AtNull, 0);

        int stackOffset = cursor & ~15;
        buffer.AsSpan(0, (int)vectorSize).CopyTo(buffer.AsSpan(stackOffset));
        stackPointer = VirtualAddress.From(stackBase.Value + (ulong)stackOffset);
        return space.MapAnonymous(stackBase, StackSize / Pager.PageSize, PageFlags.Writable) &&
            space.WriteInitialMemory(stackPointer.Value, buffer.AsSpan(stackOffset));
    }

    private static bool PushString(ref Span<byte> vector, Span<byte> strings, ulong stringsBase,
        ref int cursor, string? value)
    {
        if (value is null || value.Length >= cursor || value.Contains('\0'))
        {
            return false;
        }

        int length = Encoding.UTF8.GetByteCount(value);
        if (length >= cursor)
        {
            return false;
        }

        cursor -= length + 1;
        Encoding.UTF8.GetBytes(value, strings[cursor..]);
        strings[cursor + length] = 0;
        PushWord(ref vector, stringsBase + (ulong)cursor);
        return true;
    }

    private static void PushAux(ref Span<byte> vector, ulong type, ulong value)
    {
        PushWord(ref vector, type);
        PushWord(ref vector, value);
    }

    private static void PushWord(ref Span<byte> vector, ulong value)
    {
        WriteUInt64LittleEndian(vector, value);
        vector = vector[sizeof(ulong)..];
    }
}
