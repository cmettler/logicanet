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
  `duckdb_*`). Run the reference with Python 3.12 + duckdb 1.5.2 from `D:\repos\logica`, e.g.
  `python logica.py <file.l> print <Pred>` (SQL) or `run` (execute).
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

## State (2026-12-13)

Analysis done, no code yet. Reports 00–07 and `docs/analysis/synthesis.md` are complete; the synthesis ends
with the questions for the user. Next: record the answers below, then start with the parser (faithful port
plus AST JSON differential tests, see synthesis §7).

## Open questions

To be completed from the synthesis. Known already:
- Target frameworks: the guidelines say `net10.0;net11.0`. Fabricator ships `net11.0;net10.0;net8.0` and its
  framework-dependent payload has a `net8.0` floor (`docs/analysis/05-fabricator.md` §6), so a net10-only
  library would not load there. Add `net8.0` (some C# 14 features, e.g. `allows ref struct`, need a newer
  runtime), or keep net10+ and accept that payload is unsupported?
- C# 14 per the guidelines; Teal uses C# 15 and the .NET 11 SDK here supports it.

## Decisions

Record each with its date.

- 2026-12-13 — **DbspNet may be extended for Logica.** Where Logica needs more recursion support than DbspNet
  has (report 07: today one linear, set-semantic relation per recursive CTE; no mutual recursion, no
  aggregation or negation inside recursion), Feldera and its `dbsp` crate (the Rust reference) may be cloned
  for study, DbspNet enhanced, and the changes offered upstream. That work belongs to the DbspNet projects, not
  to this repository; Logicanet supplies the IR and the lowering to DbspNet's `LogicalPlan`.

## This machine

- .NET SDKs 10.0.404/10.0.405 and 11.0.101. Python 3.12.12 with duckdb 1.5.2.
- `rtk` (asked for by the user's global CLAUDE.md) is not installed: commands run without it.
