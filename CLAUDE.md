# CLAUDE.md — working notes for `logicanet`

What a new session in this repository needs before it touches anything. Keep it current: when a fact here
changes, change it in the same step.

## What this is

**Logicanet**: a fresh C# port of [Logica](https://logica-lang.github.io/) (a Datalog-family language that
compiles to SQL), targeting **only the DuckDB SQL dialect** and meant to run **inside DuckDB** as an extension.
It is not based on `D:\repos\logicasharp` (a small earlier experiment targeting T-SQL and ClickHouse, with its
own approach to recursion).

`docs/instructions.md` holds the engineering guidelines: scope, design principles (Dirac: symmetry,
conservation, representation independence, notation, correspondence; von Neumann: say where every byte lives,
what moves it, what it costs, design for the worst case), target frameworks, code style, performance, SIMD, AOT,
testing, layout. It is the user's brief cleaned up at their request (2026-12-13): parts copied from other
projects (netstandard2.0, .NET Framework, `Parquet.TestTool`, `Lib.A`, PolySharp for older targets) were
removed. Points still open are marked **Open** there and listed below; the user's answers go under "Decisions".

## The reference implementation

- `D:\repos\logica`, Python, Apache-2.0 (Copyright Google LLC). **Read-only**: never edit it.
- Analysed at commit `dd47d3089332cceaec2168a5497b08e6386d307a` (2026-12-07, "Enable stand-alone Logica
  compilation"). Cite source as `file:line` at that commit; if the reference moves, record the new commit here.
- Golden tests: `D:\repos\logica\integration_tests\` (145 `.l` programs, 140 expected outputs; ~50 are
  `duckdb_*`). The reference runs on Python 3.12 + duckdb 1.5.2, but **`logica.py` does not start on Windows**
  (`tools/proposition_repl.py` imports `readline`). Use the driver
  `docs/analysis/probes/compiler/run_patched.py <file.l> <Pred>`: it stubs `readline`, compiles, runs the plan
  through Concertina on DuckDB, and redirects the `/tmp/logical_stop_*` stop files next to itself. Delete stale
  stop files between runs: the reference never does, and a second run of the same plan gives wrong results
  (report 03 §6).
- When copying code or text from Logica, keep its Apache-2.0 license header (brief: "Preserve the original
  license header when copying runtime code").

## Targets

- **DuckDB 2.0.1** is the reference engine: only 2.0.1 has the recursive-CTE enhancements that matter.
  Source `D:\repos\fabricator-extension\duckdb` (tag v2.0.1). CLI
  `D:\repos\fabricator-extension\build\release-v2\duckdb.exe` (`-no-agent` turns off its agent output mode).
  Not 2.0.1, so don't use them for recursion claims: `D:\repos\duckdb-main` (old v1.5.3-dev), the Python
  duckdb (1.5.2), and `fabricator-extension\build\release\duckdb.exe` (v1.5.6).
- **First host: Fabricator** (`D:\repos\fabricator-extension`, on 2.0.1), a `bind_replace` table function in
  the manner of its Fluid plugin.
- **Later host: Teal** (`D:\repos\duckdb-capi2-dotnet`), work in progress, expected stable with DuckDB 2.1.
- **Stage two: incremental**, on OpenIVM (`D:\repos\openivm`) or by compiling to DbspNet
  (`D:\repos\dbsp-net`; it becomes a DuckDB extension in a separate project).
- Out of scope for now: Clingo/ASP, neural Logica (JAX), Socrates' C++ engine. Seams for them are documented in
  `docs/analysis/04-extensions.md`.

## The documents

| document | what it holds |
|---|---|
| `docs/instructions.md` | the user's brief, verbatim |
| `docs/analysis/README.md` | index of the source analysis of Logica and the integration targets |
| `docs/analysis/0N-*.md` | one report per area, with `file:line` citations into the reference |
| `docs/parser.md` | the parser port: file map, how correspondence is tested, deliberate differences, known gaps |
| `docs/core.md` | rung 2, the core program: vocabulary, negation recovery, conservation test, what is left to rung 3 |
| `docs/model.md` | rung 3, the program model: annotations, predicates, dependency graph, function table, correspondence |
| `docs/types.md` | rung 4, types: cells and unification, the walk of a clause, recursion typed per phase without unfolding, fixed defects, correspondence |

## Layout

`Logicanet.slnx`; `global.json` pins SDK 11.0.101 and the Microsoft.Testing.Platform runner. Root
`Directory.Build.props` (C# 14, nullable, implicit usings, code style enforced in the build from
`.editorconfig`), `Directory.Packages.props` (central versions: xunit.v3.mtp-v2, BenchmarkDotNet).
`src/Directory.Build.props`: `net10.0;net11.0`, `IsAotCompatible`, `TreatWarningsAsErrors`.

- `src/Logicanet.Syntax` — rung 1: parser, syntax tree, AST JSON writer.
- `src/Logicanet.Compiler` — rungs 2-6, one namespace per rung; so far `Core` (rung 2), `Model` (rung 3) and `Types`
  (rung 4).
- `test/Logicanet.Syntax.Tests` — xUnit v3; `Quirks/` holds the quirk corpus.
- `test/Logicanet.Compiler.Tests` — reads the same corpora through the manifests in `artifacts/reference/`.
- `test/Logicanet.Syntax.Benchmarks` — BenchmarkDotNet over the Logica corpus (`LOGICA_ROOT`).
- `tools/reference/` — Python drivers that produce the reference's outputs into `artifacts/reference/`
  (gitignored, generated: run them before the tests): `dump_parse.py` (`docs/parser.md`), then `dump_model.py`
  (`docs/model.md`) and `dump_types.py` (`docs/types.md`; it imports `dump_model.py`).

Build and test: `dotnet build Logicanet.slnx`; `dotnet test --project test/Logicanet.Syntax.Tests/Logicanet.Syntax.Tests.csproj`
and `dotnet test --project test/Logicanet.Compiler.Tests/Logicanet.Compiler.Tests.csproj` (both runtimes).

## State (2026-12-13)

Analysis done (reports 00–08, `docs/analysis/synthesis.md`; 08, type inference, written for rung 4). The parser is ported (`src/Logicanet.Syntax`):
its JSON output equals the reference's byte for byte on all 310 `.l` files of the checkout and on the 97-file
quirk corpus, errors included (message, location, `ShowMessage()`), on `net10.0` and `net11.0`. Splitting
questions are answered from a per-statement structure map, checked against the traversal by a differential
test; splits count before they build part lists (`docs/parser.md`, Cost: nesting near linear, infix chains still
mildly super-linear, parser allocation halved). Rung 2, the core program (`docs/core.md`): lowering and raising
are exact on both corpora. Rung 3, the program model, is complete (`docs/model.md`): annotations (typed, `@Recursive`
and `@Iteration` included), predicates, the dependency graph with the orbits of `@Recursive`, the recursion decisions
per component (style, depth, order, stop, ...), functor expansion (`@Make`; copies of recursive components keep their
origin's decisions), the function table and the DuckDB library match the reference on all 351 programs. Rung 4, types
(`docs/types.md`), is in place on branch `types`: every program typed as a DuckDB program gets the reference's outcome
and type error messages, signatures, the type of every expression of every rule, per phase of the reference's
unfolding for recursive components (recursion is typed without unfolding it), and the record type definitions, apart
from the named out-of-scope parts (socratic, neural targets, renumbered functor copies, fixpoint machinery). Eight
defects of the reference are fixed. Not yet: the per-rule pass after injection, which belongs to rung 5. Next: rung 5.

## Open questions

(none)

## Decisions

Record each with its date.

- 2026-12-13 — **Recursion: faithful by default, fixpoint by opt-in.** By default Logicanet reproduces the
  reference's bounded iteration exactly: the bound (32 rounds on DuckDB unless `@Recursive` says otherwise),
  stop conditions, and the order of rounds, so results match the golden tests, including silent truncation. A
  switch per predicate or per program selects true-fixpoint semantics, which lowers to native DuckDB recursion
  (`UNION`, `USING KEY … UNION`) where that is valid (synthesis §4).
- 2026-12-13 — **Keep quirks, fix bugs.** Observable language behaviour of the reference is reproduced (parser
  precedence such as `a * b / c` = `a * (b / c)`, the stop-scheduling overshoot, the 33 parser quirks in report
  01). Clear defects are fixed, not ported: the functor-copy stop defect, the dropped user `@Ground`,
  hash-seed-dependent order, the stale stop file, and DuckDB library functions broken in the reference (`Sort`,
  `Median`, `DateAddDay`, …). Each divergence is documented and its golden regenerated.
- 2026-12-13 — **Frameworks: `net10.0;net11.0`, C# 14, glue per host.** The core libraries target
  `net10.0;net11.0` with C# 14 and reference no host. Each DuckDB adapter is a separate project that uses what its
  host needs (the Teal adapter `net11.0`/C# 15). Fabricator's framework-dependent `net8.0` payload is not
  supported. No PolySharp.
- 2026-12-13 — **License: Apache-2.0**, like the reference. `LICENSE` is Logica's text unchanged; `NOTICE`
  credits Logica. A file ported or derived from Logica keeps Google's original header and adds a line saying
  it was changed (Apache-2.0 §4(b)), e.g. "Ported to C# for Logicanet; changed from the original."
- 2026-12-13 — **The Fabricator adapter lives here**: a `Logicanet.Fabricator` project referencing
  `Fabricator.Abstractions`, deployed as a folder plugin with a `fabricator-plugin.json` manifest (report 05 §6).

- 2026-12-13 — **DbspNet may be extended for Logica.** Where Logica needs more recursion support than DbspNet
  has (report 07: today one linear, set-semantic relation per recursive CTE; no mutual recursion, no
  aggregation or negation inside recursion), Feldera and its `dbsp` crate (the Rust reference) may be cloned
  for study, DbspNet enhanced, and the changes offered upstream. That work belongs to the DbspNet projects, not
  to this repository; Logicanet supplies the IR and the lowering to DbspNet's `LogicalPlan`.

## How we work

- **Until the port has a good base**, agents that analyse the Logica source run on the Fable model at high
  effort, and all other agent work runs on Opus at extra-high effort. Once the base is in place, Opus continues
  alone (user, 2026-12-13). When unsure whether that point has been reached, ask.
- Agents write reports to the session scratchpad, which is temporary: copy finished reports and their probe
  scripts into `docs/analysis/` (probes under `docs/analysis/probes/`) before they are lost.

## This machine

- .NET SDKs 10.0.404/10.0.405 and 11.0.101. Python 3.12.12 with duckdb 1.5.2.
- `rtk` (asked for by the user's global CLAUDE.md) is not installed: commands run without it.
