# Logicanet — engineering guidelines

How code in this repository is written. Cleaned up on 2026-12-13 from the user's original brief, which had been
assembled from other projects; references that belonged to those projects (netstandard2.0, .NET Framework,
`Parquet.TestTool`, `Lib.A`) are removed. The user's decisions on the points that were open are recorded in `CLAUDE.md` → "Decisions".

## Goal and scope

Logicanet is a fresh C# port of Logica (reference: `D:\repos\logica`, Python, Apache-2.0). It is not based on
`D:\repos\logicasharp`.

- **One SQL dialect: DuckDB.** Other platforms are reached through DuckDB extensions, so Logicanet emits DuckDB
  SQL only, including its composite types (STRUCT, LIST, MAP), JSON and recursive CTEs.
- **Runs inside DuckDB.** First through the Fabricator extension (DuckDB 2.0.1), as a table function that
  compiles a Logica program and hands DuckDB the SQL to plan in place of the call (`bind_replace`, like DuckDB's
  own `query()`). Later through Teal (`D:\repos\duckdb-capi2-dotnet`, expected stable with DuckDB 2.1). The
  goal is a "Logica view": a DuckDB view whose definition is a Logica program.
- **Recursion** is the hard part: the Python reference partly executes it in the host, outside SQL. How much of
  it DuckDB 2.0.1's recursive CTEs can carry, and what must stay a host-driven loop, is decided from the
  analysis in `docs/analysis/`.
- **Stage two: incremental maintenance**, on OpenIVM or by compiling to DbspNet (DBSP/Feldera theory). The
  compiler's intermediate representations must not block this.
- **Out of scope for now:** Clingo/ASP, neural Logica (JAX), the Socrates C++ engine. Their seams are kept
  (`docs/analysis/04-extensions.md`).

## Design principles

**Dirac — a design is right when it is beautiful**, and beauty has a working definition. These five are
independent of each other:

- **Symmetry**: say what stays the same under a transformation.
- **Conservation**: say what is never created or lost.
- **Representation independence**: one state, many pictures, with explicit transformations between them.
- **Notation**: true statements are short, and false ones cannot be written.
- **Correspondence**: the design reduces to the known one in every limit, and its structure predicts what is
  missing. For Logicanet, the known one is the Python reference: same program, same results.

**von Neumann — describe the machine.** Say where every byte lives, what moves it, what each move costs, and
design for the worst case.

## Target frameworks and language

- **Libraries and tests: `net10.0` and `net11.0`.** Fabricator's framework-dependent `net8.0` payload is not
  supported (decided 2026-12-13).
- **C# 14** in the core libraries. Host adapters are separate projects and use what their host needs: the Teal
  adapter is `net11.0`/C# 15. The core never references a host.
- No older targets, so no PolySharp. If an older target is ever added, PolySharp covers the language
  polyfills, and anything it does not cover goes in a `Polyfills/` folder.
- Use modern language features freely: primary constructors, collection expressions (`[1, 2, 3]`), `ref struct`
  interfaces and `allows ref struct`, list/property/relational patterns, `nameof` on type parameters, the
  `field` keyword, `params ReadOnlySpan<T>` overloads, static abstract/virtual interface members.

## License

Logicanet is Apache-2.0 (`LICENSE`, `NOTICE`). Logica is Apache-2.0, Copyright Google LLC. When code or text is
taken from it, keep its license header and add a line saying the file was changed (Apache-2.0 §4(b)). Keep such
copies minimal and focused: only what is needed.

## Code style

- **File-scoped namespaces**: `namespace Foo;`, never `namespace Foo { }`.
- **Nullable reference types** enabled everywhere. Annotate every public signature. Use `!` only where the
  compiler cannot prove non-null and you have verified it, never to silence a warning.
- **Implicit usings** enabled in every project; do not re-declare the common `System.*` namespaces.
  Hand-written `global using` is only for a deliberate alias that resolves a name collision, never to save
  typing.
- **`var`** when the type is obvious from the right-hand side; an explicit type when that is clearer.
- **Expression-bodied members** for single-expression properties, methods and operators.
- **Access modifiers** always explicit.
- **No target-typed `new()`.**
- **Braces** on single-statement blocks.

## Performance

Performance is the primary design consideration. When in doubt, take the faster approach and document the
trade-off.

1. **Allocations are the enemy.** Minimise heap allocations, especially on hot paths. Prefer stack allocation,
   pooling and value types.
2. **Measure, don't guess.** Back performance claims with BenchmarkDotNet.
3. **Optimise for .NET 10 first.** .NET 11-only APIs go behind `#if NET11_0_OR_GREATER` with a .NET 10 path.
4. **Inlining**: keep hot-path methods small. `[MethodImpl(MethodImplOptions.AggressiveInlining)]` only where a
   benchmark shows a gain, never speculatively.
5. **Branch layout**: the common case first. `[MethodImpl(MethodImplOptions.NoInlining)]` on cold throw helpers.
6. **Seal** every class not designed for inheritance.

### Memory and spans

- `Span<T>` / `ReadOnlySpan<T>` for short-lived processing: parsing, slicing, transforming.
- `Memory<T>` / `ReadOnlyMemory<T>` where data must cross an `await`.
- `stackalloc` for small buffers on hot paths, always guarded by a size threshold with an `ArrayPool<T>`
  fallback:

```csharp
const int StackAllocThreshold = 256;
byte[]? rentedArray = null;
Span<byte> buffer = length <= StackAllocThreshold
    ? stackalloc byte[length]
    : (rentedArray = ArrayPool<byte>.Shared.Rent(length));
try
{
    // use buffer[..length]
}
finally
{
    if (rentedArray is not null)
    {
        ArrayPool<byte>.Shared.Return(rentedArray);
    }
}
```

- `ArrayPool<T>.Shared` for temporary arrays, always returned in a `finally` (or by a helper that guarantees it).
- No LINQ on hot paths: use `for`/`foreach` over spans or arrays.
- Build strings with `string.Create`, a pooled `StringBuilder` or interpolated string handlers, never by
  concatenation in a loop.

### Value types

- `readonly struct` for small immutable data; `ref struct` for types that must stay on the stack (tokenizers,
  span enumerators).
- Implement `IEquatable<T>` on value types to avoid boxing.
- Keep structs at about 16 bytes or less; pass larger ones by `in` or `ref`.

### Text

- `ReadOnlySpan<char>` for parsing and searching.
- `string.Equals(a, b, StringComparison.Ordinal)` where the comparison kind matters.
- `SearchValues<char>` or `IndexOfAny` over known character sets instead of character-by-character scans.

## SIMD

Use `Vector128<T>` / `Vector256<T>` / `Vector512<T>` from `System.Runtime.Intrinsics` for bulk work (scanning,
hashing, transcoding):

- Prefer the cross-platform `Vector128/256/512` APIs over ISA-specific classes (`Sse2`, `Avx2`).
- Guard with `Vector128.IsHardwareAccelerated` / `Vector256.IsHardwareAccelerated` and fall back to scalar code.
- Structure buffer loops in three tiers:

```csharp
// 1. Wide SIMD (Vector256-sized chunks)
while (remaining >= Vector256<byte>.Count) { /* ... */ }

// 2. Narrow SIMD or unrolled scalar (Vector128-sized chunks, or 4 at a time)
while (remaining >= Vector128<byte>.Count) { /* ... */ }

// 3. Scalar tail
while (remaining > 0) { /* ... */ }
```

- Where it is performance-critical, align input to vector boundaries to avoid split cache-line loads.

## Native AOT

All code is Native AOT compatible, and this is a build gate, not advice: `src/Directory.Build.props` sets
`IsAotCompatible` and `TreatWarningsAsErrors` for every library target framework, so any trim/AOT warning
(IL2xxx/IL3xxx) fails the build.

- No `System.Reflection.Emit`, no runtime code generation, no compiled expression trees, no `dynamic`.
- Minimise reflection. Where it is unavoidable, annotate it (`[DynamicallyAccessedMembers]`,
  `[RequiresUnreferencedCode]`, `[UnconditionalSuppressMessage]` with a justification).
- Prefer source generators: `System.Text.Json` source generation (with no reflection fallback, so every
  serialised type must be registered in its `JsonSerializerContext`), `[GeneratedRegex]`, `LoggerMessage`.
- Don't rely on unreferenced types being preserved. Check with `<PublishTrimmed>true</PublishTrimmed>` and
  `<TrimmerSingleWarn>false</TrimmerSingleWarn>`.

## Unsafe code

Prefer safe code. `unsafe` (including `Unsafe.*` and `MemoryMarshal` reinterpretation) is acceptable only when
all three hold:

1. A benchmark proves a meaningful gain.
2. The unsafe region is small and clearly bounded.
3. A comment explains why it is needed and which invariants must hold.

Typical acceptable uses: `Unsafe.As<TFrom, TTo>` between compatible types, `Unsafe.Add` /
`Unsafe.ReadUnaligned` for buffer processing, `MemoryMarshal.GetReference` for pointer arithmetic over a span,
`Unsafe.SkipInit<T>` to avoid redundant zeroing.

## Conditional compilation

| Symbol | When defined |
|---|---|
| `NET10_0_OR_GREATER` | .NET 10 and later: every target today |
| `NET11_0_OR_GREATER` | .NET 11 and later: guard .NET 11-only APIs |

Define finer-grained symbols in the `.csproj` where needed:

```xml
<PropertyGroup Condition="'$(TargetFramework)' == 'net11.0'">
  <DefineConstants>$(DefineConstants);HAS_SOME_NET11_API</DefineConstants>
</PropertyGroup>
```

## Testing

- Test projects run on `net11.0` and `net10.0`; every test passes on both. Skip framework-specific tests with
  conditional attributes or `#if`, never by deleting them.
- Test both the optimised and the fallback path (SIMD and scalar), not only the one that runs on the dev machine.
- **Correspondence tests** against the Python reference: Logica's `integration_tests/` programs and their golden
  outputs are the oracle for compiled SQL and for results.

## Benchmarks

- BenchmarkDotNet for all performance-sensitive code, on the library target frameworks
  (`--runtimes net10.0 net11.0`).
- Use realistic data sizes, not only ten-element micro-benchmarks.
- `BenchmarkDotNet.Artifacts/` is gitignored: quote the numbers that matter in the commit message or a note
  under `docs/`.
- A performance change comes with before/after numbers.

## Project layout

```
src/
  Logicanet.<Area>/
    Internal/           # internal helpers, code taken from the reference
    Polyfills/          # only if an older target framework is ever added
    *.cs
test/                   # singular; benchmarks live here too
  Logicanet.<Area>.Tests/
  Logicanet.<Area>.Benchmarks/
docs/
```
