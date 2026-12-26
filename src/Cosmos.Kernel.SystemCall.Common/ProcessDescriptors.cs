// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Diagnostics.CodeAnalysis;
using System.Text;
using Cosmos.Kernel.System.FileSystem;
using Cosmos.Kernel.System.Input;
using Cosmos.Kernel.System.Sessions;
using Mutex = Cosmos.Kernel.Core.Scheduler.Mutex;

namespace Cosmos.Kernel.SystemCall.Common;

internal sealed class ProcessDescriptors : IDisposable
{
    private const ulong AccessMode = 3;
    private const ulong WriteOnly = 1;
    private const ulong ReadWrite = 2;
    private const ulong CreateFile = 0x40;
    private const ulong Exclusive = 0x80;
    private const ulong Truncate = 0x200;
    private const ulong Append = 0x400;
    private const int DescriptorCount = 64;

    private readonly Mutex _lock = new();
    private static readonly Mutex s_fileMutationLock = new();
    private readonly Descriptor?[] _entries = new Descriptor?[DescriptorCount];

    private ProcessDescriptors(ConsoleSession? console)
    {
        _entries[0] = new(console, readable: true);
        _entries[1] = new(console, readable: false);
        _entries[2] = new(console, readable: false);
    }

    internal static ProcessDescriptors Create() => new(SessionManager.Current);

    internal long Read(ulong fd, UserMemory<byte> target, int length)
    {
        _lock.Acquire();
        try
        {
            if (!TryGet(fd, out Descriptor? descriptor) || !descriptor.Readable)
            {
                return SyscallError.BadFileDescriptor;
            }

            if (!target.IsWritable)
            {
                return SyscallError.BadAddress;
            }

            if (length == 0)
            {
                return 0;
            }

            if (descriptor.File is not { } file)
            {
                return descriptor.ReadConsole(target, length);
            }

            byte[] buffer = new byte[length];
            long position = file.Position;
            long count = file.Read(buffer);
            if (count <= 0)
            {
                return count;
            }

            if (!target.TryWrite(buffer.AsSpan(0, (int)count)))
            {
                file.TrySeek(position, SeekWhence.Set);
                return SyscallError.BadAddress;
            }

            return count;
        }
        catch (IOException)
        {
            return SyscallError.Io;
        }
        finally
        {
            _lock.Release();
        }
    }

    internal long Write(ulong fd, UserMemory<byte> source, int length)
    {
        _lock.Acquire();
        try
        {
            if (!TryGet(fd, out Descriptor? descriptor) || !descriptor.Writable)
            {
                return SyscallError.BadFileDescriptor;
            }

            if (!source.IsReadable)
            {
                return SyscallError.BadAddress;
            }

            if (length == 0)
            {
                return 0;
            }

            byte[] buffer = new byte[length];
            return source.TryRead(buffer) ? descriptor.Write(buffer) : SyscallError.BadAddress;
        }
        catch (IOException)
        {
            return SyscallError.Io;
        }
        finally
        {
            _lock.Release();
        }
    }

    internal long Open(string path, ulong flags, ulong mode)
    {
        ulong access = flags & AccessMode;
        bool writable = access is WriteOnly or ReadWrite;
        bool create = (flags & CreateFile) != 0;
        bool truncate = (flags & Truncate) != 0;
        bool append = (flags & Append) != 0;
        if (access == AccessMode || (flags & ~(AccessMode | CreateFile | Exclusive | Truncate | Append)) != 0 ||
            (flags & Exclusive) != 0 && !create || truncate && !writable || mode > (ulong)VfsMode.PermissionMask)
        {
            return SyscallError.InvalidArgument;
        }

        _lock.Acquire();
        try
        {
            // Allocate the slot before any filesystem changes. Standard descriptor
            // numbers can be reused once the process closes them.
            int fd = Array.IndexOf(_entries, null);
            if (fd < 0)
            {
                return SyscallError.TooManyFiles;
            }

            s_fileMutationLock.Acquire();
            try
            {
                if (writable && VfsManager.IsReadOnlyPath(path))
                {
                    return SyscallError.ReadOnlyFileSystem;
                }

                if (VfsManager.TryStat(path, out VfsStat stat))
                {
                    if (create && (flags & Exclusive) != 0)
                    {
                        return SyscallError.AlreadyExists;
                    }

                    if (stat.IsDirectory)
                    {
                        return SyscallError.IsDirectory;
                    }
                }
                else if (create && !VfsManager.TryCreateFile(path, (VfsMode)mode))
                {
                    return SyscallError.Io;
                }

                if (!VfsManager.TryOpenFile(path, out IVfsFileHandle? file))
                {
                    return SyscallError.NoEntry;
                }

                try
                {
                    if (truncate && !file.TrySetAttr(SetAttrFlags.Size, default))
                    {
                        return SyscallError.Io;
                    }

                    _entries[fd] = new(file, readable: access != WriteOnly, writable, append);
                    return fd;
                }
                finally
                {
                    if (_entries[fd] is null)
                    {
                        file.Dispose();
                    }
                }
            }
            finally
            {
                s_fileMutationLock.Release();
            }
        }
        catch (IOException)
        {
            return SyscallError.Io;
        }
        finally
        {
            _lock.Release();
        }
    }

    internal long Close(ulong fd)
    {
        _lock.Acquire();
        try
        {
            if (!TryGet(fd, out Descriptor? descriptor))
            {
                return SyscallError.BadFileDescriptor;
            }

            _entries[(int)fd] = null;
            return CloseFile(descriptor.File);
        }
        finally
        {
            _lock.Release();
        }
    }

    internal long Seek(ulong fd, long offset, ulong whence)
    {
        if (whence > (ulong)SeekWhence.End)
        {
            return SyscallError.InvalidArgument;
        }

        _lock.Acquire();
        try
        {
            if (!TryGet(fd, out Descriptor? descriptor))
            {
                return SyscallError.BadFileDescriptor;
            }

            if (descriptor.File is not { } file)
            {
                return SyscallError.IllegalSeek;
            }

            return file.TrySeek(offset, (SeekWhence)whence) ? file.Position : SyscallError.InvalidArgument;
        }
        catch (IOException)
        {
            return SyscallError.Io;
        }
        catch (OverflowException)
        {
            return SyscallError.InvalidArgument;
        }
        finally
        {
            _lock.Release();
        }
    }

    // The process reaper calls this after the last handler and user thread have stopped.
    public void Dispose()
    {
        foreach (Descriptor? descriptor in _entries)
        {
            CloseFile(descriptor?.File);
        }

        Array.Clear(_entries);
        _lock.Dispose();
    }

    private static long CloseFile(IVfsFileHandle? file)
    {
        try
        {
            file?.Dispose();
            return 0;
        }
        catch (IOException)
        {
            return SyscallError.Io;
        }
    }

    private bool TryGet(ulong fd, [NotNullWhen(true)] out Descriptor? descriptor)
    {
        descriptor = fd < (ulong)_entries.Length ? _entries[(int)fd] : null;
        return descriptor is not null;
    }

    private sealed class Descriptor
    {
        internal IVfsFileHandle? File { get; }
        internal bool Readable { get; }
        internal bool Writable { get; }

        private readonly ConsoleSession? _console;
        private readonly Decoder? _decoder;
        private readonly AnsiColorOutput? _ansiOutput;
        private readonly Encoder? _encoder;
        private readonly byte[]? _pendingInput;
        private readonly bool _append;
        private int _inputStart;
        private int _inputEnd;

        internal Descriptor(IVfsFileHandle file, bool readable, bool writable, bool append)
        {
            File = file;
            Readable = readable;
            Writable = writable;
            _append = append;
        }

        internal Descriptor(ConsoleSession? console, bool readable)
        {
            _console = console;
            Readable = readable;
            Writable = !readable;
            _pendingInput = readable ? new byte[Encoding.UTF8.GetMaxByteCount(1)] : null;
            _encoder = readable ? Encoding.UTF8.GetEncoder() : null;
            _decoder = readable ? null : Encoding.UTF8.GetDecoder();
            _ansiOutput = readable ? null : new AnsiColorOutput();
        }

        internal long ReadConsole(UserMemory<byte> target, int length)
        {
            Span<char> character = stackalloc char[1];
            while (_inputStart == _inputEnd)
            {
                if (_console is null || _console.IsClosed)
                {
                    return 0;
                }

                if (!_console.TryReadKey(out KeyEvent? key))
                {
                    return SyscallError.TryAgain;
                }

                if (key.KeyChar == '\0')
                {
                    continue;
                }

                character[0] = key.KeyChar;
                _inputStart = 0;
                _inputEnd = _encoder!.GetBytes(character, _pendingInput, flush: false);
            }

            int count = Math.Min(length, _inputEnd - _inputStart);
            if (!target.TryWrite(_pendingInput.AsSpan(_inputStart, count)))
            {
                return SyscallError.BadAddress;
            }

            _inputStart += count;
            return count;
        }

        internal long Write(ReadOnlySpan<byte> buffer)
        {
            if (File is { } file)
            {
                // Serialize the end-of-file lookup and write against writes and truncation
                // through other userland descriptors.
                s_fileMutationLock.Acquire();
                try
                {
                    return _append && !file.TrySeek(0, SeekWhence.End)
                        ? SyscallError.Io
                        : file.Write(buffer);
                }
                finally
                {
                    s_fileMutationLock.Release();
                }
            }

            if (_console is null || _console.IsClosed)
            {
                return SyscallError.Io;
            }

            // A call can end midway through a UTF-8 sequence. Keep decoder
            // state on this descriptor for the next write.
            char[] text = new char[buffer.Length + 2];
            int chars = _decoder!.GetChars(buffer, text, flush: false);
            _ansiOutput!.Write(_console, text.AsSpan(0, chars));
            _console.Flush();
            return buffer.Length;
        }
    }
}
