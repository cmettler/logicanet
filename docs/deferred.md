# The deferred items: one list for the review

The decision of 2026-12-13 left what each rung does not implement, or leaves out on purpose, to one review once the
pipeline is complete. It is complete (rung 7, `docs/sql.md`). This list gathers every such item from the rungs'
documents (`docs/parser.md` to `docs/sql.md`), the analysis reports and `CLAUDE.md`, with where it is recorded, what it
affects, and a recommendation. The user decides; the decisions go into `CLAUDE.md` with their date, and this file
records the outcome per item.

Recommendations: **now** (before the Fabricator adapter), **adapter** (designed with it), **later** (when a named
trigger comes), **accept** (keep as it is, documented).

## 1. Features not built

| # | item | recorded in | affects | recommendation |
|---|---|---|---|---|
| F1 | **The opt-in fixpoint semantics** (`LeastFixpoint`: until nothing changes, set semantics, refusal of negation or non-monotone aggregation through a member) and its native DuckDB lowering (`UNION`, `USING KEY … UNION`); a `stop:` predicate in that mode is an error (rung 6 D9) | decision 2026-12-13; `docs/algebra.md` §6.6 of report 10 | speed of recursion (03 §3: 0.24 s native against 3.1 s host loop on a 200-edge chain); programs that want a true fixpoint | **adapter**: the adapter needs one statement per call (F2), which native recursion gives |
| F2 | **A loop as one statement** (one recursive CTE that carries the whole state), symmetric with the host loop | report 11 §3.3; synthesis §4 | the Fabricator adapter: `bind_replace` must return exactly one SELECT, and tables created during bind are invisible to the caller (report 05 §2–§3); today's plans with loops or stored tables are several statements | **adapter**, together with F1 and U1; the column types of the state are the open problem (report 11 §3.3) |
| F3 | **`..rest` after other fields** (`T(a:, ..r)`, C3): rejected with a message | `docs/queries.md` | 3 corpus programs, which the reference compiles to BigQuery's `SELECT AS STRUCT … EXCEPT` | **now**: DuckDB can express it (`struct_pack` of the other columns, or `* EXCLUDE`); a small change in rungs 5 and 7 |
| F4 | **Vertical and horizontal recursion**: built from reading the reference; a vertical component's other members are not levelled; no corpus program typed as DuckDB uses them | `docs/queries.md`, `docs/algebra.md`, `docs/sql.md` | programs with `@Recursive(P, n, mode: null)` | **now**: run report 10's probes (`r7_vertical`, `r7b_vertical_mutual`, `r8_horizontal`) through the results oracle and fix what differs |
| F5 | **A user-written `@Iteration`** (typed at rung 3, not built at rung 6) | `docs/algebra.md` (rung 6 D6) | no corpus program | **later**: when a program needs it |
| F6 | **Window functions** (`CumulativeSum`, `WindowMax`, …): printed with the reference's templates, never run | `docs/sql.md` | one corpus program, a type error as DuckDB | **later**, or a probe now (cheap); built 2026-12-15 (Outcome) |
| F7 | **The Concertina JSON**: export of Logicanet's plan, and Logicanet's executor running the reference's saved plans | synthesis §6, §7; report 11 §3.2 | interoperability with the reference's runtime and tools | **later**: when someone needs to run a plan in the reference's runtime; report 11's prototype already ran the reference's plans on a C# host |
| F8 | **Python plans**: socratic and neural recursion, `@NeuralTarget`, Clingo | `CLAUDE.md` (out of scope); report 04 | 47 corpus programs are skipped by the tests | **accept** as out of scope; a native recursion engine in the spirit of Socrates as a host function stays a candidate (decision 2026-12-13) |
| F9 | **TKP and timeline functions** as C# host functions | synthesis §6; report 11 (3 goldens need the extensions `tkp`, `timeline`) | 3 DuckDB goldens that cannot run | **adapter**: they are host functions |
| F10 | **BigQuery and MotherDuck specifics**: `table_aliases`, `@DifferentiallyPrivate`, TVF signatures, MotherDuck | `docs/sql.md` | none on DuckDB | **accept** |
| F11 | **A command line**: the `ArtisticTable` printing of the golden files, the proposition REPL | synthesis §6; report 11 §2.8 | users who want the reference's output | **later** |
| F12 | **Teal** as a second test host on `net11.0`, then as an adapter | decision 2026-12-14 (rung 7 D4) | "both hosts give the same rows" as a test; the later Teal adapter | **later**: when how Teal is referenced is settled (a package feed or a second working tree of `v2.0-cyanoptera`) |
| F13 | **Incremental, stage two**: OpenIVM, DbspNet (`LogicalPlan` from rung 6) | `CLAUDE.md` targets; synthesis §5, §8; report 07 | maintaining results incrementally | **later**: after the adapter |

## 2. The user's ideas (`CLAUDE.md`, "Ideas not yet placed")

| # | idea | recommendation |
|---|---|---|
| U1 | **What a run leaves in DuckDB**: a result read through a table function with no side effects (even `@Ground` temporary), or everything materialised, closer to a pragma or `CALL` | **adapter**: a materialisation mode per call. Table function: no side effects, one statement where F2 allows, temporary tables otherwise. `CALL logica_run(...)`: stored tables persist, `COPY` runs. Rung 7 keeps stored relations and loop state apart already |
| U2 | **Transparent access to DuckDB objects**: read tables and call macros without declaring them | tables: done (a predicate without rules is read as a table). Functions and macros: **adapter**, by a lookup of `duckdb_functions()` at bind time, so that an unknown name DuckDB has passes through instead of being an error (D7 of rung 7 would then apply only where no host is asked). Names DuckDB spells in lower case need a notation in Logica (U3) |
| U3 | **A grammar-based parser** (the Pratt idea) to extend the dialect | **later**, as its own project: the faithful parser stays the reference; a second parser must give the same trees on both corpora (report 01's second phase) |

## 3. Divergences from the reference to confirm

Each was taken under "keep quirks, fix bugs" or as the only workable choice; none changes a result of a program the
reference runs correctly. Listed so that the user sees them together.

| # | divergence | recorded in | recommendation |
|---|---|---|---|
| V1 | **A functor's copy of a recursion computes its own loop**; the reference's copy reads its origin's loop when it substitutes nothing inside it. Same rows, the loop runs twice | `docs/model.md`, `docs/algebra.md` | **later**: share the loop when the copy renames nothing inside the component (a cost, not a result) |
| V2 | **Messages** that differ: Python's `repr` of dictionaries and sets in the reference (parser, functors, `SqlExpr`, `Type is needed` without source text), machinery names (`P_ROne`, `N_ifr3`) where Logicanet names the predicate, and the order of two errors in a few programs | `docs/parser.md` to `docs/algebra.md` | **accept** |
| V3 | **Unicode edge cases in the parser**: `\N{name}` escapes rejected, .NET's simple case mappings, UTF-16 offsets | `docs/parser.md` | **accept**; `\N{…}` could be supported with a name table if someone needs it |
| V4 | **Accidents of Python made errors**: `@Limit(P, true)`, untyped `@Recursive` arguments, `@AttachDatabase` without a path, an empty program | `docs/model.md` | **accept** |
| V5 | **Fixed defects with no golden of their own**: the decisions require each fixed divergence to have its expectation written. Rungs 4 to 7 test each fixed defect in their unit tests; a golden file per fixed defect that changes a result (R6 `diamond_functor_test`, S1–S9) is not written | `CLAUDE.md` 2026-12-13 | **now**: write the expected rows of the reference's tests that the fixes change, as files beside the corpus, and run them in the results test |

## 4. Test coverage

| # | gap | recommendation |
|---|---|---|
| T1 | **The printer is checked on the 655 goals that run.** The plans of goals that read tables missing from a test database (most of the reference's 525 run errors) are compiled, not bound | **now**: bind every statement of every plan (`EXPLAIN` or `DESCRIBE` over typed empty tables for the external ones), so that printing is checked on all 1,727 plans |
| T2 | **Lowering symmetry** (host loop, unrolled, one statement give the same rows) | with F1/F2 |
| T3 | **Hash-seed stability of the dumps**: checked on 73 programs only | **later**: run the dumps under a second seed once; done 2026-12-15 (Outcome) |
| T4 | **Goldens with flags or import roots**: none of the 22 DuckDB goldens has them, so no test passes user flags through rung 7 | **now**, cheaply: a unit test with `@DefineFlag` and a user flag end to end |

## 5. Cost

| # | item | recommendation |
|---|---|---|
| C1 | Parser: long infix chains still mildly super-linear; repeated names not interned (strings are 2.8 MB per corpus pass) | **later**: when a program is that long |
| C2 | Rung 5: elimination rebuilds every term that mentions a substituted variable (the reference's algorithm) | **later**: a binding table under the same oracle, when compile time matters |
| C3 | Loops: every step of every round rewrites a table (report 03 §7.2) | with F1/F2 |

## Outcome

2026-12-14: the user accepted every recommendation as listed. Work order: the **now** items (F3, F4, V5, T1, T4) on
branch `deferred-review`, then the Fabricator adapter, designed together with the **adapter** items (F1, F2, F9, U1,
U2). The **later** items wait for their trigger; the **accept** items stay as documented.

| # | done | where |
|---|---|---|
| F3 | `..r` after other fields is the row without them: typed so at rung 4 (the reference types the whole row), the column carries the fields left out at rung 5, an injected predicate gives its head's record without them, rung 7 prints `t.* EXCLUDE (…)` or `struct_pack(*COLUMNS(t.* EXCLUDE (…)))`. Reading a predicate whose head has `..rest` of its own this way is an error that asks for `@NoInject` | `docs/queries.md` (choice 2, C3), `docs/types.md`, `docs/sql.md`; `SqlTests.RestAfterOtherFieldsLeavesThemOut`; `FixedDefects` names the predicates the correspondence tests leave out |
| F4 | Ten probe programs (reports 02 and 10) run against the reference's results. **Found a defect**: in the vertical style every member was levelled, which halved the depth of a cycle through two members; now only the representative is, the other members (helpers included) are computed inside each level from its level below and their finals read the finals, as the reference's `C_recursive_head` copies | `docs/queries.md`, `docs/algebra.md`; `Expected/` and `ExpectedResultsTests`; `dump_results.py --corpus-names` |
| V5 | Fourteen corpus programs the reference cannot run on DuckDB because of a defect Logicanet fixes (S1, S12, S13, S20, R13, C3, D2, D8): 24 goals with expectations from the golden files, checked against them | `Expected/`, `docs/sql.md` |
| T1 | Every plan of every program binds (`PlansBindTests`). **Found four defects**, fixed: `` `(…)` `` tables kept their parentheses, an alias could be taken for a column of the same name, a dotted `@Dataset` got no schema, a macro whose value aggregates crashed the compiler | `docs/sql.md`; `SqlTests` (one test per defect) |
| T4 | User flags end to end: `@DefineFlag` defaults overridden, `FlagValue`, string literals, a `@Ground` table's name and an external table's name; a value with a quote stays data | `SqlTests.FlagsReachTheStatements` |

With the Fabricator adapter (`docs/fabricator.md`, 2026-12-14): **U1 done**, as decided: `logica`/`logica_file` read
without side effects (`@Ground` temporary), `CALL logica_run` materialises. **F2 done** (report 12): every plan without
setup is also one SELECT, its loops recursive CTEs, the column types asked of the host; the adapter's default where a
plan fits (decision of 2026-12-14), `run := 'execute'` otherwise. **T2 done** for that lowering: `OneStatementTests` gives the host loop's rows on all 178 corpus goals that
fit. **F1 done** (`docs/recursion.md`, the user's guide to every mode): `@Recursive(P, mode: "fixpoint")`, the least
fixpoint as DuckDB's native recursion, monotone components only; the faithful iteration run to convergence gives the
same rows on every qualifying corpus component. **U2 done** (`docs/duckdb-functions.md`, the user's guide): DuckDB's
scalar functions, aggregates and macros in expressions, its table functions and table macros as predicates, by the
exact name or in CamelCase, after Logica's own functions and the program's predicates; the adapter reads the calling
database's `duckdb_functions()` at bind, a compile without a host uses DuckDB 2.0.1's list shipped with the compiler.
The notation U3 was not needed: the parser takes lowercase calls already. **F9 done** (`docs/extensions.md`): the
reference's example extensions timeline, tkp and mergekv ported to C# (`src/Logicanet.Functions`, equal to the
reference's Python on 4,381 random cases) and registered by the adapter as DuckDB functions; `@Extension` of one of them
loads nothing there; the reference's three goldens that need them (`duckdb_timeline_test`, `duckdb_tkp_test`,
`duckdb_tkp_parity_test`) give their rows in every run mode. The adapter items of the review are done.

**U3 built** (2026-12-15, `docs/grammar.md`): the grammar parser, a tokenizer with recursive descent and a Pratt
parser, opt-in beside the faithful parser (`ParseOptions.Parser`). The faithful trees on both corpora and on generated
rules; the reference's textual rejections of group B accepted; errors with line and column.

**F6 built** (2026-12-15): window functions run on DuckDB. Three defects of the reference stood in the way, fixed: the
partition and order lists were typed as list values (a string and a number in one list a type error,
`docs/types.md`), an empty list printed `PARTITION BY` with nothing after it, and a predicate literal was the string
`'predicate_name:P'`, so `p.predicate_name` did not bind (`docs/sql.md`). The corpus's `analytic_test.l` (a BigQuery
program) gives its golden rows as a DuckDB copy (`Expected/analytic_duckdb.l`). With it, the adapter takes
`parser := 'grammar'` (U3) in every function and run mode (`docs/fabricator.md`).

**T3 done** (2026-12-15, `docs/analysis/probes/hashseed/`): every dump (parse, quirks, model, types, cq, ra, functions,
results with `Test` and with every own goal) ran on all 310 `.l` files of the checkout and the 97 quirks (the 351
programs that parse) under `PYTHONHASHSEED` 1 and 7
and was compared with the other seed and with the oracle in `artifacts/reference/` (made under a random seed). Up to
rung 6 all three are identical. In the results the only differences are DuckDB's, not the seed's: goals whose rows
vary from run to run (list order inside a row, ties, `differs`), each of which the oracle already classes as at
least as unstable as any of the new runs saw it, so the tests' handling of them holds; and one DOUBLE of
`sqlite_pagerank.l` in its 17th digit (a parallel sum; the tests compare 12 digits). What differs besides is what the
scripts added or the oracle ran in addition (the parse manifest's `sources`, `--model`/`--cli`/`--inline`/`--plans`).
The oracle does not depend on the hash seed.

**F8 made an error** (2026-12-15): out of scope stays out of scope, but no longer silently. Running the reference's TKP
programs through the adapter showed that a goal needing what a `@NeuralTarget` learns ran with the unlearned values
(the annotation was ignored), a recursion of mode `"neural"` ran a loop with no bound and no fixpoint check, and one of
mode `"socratic"` failed with the reference's message about Python's recursion limit. Such a goal is now a compile
error that names the predicate and the annotation (`docs/sql.md`); the tests had not seen it because the oracle runs
these programs as Python plans and the tests skip them.

The test database is now capped at 2 GB with spilling off: a first run of T1 met a runaway query that filled memory and
137 GB of disk (cleaned up); with the cap such a query fails instead.

**F13 analysed for DbspNet** (2026-12-16, `docs/analysis/13-dbspnet.md`; OpenIVM left out, it has no recursion). Of the
corpus's 60 recursive components (functor copies, socratic and neural left out) one fits what DbspNet maintains today,
and it has no fixpoint; 27 are non-linear, which DbspNet accepts and gets wrong, as it does a branch that reads two
inputs (probed with inserts and deletes); 48 need the faithful rounds, and in 10 of the 23 programs with oracle goals the
bound decides the rows. Recursion aside, 69 of the 163 programs with oracle goals need list or record values DbspNet
does not have. The work is mostly DbspNet's; the report lists it, and what Logicanet's lowering would do per class.
Nothing is decided yet.
