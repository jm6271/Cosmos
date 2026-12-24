// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Runtime.InteropServices;
using Cosmos.Kernel.Core.Memory;

namespace Cosmos.Kernel.SystemCall;

/// <summary>A bounded buffer in the calling process. Each copy checks the current mappings.</summary>
public readonly ref struct UserMemory<T> where T : unmanaged
{
    private readonly UserAddressSpace _space;
    private readonly ulong _address;

    internal UserMemory(UserAddressSpace space, ulong address, int length)
    {
        _space = space;
        _address = address;
        Length = length;
    }

    public int Length { get; }

    public bool IsReadable => Validate(write: false);
    public bool IsWritable => Validate(write: true);

    /// <summary>Copies a prefix of the buffer into a kernel destination.</summary>
    public bool TryRead(Span<T> destination) =>
        _space is not null && destination.Length <= Length &&
        _space.ReadUser(_address, MemoryMarshal.AsBytes(destination));

    /// <summary>Copies kernel data into a prefix of the buffer.</summary>
    public bool TryWrite(ReadOnlySpan<T> source) =>
        _space is not null && source.Length <= Length &&
        _space.WriteUser(_address, MemoryMarshal.AsBytes(source));

    private bool Validate(bool write) => _space is not null &&
        _space.ValidateUserRange(_address, (ulong)Length * (uint)global::System.Runtime.CompilerServices.Unsafe.SizeOf<T>(), write);
}

/// <summary>One value in the calling process. The kernel always accesses it through a checked copy.</summary>
public readonly ref struct UserPointer<T> where T : unmanaged
{
    private readonly UserAddressSpace _space;
    private readonly ulong _address;

    internal UserPointer(UserAddressSpace space, ulong address)
    {
        _space = space;
        _address = address;
    }

    internal UserMemory<T> GetMemory(int length) => new(_space, _address, length);

    public bool TryRead(out T value)
    {
        value = default;
        return GetMemory(1).TryRead(MemoryMarshal.CreateSpan(ref value, 1));
    }

    public bool TryWrite(T value) => GetMemory(1).TryWrite(MemoryMarshal.CreateReadOnlySpan(in value, 1));
}
