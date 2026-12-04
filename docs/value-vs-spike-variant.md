# `Value` versus the expression-mapping spike's `Variant`

CloudMesh has one union, `CloudMesh.Variant.Value`. The expression-mapping spike carried its own `Variant`
(C# 15 `[Union]`, 40 bytes). This note compares the two as they stood before the merge, lists what each handled
that the other did not, and records what `Value` now does. Every row in the edge-case table is backed by a test
in `test/CloudMesh.Variant.Tests`.

Measured on .NET 11.0.0, x64, Release, `DOTNET_TieredCompilation=0`, one noisy desktop machine: the harness is
`benchmarks/ValueMeasurements` (the spike's `Checks/Measurements.cs` workload, ported to `Value`; the spike column
is its own harness). Each timing is the median of seven samples of 262,144 items; allocation is
`GC.GetAllocatedBytesForCurrentThread()` after warm-up. Run to run noise is roughly 10 to 20 percent.

## Layout

| | `Value` before | spike `Variant` | `Value` now |
|---|---|---|---|
| Size on x64 | 24 bytes | 40 bytes | 32 bytes |
| Fields | `object` + 16-byte overlapped `Union` (`LayoutKind.Explicit`) | case tag + two `object` slots + 16 scalar bytes (plain sequential) | tag/payload `object` + `object` slot + 16 scalar bytes (plain sequential) |
| JIT can enregister | no (explicit layout is never promoted) | yes | yes |
| Inline capacity | unmanaged structs up to 16 bytes | any struct up to 16 bytes | any struct up to 16 bytes |

The explicit-layout struct was the dominant cost of the old `Value`: create and read of an `int` took 7.7 ns and
`Value[]` writes went through memory. Two plain words in a sequential struct fixes that without more bytes than the
inline cases need. The spike pays 8 more bytes per `Value` for a separate case tag; `Value` keeps the tag in the
first object slot (the type flag, or the payload itself for references) and, only for a struct with two object
references, records a type id and a marker in the scalar buffer.

## Cases

| Case | `Value` before | spike | `Value` now |
|---|---|---|---|
| primitives, enums, `Guid`, `decimal` | inline | inline | inline |
| `nint`, `nuint`, `Int128`, `UInt128`, `Half`, `DateOnly`, `TimeOnly`, `TimeSpan` | `Create<T>` inline for unmanaged, no constructors or conversions | inline | inline, with constructors, conversions and union cases |
| `DateTimeOffset` | inline only for UTC or quarter-hour offsets between 1800 and the packed maximum; otherwise boxed (32 B) | inline, any offset and date | inline, any offset and date |
| struct with one reference + scalar | boxed (32 B) | inline (GC slot + bits) | inline |
| struct with two references | boxed (32 B) | inline (probed layout mask) | inline (same probe) |
| struct over 16 bytes | boxed once | boxed once | boxed once |
| `ArraySegment<byte>` / `<char>` | inline, array identity kept | inline via managed layout | inline, array identity kept; never confused with the array |
| `Nullable<T>` through unconstrained `T` | primitives, `decimal?`, `Guid?` inline; any other `Nullable<U>` boxed (24 B) | inline for every `U` via typed codec | inline for every `U` (direct for the 24 scalar types, typed codec otherwise) |
| reference types | by identity | by identity | by identity |

Two-reference structs need three slots (the two references and a way to name the type). `Value` has two object
slots, so such a struct stores its references in both and writes the type id and a marker into the scalar buffer.
A null first reference is replaced by a private sentinel so `_object` is non-null for every present value. The
marker is checked before a reference payload is trusted, and a flagged inline value is always recognised first, so
no payload can be mistaken for the other.

## Equality, hashing, pattern matching, coercion

| | `Value` before | spike | `Value` now |
|---|---|---|---|
| `Equals` / `==` | inherited `ValueType.Equals` (reflection over fields) | typed, via the payload's comparer | typed, via the payload's comparer |
| `GetHashCode` | inherited: the first field's hash, so every `int` hashed alike (`hash(5) == hash(6)`) | typed | typed |
| decimal scale (`1.0m` vs `1.00m`) | not equal (different bits) | equal, same hash | equal, same hash |
| signed zero (`0.0` vs `-0.0`) | not equal | equal, same hash, bits preserved on read | equal, same hash, bits preserved on read |
| inline versus the same value boxed | not equal | equal, same hash | equal, same hash |
| `int` versus `long` | n/a | never equal | never equal |
| read as an interface or `object` | `object` only | any assignable type (boxes) | any assignable type (boxes) |
| C# 15 `[Union]` / `IUnion` | yes (net11.0 only, member-provider form) | yes (net11.0 only) | yes (net11.0 only), plus the new scalar cases |
| `TryCoerce<T>` | none | numeric matrix, invariant text, ISO date/time, exact bounds | same implementation, zero allocation |
| inspection | `Type` (`System.Type`) | `Type` (kind), `ValueType`, `IsInline` | `Type` (`System.Type`, as before), `Kind`, `IsInline` |

## Edge cases, with their tests

Handled only by the spike (now handled by `Value`):

| Edge case | Test |
|---|---|
| struct with one or two references inline, GC safe under compacting GC and weak references | `SpikeUnionChecks.MovingGc`, `OtherManagedLayouts` |
| nested fields, inline arrays, explicit and auto layout, function pointers | `SpikeUnionChecks.MovingGc`, `OtherManagedLayouts` |
| odd sizes 3, 7, 9, 15, 16, 17 | `SpikeUnionChecks.OddSizedStructs` |
| exact `Nullable<T>` forwarding for any struct | `SpikeUnionChecks.MissingAndNullable`, `ValueAllocationTests.ForwardAndReadUnlistedNullableStruct` |
| `DateTimeOffset` round trip, any offset, extreme dates | `SpikeUnionChecks.Primitives`, `DateTimeOffsetTests.EveryOffsetIsStoredInlineWithoutBoxing` |
| decimal scale, signed zero, NaN equality and hashing | `ValueEqualityAndEdgeCaseTests.DecimalScale...`, `SignedZero...` |
| inline equals boxed, same hash | `ValueEqualityAndEdgeCaseTests.InlineAndBoxedValuesAreEqual...` |
| scalar coercion matrix, invariant culture, integer bounds | `CoercionTests` |
| reading an inline struct as `IEquatable<T>`, `Enum` | `SpikeUnionChecks.ReferenceAndPatterns`, `Primitives` |
| zero-allocation create, read, equality, hashing, coercion | `ValueAllocationTests`, `CoercionTests` |

Handled only by the old `Value` (kept):

| Edge case | Test |
|---|---|
| implicit and explicit conversion operators for every scalar, `Value v = (int?)null` | `ValueEqualityAndEdgeCaseTests.ConversionOperatorsRoundTripEveryScalar` |
| `ArraySegment` over the original array, `(0,0)` segment, never read as the whole array | `ValueEqualityAndEdgeCaseTests.SegmentsKeepTheArrayIdentityAndBounds` |
| `Type` as `System.Type`, `ToString` renders the carried value | `ValueEqualityAndEdgeCaseTests.ToStringRendersTheCarriedValue`, `KindAndType...` |
| compact packed `DateTimeOffset` (removed: it boxed the offsets it could not pack) | `DateTimeOffsetTests` |

New edge cases found while merging:

| Edge case | Test |
|---|---|
| a two-reference struct whose reference is a boxed `int` or a `string` is not read as that `int` or `string` | `ValueEqualityAndEdgeCaseTests.TwoReferenceStructWhoseReferenceIsABoxedValue...` |
| two-reference struct with a null first reference, and with both null | `TwoReferenceStructWithNullFirstReferenceRoundTrips`, `SpikeUnionChecks.MovingGc` |
| a reference held only by a `Value` is released once the `Value` is gone | `SpikeUnionChecks.OtherManagedLayouts` |
| `Equals(object)` with an object that is already a boxed `Value` | `SpikeUnionChecks.ReferenceAndPatterns` |

## Measurements

ns/op and bytes/op per stored or inspected item, same workload. "Before" is `Value` at `fd3bfe1`.

| Operation | Before ns | Before B | Spike ns | Spike B | Now ns | Now B |
|---|---:|---:|---:|---:|---:|---:|
| Create + read int | 7.71 | 0 | 1.69 | 0 | 1.46 | 0 |
| Create + read Point (16 bytes) | 8.28 | 0 | 1.75 | 0 | 1.49 | 0 |
| Create + read mixed struct (ref + long) | 18.97 | 32 | 2.84 | 0 | 3.18 | 0 |
| Create + read two-reference struct | 12.03 | 32 | 4.00 | 0 | 4.75 | 0 |
| Forward + read `int?` through `T` | 14.35 | 0 | 6.95 | 0 | 7.68 | 0 |
| Create + read DateTimeOffset | 17.07 | 32 | 1.86 | 0 | 1.87 | 0 |
| Forward + read `Guid?` through `T` | 39.52 | 0 | 8.81 | 0 | 7.73 | 0 |
| Create + read class reference | 14.44 | 0 | 2.57 | 0 | 2.32 | 0 |
| Concrete `int` pattern (prepared) | 0.64 | 0 | 0.43 | 0 | 0.51 | 0 |
| Concrete custom `Point` pattern (prepared) | 12.13 | 32 | 13.82 | 32 | 21.02 | 32 |
| Inline value read as `object` (boxing) | 18.40 | 24 | 13.10 | 24 | 13.86 | 24 |
| Create + read 24-byte struct | 9.82 | 40 | 12.71 | 40 | 5.87 | 40 |
| Unlisted nullable struct through `T` | 13.58 | 24 | not measured | 0 (asserted) | 16.82 | 0 |
| `Equals` int (prepared) | n/a | n/a | n/a | n/a | 4.54 | 0 |
| `GetHashCode` decimal (prepared) | n/a | n/a | n/a | n/a | 7.67 | 0 |
| `Equals` Point (prepared) | n/a | n/a | n/a | n/a | 4.75 | 0 |
| `TryCoerce` int to `decimal?` | n/a | n/a | n/a | n/a | 70.03 | 0 |

Rows where `Value` is not yet at least as fast as the spike, and why:

- Two-reference struct (4.75 vs 4.00), mixed struct (3.18 vs 2.84): `Value` has two object slots, not three, so
  a two-reference struct needs a marker and id check on read, and the type id costs one more static access. 0 B/op
  as in the spike.
- `int?` through `T` (7.68 vs 6.95): within run-to-run noise of the spike's codec; both pay the generic
  `Nullable<T>` forwarding.
- Custom `Point` pattern (21.0 vs 13.8) and read-as-`object` (13.9 vs 13.1): both designs must box here
  (32 B and 24 B per item, identical). `Value` is slower because reading an inline value as a reference first
  rules out a flag with a class-hierarchy check, which the spike avoids by having a dedicated tag field. This is
  the price of the 8 bytes saved per `Value`. Declaring a concrete `TryGetValue(out Point)` (as for the built-in
  cases) makes the pattern non-boxing.
- Unlisted nullable struct (16.8 vs 13.6 before): before it boxed 24 B per item; now it allocates nothing but
  dispatches through one typed adapter per `Nullable<U>`.

The old `Value` allocated 32 B per item for two-reference and mixed structs, any non-quarter-hour
`DateTimeOffset`, and 24 B for unlisted nullable structs; all of these are now zero.

## Breaking changes

Source compatible: every public constructor, conversion operator, `Create<T>`, `TryGetValue<T>`, `As<T>`, `Type`,
`IsNull`, `HasValue`, `IUnionMembers` member.

Changed or added, with consequences:

1. `Value` is 32 bytes (was 24) and no longer `LayoutKind.Explicit`. Anything that depends on its size or layout
   (arrays of `Value` sized by hand, `Unsafe.SizeOf<Value>()` assumptions, interop) must be rebuilt. Assemblies
   compiled against 2.0.x keep working binary-wise; only memory per field grows by 8 bytes.
2. `Value` now implements `IEquatable<Value>`; `Equals`, `GetHashCode`, `==` and `!=` are typed. Code that relied on
   the old reflection-based `ValueType.Equals` (for example `Value(1.0m) != Value(1.00m)`) sees different results.
   Dictionary keys and `HashSet<Value>` now behave sensibly.
3. `DateTimeOffset` is always stored inline and whole. The quarter-hour packing, `PackedDateTimeOffset`,
   `TypeFlags` and `NullableTemplate` (all `internal`) are removed; `Value.Union` is now two plain `ulong`s.
4. Reading an inline value as an assignable reference type (`object`, interfaces, `Enum`, `ValueType`) succeeds
   for every inline case, not only `object`. A two-reference struct is no longer reachable as its first reference.
5. `Create<T>(T)` for `ArraySegment<byte>` or `<char>` with a null array still throws `ArgumentNullException`.
6. New public surface: `ValueKind`, `Value.Kind`, `IsInline`, `InlineCapacity`, `ToObject()`,
   `TryGetReferenceOrNull<T>`, `TryCoerce<T>`, `Create(object?)`, `Equals<T>(T?)`, `IEquatable<Value>`, constructors
   and conversions for `nint`, `nuint`, `Int128`, `UInt128`, `Half`, `DateOnly`, `TimeOnly`, `TimeSpan`, `Guid`,
   `decimal`, and (net11.0) the matching `IUnionMembers` cases.

Targets: net8.0 to net11.0 all build. Only the `[Union]`/`IUnion` surface is gated to net11.0. The two-reference
probe uses `DynamicMethod` and falls back to boxing when dynamic code is unavailable (as the spike does); 32-bit
processes box structs that contain references.

## Verification

- CloudMesh: `dotnet test -f net10.0` 375 passed, `-f net11.0` 421 passed (Debug and Release). The net8.0 and
  net9.0 builds compile; their runtimes were not installed on the measuring machine.
- The spike's 408 union checks are ported as `SpikeUnionChecks`; its coercion tests as `CoercionTests`; allocation
  guarantees as `ValueAllocationTests`.
- Primodel (`app`, `main` at 7ec645976) built against the locally packed `CloudMesh.Variant` with
  `dotnet build Primodel.sln -m:1 --no-incremental` (0 errors, 0 warnings) and the default `dotnet test`: 31,684
  tests, 0 failed, 25,421 passed, 6,263 skipped. No Primodel source change was needed.
