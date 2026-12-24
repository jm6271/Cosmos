// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.Core.Memory;

namespace Cosmos.Kernel.System.Processes.Elf;

internal static class ElfLoader
{
    internal static bool TryLoad(ElfImage image, ReadExecutable read, UserAddressSpace space,
        out ulong programHeaders)
    {
        programHeaders = image.ProgramHeaderAddress;
        if (!ReserveSegments(space, image.Segments))
        {
            return false;
        }

        // Allocate zeroed pages first, then write only the file-backed bytes. This
        // also keeps the padding on either side of a segment zeroed.
        byte[] buffer = new byte[Pager.PageSize];
        foreach (ElfSegment segment in image.Segments)
        {
            VirtualAddress start = VirtualAddress.From(segment.PageStart);
            ulong pages = (segment.PageEnd - segment.PageStart) / Pager.PageSize;
            if (!space.MapAnonymous(start, pages, PageFlags.Writable))
            {
                return false;
            }

            for (ulong copied = 0; copied < segment.FileSize;)
            {
                int count = (int)Math.Min((ulong)buffer.Length, segment.FileSize - copied);
                Span<byte> chunk = buffer.AsSpan(0, count);
                if (!read(segment.Offset + copied, chunk) || !space.WriteInitialMemory(segment.Address + copied, chunk))
                {
                    return false;
                }

                copied += (ulong)count;
            }

            // Publishing executable permissions also synchronizes ARM64 instruction caches.
            if (segment.Permissions != PageFlags.Writable && !space.Protect(start, pages, segment.Permissions))
            {
                return false;
            }
        }

        if (programHeaders != 0)
        {
            return true;
        }

        // A linker script can leave the table outside all PT_LOAD segments.
        // Make a read-only copy so AT_PHDR still points to the complete table.
        ulong tablePages = ((ulong)image.ProgramHeaders.Length + Pager.PageSize - 1) / Pager.PageSize;
        if (!space.Reserve(tablePages, out VirtualAddress table) ||
            !space.MapAnonymous(table, tablePages, PageFlags.Writable) ||
            !space.WriteInitialMemory(table.Value, image.ProgramHeaders) ||
            !space.Protect(table, tablePages, PageFlags.None))
        {
            return false;
        }

        programHeaders = table.Value;
        return true;
    }

    private static bool ReserveSegments(UserAddressSpace space, List<ElfSegment> segments)
    {
        // The pager keeps a guard between reservations. Adjacent ELF segments
        // share one reservation and get separate mappings for their permissions.
        for (int i = 0; i < segments.Count;)
        {
            ElfSegment first = segments[i++];
            ulong end = first.PageEnd;
            while (i < segments.Count && segments[i].PageStart == end)
            {
                end = segments[i++].PageEnd;
            }

            if (!space.Reserve((end - first.PageStart) / Pager.PageSize, out _, VirtualAddress.From(first.PageStart)))
            {
                return false;
            }
        }

        return true;
    }
}
