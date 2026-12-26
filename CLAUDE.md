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
  `duckdb_*`). Since 2026-12-14 the reference's programs, goldens, tutorials, examples and test drivers are copied into
  `corpus/logica/` (`tools/reference/copy_corpus.py`, LF line endings, otherwise unchanged; `corpus/logica/README.md`):
  the tests read the parse corpus from there, and `CorpusCopyTests` checks the copy against the checkout. Generating
  the reference's outputs (`tools/reference/dump_*.py`) still runs the reference implementation in its checkout. The reference runs on Python 3.12 + duckdb 1.5.2, but **`logica.py` does not start on Windows**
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
| `docs/grammar.md` | the second parser (U3): tokenizer and Pratt, its grammar, what it takes from the reference, what it accepts beyond it, where it differs on purpose, errors with line and column |
| `docs/core.md` | rung 2, the core program: vocabulary, negation recovery, conservation test, what is left to rung 3 |
| `docs/model.md` | rung 3, the program model: annotations, predicates, dependency graph, function table, correspondence |
| `docs/types.md` | rung 4, types: cells and unification, the walk of a clause, recursion typed per phase without unfolding, fixed defects, correspondence |
| `docs/queries.md` | rung 5, conjunctive queries: extraction, injection, elimination, subqueries, recursion per phase, the second type pass, choices, correspondence |
| `docs/algebra.md` | rung 6, relational algebra: operators, placement, the Fixpoint node and its loop rule, plans, choices, fixed defects, correspondence |
| `docs/sql.md` | rung 7, DuckDB SQL and the execution plan: the tree, printer and function table, statements and loops, setup, macros, the host interface, choices, fixed defects, correspondence on results |
| `docs/fabricator.md` | the Fabricator adapter: `logica`, `logica_file`, `logica_execute`, `CALL logica_run`; how a call runs (one SELECT, at execution, at bind), building and deploying, how it is checked, limits |
| `docs/recursion.md` | for users: the modes of `@Recursive`, each with a tested example, and which run natively in DuckDB |
| `docs/extensions.md` | for users: the reference's example extensions (timeline, tkp, mergekv) as the adapter's functions, how a program uses them (a tested example of pulses), how they are checked |
| `docs/duckdb-functions.md` | for users: calling DuckDB's functions, macros, aggregates and table functions from Logica, which name wins, arguments, limits; tested examples |
| `docs/deferred.md` | the review of the deferred items of all rungs: features not built, the user's ideas, divergences, test gaps, cost; the decision per item |
| `docs/dbsp.md` | step 5 of report 13: a goal as a DbspNet program (SQL text), what the DbspNet target prints another way, how it is checked (the ledgers), the gaps measured on DbspNet |

## Layout

`Logicanet.slnx`; `global.json` pins SDK 11.0.101 and the Microsoft.Testing.Platform runner. Root
`Directory.Build.props` (C# 14, nullable, implicit usings, code style enforced in the build from
`.editorconfig`), `Directory.Packages.props` (central versions: xunit.v3.mtp-v2, BenchmarkDotNet).
`src/Directory.Build.props`: `net10.0;net11.0`, `IsAotCompatible`, `TreatWarningsAsErrors`.

- `src/Logicanet.Syntax` — rung 1: parser, syntax tree, AST JSON writer; `Internal/Grammar` holds the second parser
  (`docs/grammar.md`), chosen with `ParseOptions.Parser`.
- `src/Logicanet.Compiler` — rungs 2-7, one namespace per rung: `Core` (rung 2), `Model` (rung 3), `Types` (rung 4),
  `Queries` (rung 5), `Algebra` (rung 6) and `Sql` (rung 7); `Dbsp` lowers rung 7's plan to a DbspNet program (text
  only, `docs/dbsp.md`). `Model/DuckDbFunctions.tsv` is DuckDB 2.0.1's function
  list (U2), embedded; `DuckDbCatalogTests` keeps it equal to DuckDB.NET's (`LOGICANET_WRITE_CATALOG=1` rewrites it).
- `src/Logicanet.Functions` — the reference's example extensions (timeline, tkp, mergekv) ported to C# (F9), plain .NET,
  no dependency; the adapter registers them as DuckDB functions.
- `src/Logicanet.Fabricator` — the Fabricator adapter (`docs/fabricator.md`): references `Fabricator.Abstractions.dll`
  from the host's payload (`FabricatorPayloadDir`, default `../fabricator-extension/build/release-v2/…`) and
  Apache.Arrow 23.0.0, neither copied; packs `bin/<configuration>/Logicanet.Fabricator.<framework>.plugin.zip`.
- `corpus/logica/` — the reference's programs, goldens, tutorials, examples and integration test drivers at
  `dd47d30` (Apache-2.0, Google LLC), the parse corpus's sources and import root.
- `test/Logicanet.Syntax.Tests` — xUnit v3; `Quirks/` holds the quirk corpus.
- `test/Logicanet.Compiler.Tests` — reads the same corpora through the manifests in `artifacts/reference/`; runs
  rung 7's SQL on DuckDB 2.0.1 through DuckDB.NET (`DuckDbHost`, capped at 2 GB, no spilling). `Expected/` holds the
  committed expectations the oracle cannot give (probes of vertical and horizontal recursion, fixed defects).
- `test/Logicanet.Fabricator.Tests` — the adapter in DuckDB 2.0.1 with Fabricator, run as its command line
  (`FABRICATOR_BUILD`, default `../fabricator-extension/build/release-v2`; skipped without it): every corpus goal both
  ways against rung 7, and the functions on small programs.
- `test/Logicanet.Dbsp.Tests` — goals as DbspNet programs against rung 7's rows on DuckDB 2.0.1, once and over random
  steps of their facts, each goal's outcome checked against the ledgers in `Expected/` (`LOGICANET_WRITE_DBSP=1`
  rewrites them); builds DbspNet from the submodule `external/dbsp-net` (the branch `recursion-correctness` of the public
  fork `cmettler/dbsp-net`, pinned to the commit the ledgers were made with) unless `DbspNetRoot` says otherwise: a
  git-ignored `Directory.Build.local.props` can set it to the worktree DbspNet is developed in
  (`D:\repos\dbsp-net.worktrees\recursion-correctness`); without it (as now) the tests run against the pin.
- `test/Logicanet.Functions.Tests` — `Logicanet.Functions` against the reference's Python on random inputs (the oracle
  of `tools/reference/dump_functions.py` in `artifacts/reference/functions/`).
- `test/Logicanet.Syntax.Benchmarks` — BenchmarkDotNet over the Logica corpus (`LOGICA_ROOT`).
- `tools/reference/` — Python drivers that produce the reference's outputs into `artifacts/reference/`
  (gitignored, generated: run them before the tests): `dump_parse.py` (`docs/parser.md`), then `dump_model.py`
  (`docs/model.md`), `dump_types.py` (`docs/types.md`; it imports `dump_model.py`), `dump_cq.py`
  (`docs/queries.md`; it imports both), `dump_ra.py` (`docs/algebra.md`; it imports both) and `dump_results.py` with
  `resultlib.py` (`docs/sql.md`: results on DuckDB 1.5.2, `--goals own` into `artifacts/reference/results-own/`), and
  `dump_functions.py` (`docs/extensions.md`: the example extensions' Python on random inputs).

Build and test: `dotnet build Logicanet.slnx`; `dotnet test --project test/Logicanet.Syntax.Tests/Logicanet.Syntax.Tests.csproj`,
`dotnet test --project test/Logicanet.Compiler.Tests/Logicanet.Compiler.Tests.csproj`,
`dotnet test --project test/Logicanet.Functions.Tests/Logicanet.Functions.Tests.csproj`,
`dotnet test --project test/Logicanet.Dbsp.Tests/Logicanet.Dbsp.Tests.csproj` and
`dotnet test --project test/Logicanet.Fabricator.Tests/Logicanet.Fabricator.Tests.csproj` (both runtimes).

## State (2026-12-26)

Analysis done (reports 00–13, `docs/analysis/synthesis.md`; 08 to 11 written for rungs 4 to 7, 12 for F2, 13 for F13: DbspNet against the corpus's recursion). The parser is ported (`src/Logicanet.Syntax`):
its JSON output equals the reference's byte for byte on all 310 `.l` files of the checkout and on the 97-file
quirk corpus, errors included (message, location, `ShowMessage()`), on `net10.0` and `net11.0`. Splitting
questions are answered from a per-statement structure map, checked against the traversal by a differential
test; splits count before they build part lists (`docs/parser.md`, Cost: nesting near linear, infix chains still
mildly super-linear, parser allocation halved). Rung 2, the core program (`docs/core.md`): lowering and raising
are exact on both corpora. Rung 3, the program model, is complete (`docs/model.md`): annotations (typed, `@Recursive`
and `@Iteration` included), predicates, the dependency graph with the orbits of `@Recursive`, the recursion decisions
per component (style, depth, order, stop, ...), functor expansion (`@Make`; copies of recursive components keep their
origin's decisions), the function table and the DuckDB library match the reference on all 351 programs. Rung 4, types
(`docs/types.md`), is in place: every program typed as a DuckDB program gets the reference's outcome
and type error messages, signatures, the type of every expression of every rule, per phase of the reference's
unfolding for recursive components (recursion is typed without unfolding it), and the record type definitions, apart
from the named out-of-scope parts (socratic, neural targets, renumbered functor copies, fixpoint machinery). Eight
defects of the reference are fixed; merged into `main`. Rung 5, conjunctive queries (`docs/queries.md`): every rule of
every program, in every phase of recursion, compiles to the reference's structure after injection and elimination,
with the second type pass's type on every node, its errors and its predicate-level outcome, apart from the named
out-of-scope parts; merged into `main`. Rung 6, relational algebra (`docs/algebra.md`): operators lowered from rung 5
(and raised back), the placement of every predicate, each recursive component as a Fixpoint node whose loop rule is
executable, and the plan of every goal match the reference's on all programs typed as DuckDB, apart from the named
out-of-scope parts; merged into `main`. Rung 7, DuckDB SQL and the execution plan (`docs/sql.md`), is in place,
merged into `main`: every goal the reference runs on DuckDB (655 over both corpora) gives the reference's header,
column types and rows when Logicanet's plan runs on DuckDB 2.0.1; the built-ins the reference breaks on DuckDB are
fixed, functions of `@CompileAsUdf` are macros, a loop's state is temporary. The compiler pipeline is complete. The review of the deferred
items (`docs/deferred.md`) is decided and its items for now are done: `..rest` after other
fields, vertical recursion fixed and checked on results, expectations for the fixed defects (`Expected/`), every plan
bound on DuckDB (four printer defects fixed), flags end to end; merged into `main`. The Fabricator adapter
(`docs/fabricator.md`) is in place, merged into `main`: `logica`, `logica_file`, `logica_execute` and
`CALL logica_run`, every corpus goal giving rung 7's rows through it in both run modes. F2 (a plan as one SELECT, each loop a
recursive CTE, report 12) is built and is the adapter's default where a plan fits:
the host loop's rows on all 178 corpus goals that fit; merged into `main`. F1 (`mode: "fixpoint"`, the least fixpoint
as DuckDB's native recursion, `docs/recursion.md`) is built, merged into `main`. U2 (DuckDB's functions, macros,
aggregates and table functions called from Logica, `docs/duckdb-functions.md`) is built, with the copy of the
reference's programs into `corpus/logica/`, merged into `main`. F9 (the reference's example
extensions timeline, tkp and mergekv as C# functions of the adapter, `docs/extensions.md`) is built, merged into
`main`. With it the review's adapter items are done; what is left is the review's "later" list, each item
when its trigger comes. U3, the grammar parser (`docs/grammar.md`: a tokenizer and a Pratt parser beside the faithful
one, opt-in), is built and merged into `main`: the faithful trees on both corpora and on generated rules, the
reference's textual rejections in group B accepted, errors with line and column. F6 (window functions on DuckDB, three
defects of the reference fixed) and the adapter's `parser := 'grammar'` are built, merged into `main`. T3 is done: the
oracle in `artifacts/reference/` does not depend on Python's hash seed (every dump under two seeds,
`docs/analysis/probes/hashseed/`). Out of scope is an error, not silent: a goal that needs what a `@NeuralTarget`
learns or a recursion of mode `"neural"` or `"socratic"` does not compile (F8, `docs/sql.md`). Step 5 of report 13
(Logica on DbspNet, `docs/dbsp.md`) is under way: DbspNet extended in its worktree (steps 1-4 and constant relations,
5a); 5b lowers plans without recursion to DbspNet programs, 5b2 gave DbspNet what they needed (DuckDB's functions,
casts and text, `GROUP BY` positions, exact DOUBLE sums), 5b3 general correlated subqueries (decorrelation over the
domain of the outer values), 5c the loops without a stop condition (one `WITH MUTUALLY RECURSIVE` each, their types
asked of DbspNet; nothing new in DbspNet), 5d the loops with `stop:` or of `mode: "iterative"` (the rule of
`Fixpoint.Run` as one-row control bindings in the same block; nothing new in DbspNet): 632 of the 641 reproducible
oracle goals give rung 7's rows on DbspNet (2 more differ only in the order of a `GROUP_CONCAT`), 321 also over random
steps of their facts (past the bound for loops); 7 are refused by Logicanet (`ReadFile`, `ATTACH`, a table without
types). Rung 4 takes the column types of tables as an option (`ProgramTypes.Infer(model, tables)`,
`docs/types.md`: a table typed as its facts would type it); the incremental tests give it the facts' signatures, which
brought 25 goals that needed them from skipped to checked; the adapter does not pass any yet. Step 5 is complete and
merged into `main`. After it DbspNet got two changes the reviews of 5c asked for: the nested join reads the other side
as it stands (a loop of 10,000 rounds 164 s -> 0.38 s) and DuckDB's HUGEINT (a SUM of integers past 2^63); then
DuckDB's lambdas and list functions, DECIMAL SUM/AVG, division and DECIMAL arithmetic as DuckDB's, and DuckDB's
`hash` bit for bit (so
`Fingerprint` runs on DbspNet; a table's row as a value is spelled out for it); its branch has upstream's `main` merged
in (up to `8902a295`), and ASOF JOIN is built on a branch of its own (`asof-join`, not in the pin).
Upstream (#96) takes small fixes and, as the next feature, decorrelation (design first: #115); recursion, nested types
and the DuckDB dialect stay in the fork for now (the places a pluggable dialect needs: #116). Under the fork's DuckDB
dialect NULLs sort last and `FLOAT` is a REAL, as in DuckDB. Since 2026-12-26 the fork's branch also has trampolines
(DuckDB's `WITH RECURSIVE … USING TRAMPOLINE`, planned for DuckDB 2.1; DbspNet's `docs/design-trampoline.md`) and Flummi
(an imperative language compiled to them, `docs/design-flummi.md`); Logicanet does not use them, its loops stay `WITH
MUTUALLY RECURSIVE`. The pin is `748edfb`. Of upstream's #115 step 1 is in their `main` (#161), steps 2 to 4 are ours. Both repositories are public on GitHub (`cmettler/logicanet`, the fork
`cmettler/dbsp-net`).

## Open questions

(none)

## The user's ideas

Recorded so they are not lost (user, 2026-12-14); placed by the review of 2026-12-14 (`docs/deferred.md`, U1–U3): the
first two with the Fabricator adapter, the grammar-based parser later as its own project (built 2026-12-15 as an opt-in
second parser, `docs/grammar.md`).

- **What a run leaves in DuckDB.** Sometimes only a result, read through a table function, with no side effects:
  then even `@Ground` tables would be temporary. Sometimes everything materialised, closer to a pragma or `CALL`.
  Rung 7's plan keeps this a policy: stored relations and loop state are separate kinds of unit, so a materialisation
  mode can decide per run whether a stored relation is a temporary table (and whether `COPY` runs).
- **Transparent access to DuckDB objects.** A Logica program should read DuckDB tables, and perhaps call macros,
  without declaring them in the program. Tables without rules are read as external tables already; functions and
  macros DuckDB has but Logica does not know would need a lookup (a host can ask `duckdb_functions()` at bind time)
  and may need a parser change, where a grammar-based parser (the Pratt idea of the parser discussion) would help.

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

- 2026-12-13 — **Deferred items wait until the pipeline is complete.** What a rung does not implement yet or leaves
  out on purpose (each rung's document lists it under deliberate differences, known gaps and the test's known
  divergences) is reviewed together once all rungs are through, not rung by rung.

- 2026-12-14 — **The review of the deferred items** (`docs/deferred.md`): every recommendation accepted. Now, before
  the adapter: `..rest` after other fields (F3), vertical and horizontal recursion checked on results (F4), expected
  rows for the fixed defects (V5), every plan bound on DuckDB (T1), flags end to end (T4). With the Fabricator
  adapter: the opt-in fixpoint and its native lowering (F1), a loop as one statement (F2), TKP and timeline host
  functions (F9), a materialisation mode per call (U1), DuckDB functions and macros looked up at bind time (U2).
  Later, each when its trigger comes: F5–F7, F11–F13, U3, V1, T3, C1–C3. Accepted as they are: F8, F10, V2–V4.

- 2026-12-14 — **The Fabricator adapter's surface** (report 05; answers of 2026-12-14):
  - Reading is side-effect free: `SELECT * FROM logica('<program>', 'Pred', flags := …)` and
    `logica_file('path/prog.l', 'Pred')` (imports resolved relative to the file), SQL-generating (`bind_replace`)
    table functions; a plan that is one SELECT is that SELECT. There `@Ground` tables are temporary.
  - Plans that are more than one SELECT are run both ways, built side by side: at bind time on a host connection of
    their own, the result handed back through Fabricator's `publish()`; and at execution time by a Logicanet table
    function called from the generated SQL. Whether every loop can be one recursive CTE (F2) is researched afterwards.
  - Materialising is `CALL logica_run(…)`: the whole plan in the user's database, `@Ground` tables kept, `COPY` run.
  - After this base: F1 (opt-in fixpoint, native recursion), then U2 (DuckDB functions and macros looked up at bind
    time), then F9 (TKP and timeline functions).

- 2026-12-14 — **One statement is the default** (F2, report 12): `logica` and `logica_file` lower a plan of several
  statements to one SELECT, each loop a recursive CTE with its column types asked of the host at bind, where the plan
  fits (no setup, types that settle); else they run it at execution. `run := 'execute'` and `'bind'` stay available.

- 2026-12-14 — **The opt-in fixpoint (F1)**: `@Recursive(P, mode: "fixpoint")` switches a recursive component to
  least-fixpoint semantics (until nothing changes, set semantics, no bound, no final pass; the depth is irrelevant and a
  `stop:` is an error, rung 6 D9), lowered to DuckDB's native recursion. A component that does not qualify (a member
  not `distinct`, negation or an aggregation other than `Min=`/`Max=` through a member) is a compile error. The first
  version covers everything monotone: linear and non-linear rules, mutual recursion, `Min=`/`Max=`. `Sum=`, `Count=`
  and the like stay an error there, with no silent fallback to `@Recursive(P, -1)`: the message names that switch
  (user, 2026-12-14).

- 2026-12-14 — **DuckDB's functions in Logica (U2)**:
  - A function, macro, aggregate or table function DuckDB knows and Logica does not is called by its exact name
    (`levenshtein(a, b)`; the parser takes lowercase calls) or in Logica's CamelCase (`JaroWinklerSimilarity(a, b)` is
    `jaro_winkler_similarity`, as the reference's catalogue maps `RegexpExtract` to `REGEXP_EXTRACT`).
  - What DuckDB has: the adapter asks the calling database's `duckdb_functions()` at bind (its macros, loaded
    extensions); a compile without a host uses a list of DuckDB 2.0.1's functions shipped with the compiler.
  - Precedence: Logica's own functions (built-ins, mapped names, `@CompileAsUdf`), which as in the reference also come
    before a predicate of the program of the same name; then a predicate of the program; then DuckDB's. A lowercase
    name never meets a Logica name; it is also how to reach DuckDB's version of one. An unknown lowercase name is an
    error; an unknown capitalized name stays a predicate's value. (Built 2026-12-14; the order of Logica's and the
    program's names is the reference's, unchanged.)
  - Arguments: positional stay positional; a named one is `name := value` for macros and table functions, an error for
    scalar functions (DuckDB has none). A table function is a predicate in a body: positional arguments and named
    ones that are parameters of the function go into the call, the other named arguments are its result's columns
    (Claude's proposal, the user may change it).

- 2026-12-15 — **The grammar parser (U3)**: a second parser beside the faithful one, not a replacement: a handwritten
  tokenizer with recursive descent and a Pratt parser (not Parlot), in `Logicanet.Syntax`, chosen with
  `ParseOptions.Parser`; the faithful parser stays the default and the reference. Its errors are its own, with line and
  column. On what the reference accepts it gives the same trees (groups A, C, D of report 01's quirks kept); what the
  reference rejects only because it splits text (group B: `Q (x)`, `a * -b`, `y in[1]`, `Q(a ++? b)`, `a.b[0]`,
  `r . a`, denotations in any order, keywords inside names, a nested `if` in `then`) it accepts. Found while building
  it and confirmed by the user (2026-12-15): line breaks where the reference wants a space are accepted too, and three
  garbage readings of the reference (D1–D3 in `docs/grammar.md`) are not reproduced.

- 2026-12-13 — **Own host functions where SQL falls short.** Where a construct cannot be expressed in DuckDB SQL,
  Logicanet may supply its own functions through the host: Fabricator scalar, table, in-out, lateral and aggregate
  functions, SQL-generating (`bind_replace`) table functions, or Fluid templates (report 05). Candidates already
  named: a `logica_fixpoint` table function running a recursion loop at execute time (synthesis §5), an in-process
  engine in the spirit of Socrates (report 04 §3), TKP and timeline functions in C#.

- 2026-12-14 — **Faithful means results, not SQL text.** Correspondence with the reference is checked on structure
  at rung 5 (the canonical conjunctive query of each rule and phase) and on results at rung 7. The reference's SQL
  text (table aliases, CTE names, the FROM order of independent unnestings, all set by its allocator) is not
  reproduced (`docs/queries.md`, Choices).

- 2026-12-14 — **Rung 6 decisions** (report 10 §9, answers to D1, D3, D4, D7):
  - Fixpoint detection compares **every member** of the component, and empty equals empty (fixes R3, R4); the
    overshoot round stays.
  - A goal with `@Ground` is **stored** and selected from its table, so the table and its `copy_to_file` exist
    whether the predicate is the goal or not, computed once (fixes R14).
  - Flags are substituted **in the tree**, in literals and table names, with values escaped; a value cannot change
    the statement's structure (fixes R16).
  - Placement follows the reference by default but is **not a contract** for volatile functions (`Rand`,
    `UniqueNumber`, `CurrentTimestamp`, …): their results are unspecified and excluded from tests; an optimiser
    may share or hoist only deterministic relations.

- 2026-12-14 — **Rung 7 decisions** (report 11 §8, answers to D3, D4, D6, D8; the others as recommended there):
  - Tests execute SQL through **DuckDB.NET** (DuckDB 2.0.1) in the test project, on both frameworks, behind the core's
    host interface; **Teal** comes later as a second host on `net11.0`, once how it is referenced is settled.
  - `Median=` is **`quantile_disc(x, 0.5)`**: a value of the data, as BigQuery's `APPROX_QUANTILES` in the reference.
  - A function compiled with `@CompileAsUdf` (`F(x) --> e`) becomes a **DuckDB macro** (`CREATE OR REPLACE TEMP
    MACRO`), not BigQuery's `CREATE TEMP FUNCTION`.
  - A loop's state lives in **temporary tables** of the plan's connection, dropped when the plan ends; `@Ground`
    tables are unaffected.
  - As recommended: number literals print as written (D1); record types inline as `STRUCT(…)`, no `CREATE TYPE` (D2);
    results run on 2.0.1 and are compared with the oracle made on 1.5.2 (D5); `DateAddDay` returns a DATE and the
    other broken built-ins get the report's replacements (D6); a short list of BigQuery names is mapped and every other
    function DuckDB lacks is a compile error (D7); `PrintToConsole` is a compile error until a host offers it (D9);
    the oracle covers every own predicate (D10).

- 2026-12-13 — **DbspNet may be extended for Logica.** Where Logica needs more recursion support than DbspNet
  has (report 07: today one linear, set-semantic relation per recursive CTE; no mutual recursion, no
  aggregation or negation inside recursion), Feldera and its `dbsp` crate (the Rust reference) may be cloned
  for study, DbspNet enhanced, and the changes offered upstream. That work belongs to the DbspNet projects, not
  to this repository; Logicanet supplies the IR and the lowering to DbspNet's `LogicalPlan`.

- 2026-12-17 — **Mutual recursion in DbspNet's SQL is Materialize's `WITH MUTUALLY RECURSIVE`**, not Feldera's
  `DECLARE RECURSIVE VIEW`: one statement, column types in each binding's header, Materialize's semantics (bindings
  start empty and are updated in order each iteration, a later one seeing the earlier ones' new values, which is the
  reference's diamond Gauss–Seidel order; multisets unless the body says `UNION` or `DISTINCT`; `RETURN AT` / `ERROR
  AT RECURSION LIMIT n` for the block). So Logicanet's lowering (report 13 §5, step 5) can emit SQL text with its
  rounds and its set or multiset relations. Details (user, 2026-12-17): `RETURN AT RECURSION LIMIT n` gives the
  values after n iterations (Logica's depth n; Materialize's docs, not its code); `ERROR AT n` fails the step when the
  n-th iteration still changes something (Materialize's code, and how the global limit counts); a binding's columns
  must have the declared type or widen to it implicitly (stricter than Materialize's assignment casts), else an error.

- 2026-12-17 — **The lowering to DbspNet (step 5 of report 13)**, as recommended:
  - Logicanet prints a goal's plan as a DbspNet program in SQL text (`CREATE TABLE` for external relations, a `CREATE
    VIEW` per relation, the goal an output), compiled by DbspNet's `SqlProgram.Compile`. It lives in
    `Logicanet.Compiler` (namespace `Dbsp`, text only, no reference to DbspNet); a test project
    `test/Logicanet.Dbsp.Tests` references DbspNet from its worktree (`DbspNetRoot`, default
    `../dbsp-net.worktrees/recursion-correctness`). A host with a runtime API comes with the DuckDB extension later.
  - Rung 7's SQL tree is reused with a DbspNet mode of the printer, which prints what DbspNet lacks another way
    (`UNION ALL` by position, column lists for `EXCLUDE`/`COLUMNS`, `GROUP BY` of expressions, `NULLS LAST/FIRST`
    spelled out as DuckDB's default, plain strings); DbspNet is extended only where that cannot be done.
  - A loop is one `WITH MUTUALLY RECURSIVE`: each step of a round a binding in order, `RETURN AT RECURSION LIMIT` the
    repetitions, finals as views over the end states; `stop:`, cadence and `mode: "iterative"` through a one-row
    control binding (round counter and latch) that gates each step, so `Fixpoint.Run` is written as data.
  - External tables need column types from the caller, else an error naming the table; for tests an option makes fact
    predicates inputs, typed by rung 4. Facts and rules without tables are DbspNet constant relations (5a).
  - Errors: volatile functions (`Rand`, `UniqueNumber`, `CurrentTimestamp`), `COPY`, `ATTACH`, `PrintToConsole`.
    `@Ground` is just a view; `@CompileAsUdf` functions are inlined (DbspNet has no macros).
  - Checked on results: every oracle goal's rows on DbspNet after the first step equal rung 7's on DuckDB 2.0.1, or a
    named refusal in a committed list; incrementally, facts as inputs under random inserts and deletes, compared with
    rung 7 over the same data after every step, recursion with data growing past the bound.
  - Sub-steps: 5a constant relation (DbspNet), 5b non-recursive plans and the measured gap list (functions, syntax:
    shown to the user before DbspNet is extended for them), 5c loops without a stop (diamond, `-1`, `mode: null`,
    `mode: "fixpoint"`), 5d `stop:`, cadence, `mode: "iterative"`.

- 2026-12-19 — **DbspNet after step 5** (shown to the user first, as agreed): the nested join reads the other side of its
  key as it stands (a cursor per key, sums once a side retracts, an earlier step's updates met once), and DuckDB's
  HUGEINT, under DbspNet's DuckDB dialect the type of a SUM of integers and of an integer literal past BIGINT
  (DbspNet's `docs/design-hugeint.md`). The branch is rebased onto upstream's fixes before it is published.
- 2026-12-19 — **DbspNet is a submodule** of Logicanet, `external/dbsp-net`, pinned to a commit of the fork's
  `recursion-correctness`: a clone reproduces the ledgers, and moving the pin is a commit of Logicanet with the ledgers
  it changes. Development stays in the worktree (`DbspNetRoot` in `Directory.Build.local.props`); after a DbspNet change
  is committed and pushed to the fork, move the pin (`git -C external/dbsp-net fetch` and `checkout <commit>`, then
  commit `external/dbsp-net`). NuGet packages wait until DbspNet is a project of its own.
- 2026-12-19 — **Published on GitHub**: DbspNet as a public fork `cmettler/dbsp-net` (only the branch
  `recursion-correctness`), Logicanet as a public repository `cmettler/logicanet` (`main` and `dbsp-lowering`, the
  latter merged into `main` first). Before that, Logicanet's history was rewritten so that no commit holds a local user
  path (`<scratchpad>`, `<home>` instead); keep new files free of them.

- 2026-12-26 — **The pin follows `recursion-correctness`, which holds everything**: the trampolines, built on a local
  branch `trampoline`, moved into it by a fast-forward, with upstream's `main`. Upstream gets the trampoline's design as
  an issue; only if it is wanted there are small PRs cut from our code. Until then we go on with our own optimisations.

## How we work

- **Until the port has a good base**, agents that analyse the Logica source run on the Fable model at high
  effort, and all other agent work runs on Opus at extra-high effort. Once the base is in place, Opus continues
  alone (user, 2026-12-13). When unsure whether that point has been reached, ask.
- Agents write reports to the session scratchpad, which is temporary: copy finished reports and their probe
  scripts into `docs/analysis/` (probes under `docs/analysis/probes/`) before they are lost.

## This machine

- .NET SDKs 10.0.404/10.0.405 and 11.0.101. Python 3.12.12 with duckdb 1.5.2.
- `rtk` (asked for by the user's global CLAUDE.md) is not installed: commands run without it.
