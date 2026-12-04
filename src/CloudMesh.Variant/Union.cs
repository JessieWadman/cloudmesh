using System.Runtime.InteropServices;

namespace CloudMesh.Variant;

public readonly partial struct Value
{
    /// <summary>
    /// The 16-byte scalar buffer. Two plain words (not an overlapped explicit layout): the JIT can keep a
    /// <see cref="Value"/> in registers, which an explicit-layout struct prevents.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Union
    {
        internal ulong Low;
        internal ulong High;
    }
}
