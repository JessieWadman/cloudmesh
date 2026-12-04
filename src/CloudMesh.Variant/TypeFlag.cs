using System.Runtime.CompilerServices;

namespace CloudMesh.Variant;

public readonly partial struct Value
{
    /// <summary>
    /// Identifies the inline case stored in a <see cref="Value"/>. A flag instance sits in <c>_object</c>
    /// (or, for two-reference structs, is found through <see cref="FlagRegistry"/>) and carries the
    /// per-type behaviour: reading, boxing, equality, hashing and formatting.
    /// </summary>
    internal abstract class TypeFlag
    {
        protected TypeFlag(Type type)
        {
            Type = type;
            Kind = Classify(type);
        }

        public Type Type { get; }
        public ValueKind Kind { get; }

        public abstract object ToObject(in Value value);
        public abstract bool Equal(in Value left, in Value right);
        public abstract int Hash(in Value value);
        public abstract string? Format(in Value value);
    }

    internal abstract class TypeFlag<T> : TypeFlag
    {
        protected TypeFlag() : base(typeof(T)) { }

        public abstract T To(in Value value);

        public override object ToObject(in Value value) => To(in value)!;

        // Typed equality through the payload's own comparer: decimal scale, signed zero and NaN follow
        // T.Equals, and nothing is boxed.
        public override bool Equal(in Value left, in Value right)
            => right.TryGetValue<T>(out T? other) && EqualityComparer<T>.Default.Equals(To(in left), other);

        public override int Hash(in Value value) => EqualityComparer<T>.Default.GetHashCode(To(in value)!);

        public override string? Format(in Value value) => To(in value)!.ToString();
    }

    /// <summary>An unmanaged struct (primitive, enum, Guid, decimal, any odd size up to 16 bytes) held in the scalar buffer.</summary>
    internal sealed class StraightCastFlag<T> : TypeFlag<T>
    {
        internal static readonly StraightCastFlag<T> Instance = new();

        public override T To(in Value value) => value.ReadInline<T>();
    }

    /// <summary>A struct of at most 16 bytes that contains GC references; the references live in GC-tracked slots.</summary>
    internal sealed class ManagedFlag<T> : TypeFlag<T>
    {
        internal static readonly ManagedFlag<T> Instance = new();

        public override T To(in Value value) => value.ReadManaged<T>();
    }

    /// <summary>
    /// Flags of two-reference structs cannot occupy <c>_object</c> (both reference slots hold the struct's
    /// own references), so they are found by a small id kept in the scalar buffer.
    /// </summary>
    internal static class FlagRegistry
    {
        private static TypeFlag?[] s_flags = new TypeFlag?[16];
        private static int s_count;
        private static readonly object s_lock = new();

        internal static int Register(TypeFlag flag)
        {
            lock (s_lock)
            {
                if (s_count + 1 >= s_flags.Length)
                {
                    var grown = new TypeFlag?[s_flags.Length * 2];
                    Array.Copy(s_flags, grown, s_flags.Length);
                    Volatile.Write(ref s_flags, grown);
                }
                s_flags[++s_count] = flag;
                return s_count;
            }
        }

        internal static TypeFlag Get(int id) => Volatile.Read(ref s_flags)[id]!;
    }

    internal static class TwoRefId<T>
    {
        internal static readonly int Id = FlagRegistry.Register(ManagedFlag<T>.Instance);
    }
}
