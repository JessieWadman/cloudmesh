using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;

namespace CloudMesh.Variant;

public readonly partial struct Value
{
    // Which of a 16-byte struct's two machine words are GC references: bit 0 = word at offset 0, bit 1 = word at
    // offset 8. 0 means "unknown" (no dynamic code), and the struct is then boxed instead.
    private static class ManagedLayout<T>
    {
        internal static readonly int Mask = DiscoverManagedLayout<T>();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Value PackManaged<T>(ref T value)
    {
        if (IntPtr.Size != 8)
            return new Value((object?)value);
        ref byte start = ref Unsafe.As<T, byte>(ref value);
        if (Unsafe.SizeOf<T>() == 8)
            return new Value(ManagedFlag<T>.Instance, Unsafe.As<byte, object?>(ref start), default);

        int mask = ManagedLayout<T>.Mask;
        if (mask == 0)
            return new Value((object?)value);
        ref byte next = ref Unsafe.Add(ref start, 8);
        switch (mask)
        {
            case 1:
                return new Value(ManagedFlag<T>.Instance, Unsafe.As<byte, object?>(ref start),
                    new Union { Low = Unsafe.ReadUnaligned<ulong>(ref next) });
            case 2:
                return new Value(ManagedFlag<T>.Instance, Unsafe.As<byte, object?>(ref next),
                    new Union { Low = Unsafe.ReadUnaligned<ulong>(ref start) });
            default:
                return new Value(Unsafe.As<byte, object?>(ref start) ?? Sentinel.NullFirstReference, Unsafe.As<byte, object?>(ref next),
                    new Union { Low = (ulong)TwoRefId<T>.Id, High = TwoRefMarker });
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool TryReadManaged<T>([MaybeNullWhen(false)] out T value)
    {
        if (IntPtr.Size == 8)
        {
            // One reference (or one reference plus 8 scalar bytes): the flag sits in _object.
            if (ReferenceEquals(_object, ManagedFlag<T>.Instance))
            {
                ReadManagedInto(out value, Unsafe.SizeOf<T>() == 8 ? 0 : ManagedLayout<T>.Mask);
                return true;
            }
            // Two references: both slots are the struct's own; the type id and marker are in the scalar buffer.
            if (Unsafe.SizeOf<T>() == 16 && _union.High == TwoRefMarker && _union.Low == (ulong)TwoRefId<T>.Id
                && _object is not TypeFlag)
            {
                ReadManagedInto(out value, 3);
                return true;
            }
        }
        value = default;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal T ReadManaged<T>() => ReadManaged<T>(Unsafe.SizeOf<T>() == 8 ? 0 : ManagedLayout<T>.Mask);

    // The mask is read once by the caller: each access to a generic static costs a class-initialisation check.
    private T ReadManaged<T>(int mask)
    {
        ReadManagedInto(out T value, mask);
        return value;
    }

    // Writes straight into the caller's storage: building a local and copying it out forces a 16-byte copy
    // that reloads two separate 8-byte stores (a store-forwarding stall).
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ReadManagedInto<T>(out T value, int mask)
    {
        Unsafe.SkipInit(out value);
        ref byte start = ref Unsafe.As<T, byte>(ref value);
        if (Unsafe.SizeOf<T>() == 8)
        {
            Unsafe.As<byte, object?>(ref start) = _second;
            return;
        }

        ref byte next = ref Unsafe.Add(ref start, 8);
        if (mask == 1)
        {
            Unsafe.As<byte, object?>(ref start) = _second;
            Unsafe.WriteUnaligned(ref next, _union.Low);
        }
        else if (mask == 2)
        {
            Unsafe.WriteUnaligned(ref start, _union.Low);
            Unsafe.As<byte, object?>(ref next) = _second;
        }
        else
        {
            Unsafe.As<byte, object?>(ref start) = ReferenceEquals(_object, Sentinel.NullFirstReference) ? null : _object;
            Unsafe.As<byte, object?>(ref next) = _second;
        }
    }

    private delegate int LayoutReader<T>(ref T sample);

    // Only the 16-byte case needs discovery. Ask the JIT for the actual managed field addresses once per T:
    // Marshal.OffsetOf describes interop layout, which can differ. Handles nested and private fields, auto
    // layout and inline arrays.
    private static int DiscoverManagedLayout<T>()
    {
        if (IntPtr.Size != 8 || Unsafe.SizeOf<T>() != 16 || !RuntimeFeature.IsDynamicCodeSupported)
            return 0;

        var method = new DynamicMethod("ValueReferenceMask", typeof(int),
            [typeof(T).MakeByRefType()], typeof(Value).Module, skipVisibility: true);
        ILGenerator il = method.GetILGenerator();
        il.Emit(OpCodes.Ldc_I4_0);
        EmitReferenceOffsets(typeof(T), () => il.Emit(OpCodes.Ldarg_0), il);
        il.Emit(OpCodes.Ret);
        T sample = default!;
        return method.CreateDelegate<LayoutReader<T>>()(ref sample);
    }

    private static void EmitReferenceOffsets(Type type, Action loadAddress, ILGenerator il)
    {
        if (type.IsPointer || type.IsFunctionPointer || type.IsPrimitive || type.IsEnum)
            return;
        if (!type.IsValueType)
        {
            // Subtract two managed addresses, then validate the offset. The emitted method never reads an
            // object or obtains its address.
            loadAddress();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Sub);
            il.Emit(OpCodes.Call, typeof(Value).GetMethod(nameof(ReferenceBit), BindingFlags.NonPublic | BindingFlags.Static)!);
            il.Emit(OpCodes.Or);
            return;
        }

        int length = type.GetCustomAttribute<InlineArrayAttribute>()?.Length ?? 1;
        foreach (FieldInfo field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        {
            for (int i = 0; i < length; i++)
            {
                int index = i;
                EmitReferenceOffsets(field.FieldType, () =>
                {
                    loadAddress();
                    il.Emit(OpCodes.Ldflda, field);
                    if (index != 0)
                    {
                        il.Emit(OpCodes.Ldc_I4, index);
                        il.Emit(OpCodes.Sizeof, field.FieldType);
                        il.Emit(OpCodes.Mul);
                        il.Emit(OpCodes.Add);
                    }
                }, il);
            }
        }
    }

    private static int ReferenceBit(nint offset) => offset switch
    {
        0 => 1,
        8 => 2,
        _ => throw new InvalidOperationException("Unexpected GC reference offset in a two-word struct.")
    };
}
