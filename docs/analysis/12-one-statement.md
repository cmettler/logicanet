# 12 — A plan as one statement (F2)

F2 of the review of the deferred items (`docs/deferred.md`; the user's decision of 2026-12-14: build both ways a plan
of several statements can run in the Fabricator adapter, then research whether every loop can be one recursive CTE).
Reports 03 §3 and 06 showed by hand that a Logica loop fits one DuckDB 2.0.1 statement; report 11 §3.3 named the open
problem, the state's column types. This report is the lowering, its check against the host loop on the whole corpus,
its cost, and its limits. Everything was run on DuckDB 2.0.1 (DuckDB.NET in process; the command line with Fabricator
for the adapter); probes in the session's scratchpad (`f2/p1.sql` … `p3.sql`), reproduced in §1.

## 0. Answer

Yes, for every plan whose statements are tables and loops (no setup), with the column types asked of DuckDB. On the
corpus: of the 655 goals the reference runs, 473 are one SELECT already, 4 need setup (a macro, the sequence of
`UniqueNumber`), and **all 178 others** (109 with loops, 15 of them with a stop; 101 with stored relations) give the
host loop's header, column types and rows as one statement. It is faster than the host loop (§3). The Fabricator
adapter offers it as `run := 'statement'`.

## 1. What DuckDB 2.0.1 does that the lowering relies on

| probe | result |
|---|---|
| `WITH RECURSIVE loop(k, …) USING KEY (k) AS (anchor UNION (step))` with a constant `k` | one row is kept, the latest; the step sees it; the recursion ends when the step yields no row |
| a nested `WITH` in the step, several CTEs, `unnest` of a `LIST<STRUCT>` and `list(struct_pack(…))` back | works; empty lists keep their type |
| the step's types against the anchor's | **the step is cast to the anchor's types**: a `SUM` (HUGEINT) is narrowed to the anchor's INTEGER silently; a DOUBLE that does not fit the anchor's `DECIMAL(2,1)` is a conversion error |
| `SELECT s.* FROM (SELECT unnest(list) AS s …)` | expands one level: a column that is itself a STRUCT or a LIST stays whole (`unnest(…, recursive := true)` would break it up) |
| `MATERIALIZED` CTEs beside the recursive one, a stop flag computed in the step | works |

## 2. The lowering (`OneStatement`, `src/Logicanet.Compiler/Sql/OneStatement.cs`)

- **Which plans**: `Fits(plan)`: a result, no setup, every stored relation temporary (`Materialization.Temporary`).
- **Units in order**: a stored relation or a level before a loop is `name AS MATERIALIZED (query)`; a table's later
  readers read the CTE of its newest version (the plan's tables are renamed in the SQL tree; the fixpoint comparison
  became a node of its own, `SqlSameBag`, to be renamed too).
- **A loop** is one recursive CTE with `USING KEY (k)` on a constant: its row holds `r` (rounds done), `latch` (the
  step at which the stop latched), `stop_rows` (the last stop value), `done`, and one `LIST<STRUCT>` per table the
  loop writes (a bag stays a bag). The anchor: round 0, each table empty when the loop creates it (the typed empty
  state), else what it held before (a level written before the loop in the iterative style).
- **One iteration is one round**: a nested `WITH` unnests the previous row's tables, then each step of the round is a
  CTE reading the newest version of every table (Gauss–Seidel), guarded by whether the step runs in this round; a
  step that decides the stop computes its value in place (the stop relation has a row; every member equals its
  snapshot).
- **The rule of `Fixpoint.Run`**: in round `r'`, the first step after which `r' < bound`, `r' % cadence = 0` and the
  last stop value says stop latches the loop; the next iteration runs only the steps before it (the overshoot,
  kept as the reference has it), then the loop is done; without a latch it is done after round `bound`.
- **Afterwards** each table is a materialised CTE over the loop's last row; the result query reads them (its own
  CTEs join the outer list).
- **Types** (`ProbeTypes`): a host runs the plan's statements with nothing read (`LIMIT 0`) and each loop's round
  again until the types of its tables stop changing (at most 16 rounds), and describes every table; the anchor and
  every step cast to those types. The host loop retypes each round; the settled types are those it ends with when
  the loop runs long enough for them to settle, as it does on every corpus goal.

## 3. Check and cost

`OneStatementTests` (compiler) runs every corpus goal that fits both ways on DuckDB 2.0.1 and compares header, column
types and rows: all 178 agree. It notices the bound (one round fewer: 12 programs fail), the overshoot (left out:
`duckdb_diamond_stop_order_test` fails) and the order within a round (Jacobi instead of Gauss–Seidel: 7 programs fail).
The adapter's `CorpusTests` runs the same goals through `logica(…, run := 'statement')` in DuckDB with Fabricator: all
agree with rung 7.

In process, warm, each run on a fresh database:

| what | host loop | one statement | type probe |
|---|---|---|---|
| the 109 corpus goals with loops | 36.2 s | 9.7 s | 6.0 s |
| `duckdb_smoothed_winmove_test` `Win` | 1.77 s | 0.24 s | 0.11 s |
| `sqlite_deep_recursion_test` `Test` | 2.64 s | 0.27 s | 0.04 s |
| a chain of 200 edges, depth 32 | 0.20 s | 0.09 s | 0.04 s |
| a chain of 200 edges, to the fixpoint (200 rounds) | 4.82 s | 4.23 s | 0.05 s |

The host loop pays per statement (two to four per step and round); the one statement pays for rebuilding its lists
every round, which dominates when a state is large and the rounds many.

## 4. Limits

- **Setup**: a plan with a macro (`@CompileAsUdf`), the sequence of `UniqueNumber`, `ATTACH`, `LOAD` or `SET` does not
  fit (4 corpus goals). Macros could be inlined at their call sites; not done.
- **Types**: they come from a host. If a loop's types do not settle in 16 rounds the plan does not fit; if a loop stops
  before its types settle, the result's column type may be wider than the host loop's (not seen in the corpus).
- **Memory**: a loop's state is one row of lists, rebuilt each round; DuckDB does not spill a single row, so a state of
  many millions of rows belongs to the host loop (`run := 'execute'`), which writes tables that spill.
- **Persistent materialisation** (`CALL logica_run`) stays statement by statement: it writes tables and files.

## 5. Recommendation (taken: decision of 2026-12-14)

Make `run := 'statement'` the default of `logica` and `logica_file` for plans that fit, falling back to
`run := 'execute'` where a plan does not fit or its types do not settle. It is plain SQL in the calling statement:
DuckDB optimises, parallelises and pushes filters into it, nothing streams through C#, a view or a prepared statement
holds it, and its main query sees the calling transaction. `EXPLAIN` then runs only the type probe. The opt-in
fixpoint with native recursion (F1, next) is the faster lowering for monotone programs; this one keeps Logica's
bounded iteration exactly.
