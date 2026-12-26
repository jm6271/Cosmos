// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Kernel.SystemCall;

/// <summary>Cosmos ABI numbers, shared by x64 and ARM64.</summary>
public static class SyscallNumbers
{
    public const ulong Exit = 0;
    public const ulong Write = 1;
    public const ulong Read = 2;
    public const ulong Open = 3;
    public const ulong Close = 4;
    public const ulong Seek = 5;
    public const ulong Mmap = 6;
    public const ulong Munmap = 7;
    public const ulong Yield = 8;
    public const ulong Sleep = 9;
    public const ulong ThreadCreate = 10;
    public const ulong ThreadExit = 11;
    public const ulong GetWallClock = 12;
    public const ulong FirstExtension = 0x10000;
}

/// <summary>Negative results for errors, using the ABI's errno values.</summary>
public static class SyscallError
{
    public const long NoEntry = -2;
    public const long Io = -5;
    public const long BadFileDescriptor = -9;
    public const long TryAgain = -11;
    public const long OutOfMemory = -12;
    public const long BadAddress = -14;
    public const long AlreadyExists = -17;
    public const long IsDirectory = -21;
    public const long InvalidArgument = -22;
    public const long TooManyFiles = -24;
    public const long IllegalSeek = -29;
    public const long ReadOnlyFileSystem = -30;
    public const long NameTooLong = -36;
    public const long NotImplemented = -38;
    public const long Overflow = -75;
}
