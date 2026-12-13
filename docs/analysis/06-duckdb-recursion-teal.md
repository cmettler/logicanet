# 06: Logica recursion in one DuckDB statement (DuckDB 2.0.1), and what Teal offers an extension

Date: 2026-12-13. I wrote nothing inside `D:\repos`. All test scripts are in
`<scratchpad>\rec\` (`h.py` is the harness; `a1.py` to `a8.py` hold
the cases). Each case ran on the **DuckDB 2.0.1 CLI** (`D:\repos\fabricator-extension\build\release-v2\duckdb.exe`, reports
`v2.0.1 (Cyanoptera) 8d78114e90`). Where it made sense, the same case also ran on **Python duckdb 1.5.2**, for comparison.

**Correction applied (from the coordinator).** The recursion features that matter exist only in DuckDB 2.0.1. 2.0.1 is also
what Fabricator pins. All Part A source citations point at the 2.0.1 tree, `D:\repos\fabricator-extension\duckdb` (tag `v2.0.1`,
`8d78114e90a`, 2026-11-19, a shallow clone without history). `D:\repos\duckdb-main` (`10d022e84e`, which describes itself as
`v1.5.3-7844`) is an older 1.5.3-dev snapshot. I used it only to explain how 1.5.2 behaves. Marks used below: **[2.0.1 run]**
means tested on the 2.0.1 binary; **[src]** means read in the source and not run; **[unverified]** means neither.

---

## Summary

* **Most Logica recursion fits in a single DuckDB 2.0.1 statement.** The plain recursive CTE handles linear and non-linear
  monotone recursion as a fixpoint. `USING KEY ... UNION` handles `Min=`/`Max=`-style aggregating recursion, with semi-naive
  frontiers and automatic convergence; this is new in 2.0.1. `USING KEY ... UNION ALL` over `recurring.<cte>` handles
  Logica's "replace the whole relation each step" iteration, including non-monotone steps and data-dependent stop conditions.
* **What does not fit natively:**
  * Mutual recursion between separate CTEs. Workaround: one CTE with a tag column.
  * Retraction of a key once it has been derived under `USING KEY`. Workaround: tombstones.
  * Spilling of the dedup and key hash tables. They are in memory only.
  * A built-in recursion limit. 2.0.1 has only `max_execution_time` and outer `LIMIT`.
  * Logica's `Agg++`, which needs a dialect fix: its arrow lambda is refused in 2.0.1.
* **The semantics differ from Logica's in ways that matter.** A fixpoint CTE returns the full closure, while Logica's
  fixed-depth unrolling (8 by default, 32 in diamond mode on DuckDB) returns a partial result. `USING KEY` aggregates
  accumulate across epochs, whereas Logica recomputes them each step. That is the same thing for `Min`/`Max` and different
  for `Sum`/`Count`.
* **Teal (later target, expected stable with DuckDB 2.1).** C API v2 has **no table-function `bind_replace`**. The working
  substitute is a table macro over `query(<scalar that returns SQL>)`. A replacement scan that returns a subquery also
  works. On DuckDB main, a callback can run SQL in the caller's transaction (`CallContext.ConnectInTransaction()`); on 2.0.1
  it cannot.
* **Fabricator (near-term target on 2.0.1)** already has true `bind_replace` SQL-generating table functions written in C#
  (`ISqlTableFunction`). That is the most direct home for `logica(program, predicate)`.

---

## Part A — Recursive CTEs in DuckDB 2.0.1

### A.0 Where things live in 2.0.1

| piece | file:lines (2.0.1 tree) |
|---|---|
| grammar: `WithStatement <- ColIdOrString ColumnAliases? UsingKey? 'AS' Materialized? CTEBody`, `UsingKey <- 'USING' 'KEY' Parens(TargetList)` | `src/parser/peg/grammar/statements/select.gram:34-41` (2.0 has only the PEG parser; libpg_query is gone) |
| recursive CTE built from a UNION set operation | `src/parser/peg/transformer/transform_create_view.cpp:8-60` (`ToRecursiveCTE`) |
| recursive CTEs may not contain DML or COPY | `src/parser/peg/transformer/transform_select.cpp:39-46` |
| each CTE in the WITH list is turned into a recursive CTE on its own | `transform_select.cpp:1068-1105` (`FinalizeWithClauseTrampoline`) |
| binder: keys, aggregates, `recurring` binding, lowering | `src/planner/binder/query_node/bind_recursive_cte_node.cpp:21-344` |
| physical plan: working table and recurring table | `src/execution/physical_plan/plan_recursive_cte.cpp:27-45, 139-171` |
| operator: sink, source loop, termination | `src/execution/operator/set/physical_recursive_cte.cpp` (1616 lines); `GetUsingKeyDataInternal` 1395-1465, `GetUnionData` 1468-1545, `PrepareFinalize` 1313-1317 |
| USING KEY UNION delta (changed keys) | `src/execution/operator/set/physical_recursive_cte_delta.cpp:134-141, 448-503` |
| frozen-state scan, exact and partial key probes | `src/include/duckdb/execution/operator/set/physical_recursive_cte.hpp` (`RecursiveCTEReferenceInfo`, `PhysicalRecursiveCTEStateScan`) |
| scheduling, invariant build reuse | `physical_recursive_cte_runtime.cpp`, `physical_recursive_cte_state.cpp` |

### A.1 Plain `WITH RECURSIVE`

**Semantics [src + 2.0.1 run].**

* **Iteration model.** The anchor runs once. Then the recursive member runs repeatedly. Inside it, the CTE name denotes
  the **working table**, which holds only the rows produced by the previous iteration (the delta). Each iteration's output
  is streamed to the consumer and becomes the next working table (`GetUnionData`, `physical_recursive_cte.cpp:1468-1545`).
* **Termination.** Recursion stops when an iteration produces **zero rows** (`:1533`). There is no comparison against the
  previous state.
* **UNION.** Every produced row is probed against a **cumulative** dedup hash table, so a row seen in any earlier iteration
  is dropped. This gives a set-semantics fixpoint, i.e. semi-naive evaluation for linear rules.
  * Case A1.3 (`1→2→1` cycle) terminates with 2 rows.
  * A depth column defeats the dedup: case A1.4 runs until `d < 50` because `(n, d)` is always new.
* **UNION ALL.** No dedup. Termination depends entirely on the data or on a WHERE bound. An unbounded UNION ALL never
  stops on its own; see A.4.
* **`recurring.<cte>` also works in a plain recursive CTE** (since 1.5.0; in 1.5.2 too). It is the **accumulated result of
  all earlier iterations**. The planner creates a recurring table for non-key CTEs (`plan_recursive_cte.cpp:36-37`). After
  each iteration the output is appended to it (`physical_recursive_cte.cpp:1495`). Measured in A1.9 and A1.10: in
  iteration *i*, `SELECT count(*) FROM recurring.t` = *i*.
* The anchor may not reference the CTE (A1.30: "Circular reference"). Only UNION and UNION ALL make a recursive CTE.
  INTERSECT and EXCEPT do not (A1.31, `transform_create_view.cpp:17`).
* **Parser trap.** `anchor UNION q1 UNION q2` is flattened, and **only the last branch is the recursive member**
  (`transform_create_view.cpp:41-54`). Case A1.8 fails with "Circular reference" when q1 references the CTE. Put the
  recursive branches in parentheses: `anchor UNION (q1 UNION ALL q2)` (A1.7 works).
* **Outer modifiers.** ORDER BY or LIMIT on the recursive set operation itself is refused (`transform_create_view.cpp:33-40`;
  the binder FIXME is at `bind_recursive_cte_node.cpp:259-261`). Inside a parenthesized recursive member, ORDER BY and
  LIMIT work (A1.23).

**What the recursive member may contain [2.0.1 run; 1.5.2 behaved the same in every case].**

| construct in recursive member | result | case |
|---|---|---|
| CTE referenced twice (`tc x JOIN tc y`, i.e. delta × delta) | **allowed**, but each reference sees only the last delta, so non-linear TC comes out **incomplete** (32 instead of 55 rows) | A1.5 |
| `recurring.tc x JOIN recurring.tc y` (naive non-linear) | allowed, **complete** (55 rows) | A1.6; upstream test `test_recursive_cte_recurring.test` (Mumick "Magic is relevant" non-linear example, `ancestor` from `recurring.ancestor NATURAL JOIN recurring.ancestor`) |
| semi-naive non-linear `(tc ⋈ recurring.tc) UNION ALL (recurring.tc ⋈ tc)`, parenthesized | allowed, complete | A1.7; CYK "with two recursive self-references" in `recursive_cte_asql_ws2526.test_slow:11` |
| aggregate with HAVING, GROUP BY over the working table | allowed | A1.11, A1.12b |
| aggregate over `recurring.t` (the whole relation so far) | allowed | A1.13 |
| window function (`row_number() OVER (...)`) | allowed; it partitions the current delta only | A1.14 |
| DISTINCT | allowed | A1.15 |
| `NOT EXISTS` / `NOT IN` against the working table, against `recurring`, or against an EDB table | allowed; DuckDB does **not** check stratification or monotonicity | A1.16, A1.17, A1.18 |
| LEFT JOIN with the CTE on the left or on the right | allowed | A1.19, A1.20; upstream `test_outer_joins_recursive_cte.test` |
| scalar subquery and correlated EXISTS over the working table | allowed | A1.21, A1.22 |
| CTE nested inside the member, nested `WITH RECURSIVE` inside the member | allowed | A1.28, A1.29 |
| recursive CTE inside LATERAL (correlated) | allowed (upstream tests `recursive_cte_correlated_*`, `test_correlated_recursive_cte.test_slow`) | src |
| DML or COPY as a recursive CTE body | refused (`transform_select.cpp:39-46`) | src |

Practical consequence: non-linear rules are **expressible** but **expensive**. On a random graph with 1,500 nodes and 2,399
edges (TC = 1,094,194 rows, 8 threads):

| formulation | time |
|---|---|
| linear TC, UNION | 0.21 s |
| linear TC, `USING KEY (a,b)` UNION | 0.37 s |
| non-linear semi-naive with `recurring` | 27 s |
| non-linear naive `recurring × recurring` | 33 s |

All times include about 0.1 s of process start (case `a7.py`). A compiler should **linearize** where it can.

### A.2 Mutual recursion

**Not supported [2.0.1 run + src].** Each WITH entry is converted on its own (`transform_select.cpp:1078-1088`), and a CTE
cannot see a CTE declared later. In A1.25 and A1.26, two CTEs referencing each other fail with "Table with name od does not
exist". 1.5.2 gives the same error.

**Workaround: one CTE that carries all members of the strongly connected component.**

* *Tag column plus the union of all column sets* (A1.27: the even/odd pair in one CTE). Columns of the other member are NULL.
* *Tag plus one STRUCT per member*, or a *DuckDB UNION type* (both verified on 2.0.1).
* With `USING KEY`, the tag becomes part of the key: `USING KEY (pred, x, min(d))` (case K20).

**Costs.**

* Every member's rule reads one shared working table, filtered by tag, so there is a scan and filter per member per epoch.
* Rows are padded with NULLs, or carry STRUCT/UNION wrappers.
* Types must be unified per column position.
* Join and hash-table estimates mix the members.
* The rules of the component all run in the same epoch. This matches Logica's simultaneous update of a recursive component
  (the "cover" in `compiler/functors.py:780-850`).
* Different members cannot use different dedup or aggregation keys, except through the tag-in-key trick.

### A.3 `USING KEY` in 2.0.1: two variants, aggregates, `recurring`

**Syntax.** `WITH RECURSIVE t(cols) USING KEY (k1, k2, agg(col) [AS col], ...) AS (anchor UNION [ALL] step)`.

**Binding rules [src `bind_recursive_cte_node.cpp`, tests `recursive_cte_key_aggregation.test`].**

* A key entry is a bare column reference (`:71-86`).
* Any other entry must be a direct call to an **aggregate** (`:87-191`).
  * Its target column comes from the alias or from the first argument (`:143-163`).
  * FILTER, ORDER BY and DISTINCT inside the aggregate are refused (`:90-103`). K16 shows the ORDER BY error.
  * Subqueries in the aggregate arguments are refused (`:127-138`; test `recursive_cte_key_aggregate_subquery.test`).
  * A column may not appear twice, and may not be both key and aggregate (`:176-188`).
* At least one key column is required (`:201-203`).
* Every non-key column without an aggregate gets `LAST` (`:209-232`). So the default is "the newest row per key replaces
  the old one".
* Keys can be LIST or STRUCT (K15). NULL keys and collations follow GROUP BY / NOT DISTINCT semantics (union test,
  lines 68ff, 184ff).
* If the step does not reference the CTE, USING KEY is lowered to a plain `GROUP BY` (`:280-334`).

**The state.** A grouped aggregate hash table keyed by the key columns. The anchor and every step feed candidate rows into
it. **Aggregate states accumulate across all epochs; the table is never reset.** The final result is a drain of this table
(`DRAINING_FINAL_KEY_STATE`, `physical_recursive_cte.cpp:1430-1458`). Keys are never removed (K19: a key stays once derived;
model deletion with a tombstone column).

**`recurring.t`** is a **frozen snapshot** of that keyed state, taken at the start of the epoch.

* Updates collected during an epoch do not mutate the state that `recurring.t` reads (`:199`). They are committed in
  `PrepareFinalize` (`:1313-1317`).
* Test `recursive_cte_key_snapshot.test`: "Reading and replacing the same key advances once per epoch, never within the
  active epoch". Case K11 also checks this.
* Joins of `recurring.t` on the complete key, or on a proper subset of it, are executed as **direct hash-table probes**
  rather than full scans (`recursive_cte_key_probe.test`; the logs show `direct_probe_rows=518` for the PageRank case).
* Earlier I wrote that `recurring.t` was legal only together with USING KEY. That is wrong for 1.5+ and 2.0.1: in a plain
  CTE, recurring = the accumulated rows (A.1).

**The two variants differ in what the working table `t` (the frontier) holds, and in when recursion stops.**

| | `UNION ALL` ("candidate frontier") | `UNION` ("changed-key frontier"), **new in 2.0.1** |
|---|---|---|
| working table `t` in the next epoch | **all raw candidate rows** produced by this epoch, duplicates per key included (`:1401-1405`; K1b counted 1+2+4+8 = 15 candidates over 4 epochs) | **one finalized row per key that is new or whose finalized payload changed** (IS DISTINCT FROM per payload column; `physical_recursive_cte_delta.cpp:134-141, 448-503`; K2: 1+2+2+2 = 7) |
| type of the aggregated columns in `t` | raw (internal) types | aggregate result types (`bind_recursive_cte_node.cpp:238`; union test: `sum(INTEGER)` reads as HUGEINT) |
| termination | the step produces 0 candidate rows (`:1426`) | no key changed, i.e. the working table is empty (`:1408-1413, 1426`) |
| `VALUES (1,0) UNION ALL SELECT k, v FROM t` | **never terminates** (K3b, timeout) | **terminates**: "Reproducing the current value produces an empty delta and terminates recursion" (`recursive_cte_key_union.test:8`; K3) |
| inferior candidates (e.g. a longer distance under `min`) | stay in the frontier and keep expanding | "still aggregate inputs, but do not remain recursive work" (union test `:19`) |
| use for | step-wise replacement of state (PageRank, Game of Life in `benchmark/recursive_cte/queries/smoke/*.sql`), explicit counters | semi-naive aggregating fixpoints: shortest paths, connected components, reachability |

**How 1.5.2 differs [1.5.2 run + duckdb-main src].**

* 1.5.2 has no aggregates in `USING KEY`; `USING KEY (k, min(v))` is a parser error. That feature, #19481, reached main
  in Feb 2026 but no 1.5.x release.
* In 1.5.x, `UNION` in `USING KEY` is a **deprecated spelling of UNION ALL**: `deprecated_using_key_syntax` and a warning
  (duckdb-main `bind_recursive_cte_node.cpp:27-49`). K3 timed out on 1.5.2 and terminated on 2.0.1.
* 2.0.1 removed that setting (union test `:745`).
* Any code written for 1.5 with `USING KEY ... UNION` changes meaning on 2.0.1.

**Aggregating recursion (`Min=`/`Max=`) [2.0.1 run].**

* `D(x) Min= D(y) + w` on a **cyclic** weighted graph:
  `WITH RECURSIVE sp(node, dist) USING KEY (node, min(dist)) AS (SELECT 1, 0 UNION SELECT w.b, sp.dist + w.c FROM sp JOIN w ON w.a = sp.node)`.
  * Terminates with the correct Dijkstra distances (K4).
  * The same query with `UNION ALL` does not terminate (K4b).
  * The 1.5-compatible formulation, `USING KEY (node)` + `UNION ALL` + `LEFT JOIN recurring.sp` + `HAVING` improvement,
    also works (K4c).
* All-pairs `D(x,y) Min= ...`, linear (K5) and non-linear through `recurring` (K6): 36 pairs, sum 414. Same as the
  depth-bounded reference K7.
* `arg_min(via, dist)` gives the predecessor alongside the minimum (K18).
* `Max=` on a cyclic graph diverges (K8, timeout), as it does in Logica without a depth bound. A cap on the value or the
  depth makes it terminate (K8b).

**`Sum=`/`Count=` are where the semantics differ.**

* Logica recomputes `P_{i+1} = Agg(body(P_i))` in every step (diamond and flat unrolling, `compiler/functors.py:456-586`).
* `USING KEY` **accumulates** aggregate state across all epochs.
* For idempotent aggregates (`min`, `max`, `bool_or`, `bit_or`, set union) the fixpoint is the same.
* For `sum`/`count` it is not. Path counting on the unbalanced DAG 1→2→3, 1→3, 3→4:
  * `USING KEY (x, sum(n)) UNION` gives node 4 = **3**, which is wrong (P1d). The changed-key frontier re-sends the full
    new sum of node 3 rather than the increment.
  * `UNION ALL`, where the frontier carries per-path increments, gives the correct 2 (P1e), at the cost of path enumeration.
  * A Logica-style recompute with UNION ALL, an iteration column and an outer GROUP BY gives the correct 2 (P1f).
  * On a level-synchronised DAG, UNION happened to be correct (P1).
* **Rule for the compiler:**
  * Map `Min=`/`Max=` (and other idempotent aggregates) to `USING KEY ... UNION`.
  * Map `Sum=`/`Count=`/`Avg=` (non-idempotent) to the **replacement pattern**: `USING KEY (key)` with default `LAST`,
    a step that aggregates over `recurring.P` (the full previous state) and re-emits the complete new state, `UNION ALL`,
    and an explicit counter or stop condition. Or use `UNION` with LAST: it stops automatically once no value changes.
    Case R1-auto (logged): PageRank with 9-digit rounding stopped after **74 epochs**, with no counter column.
* **Caveat for the auto-stop.** If the state carries an iteration counter as a payload column, every key changes every
  epoch and auto-convergence never fires. R1/R1b ran to the cap of 1000.

**Iteration counters and stop conditions inside USING KEY [2.0.1 run].**

* A counter as payload, with `WHERE it < N` (K13: Newton iteration stopped by the data condition at it = 5).
* A global stop computed from the frozen state, `WHERE (SELECT max(chg) FROM recurring.s) > eps` (P2).
* A global stop in plain UNION ALL with a window over the current generation (P2b).
* `NOT EXISTS (SELECT 1 FROM s WHERE <stop row>)` as Logica's `stop=` signal (R4).

### A.4 Termination, iteration control, safeguards, memory

* **Bounded depth.** A depth or epoch column with `WHERE d < N` works everywhere (A1.2, P4). Notes:
  * Under plain UNION the depth column makes rows distinct, so on cyclic data the work grows with N.
  * **An exact emulation of Logica's depth N** for monotone rules is `USING KEY (a, b, min(d)) UNION ... WHERE d < N`. In BFS
    epoch order the first discovery is always the minimum. R2 matches the unrolled 8-step chain exactly (312,637 rows).
  * The counter must count **epochs** (iterations of the naive operator). That holds when every new row takes `d` from
    the working-table side.
* **Data-dependent stop.** Yes: in the step's WHERE, through a scalar subquery over the working table or `recurring`, or a
  window over the current generation (P2, P2b, R4, K13).
* **Safeguards.** There is **no** `max_recursion` / recursion-depth setting in 2.0.1 (searched `src/common/settings.json`).
  What exists:
  * `SET max_execution_time = <ms>` (`settings.json:1210`; P3: "INTERRUPT Error: Query exceeded maximum execution time"
    after 2 s). It is **not** in 1.5.2 ("unrecognized configuration parameter").
  * An outer `LIMIT` stops an infinite UNION ALL recursion (A1.24; test `recursive_cte_limit.test`).
  * Interrupt (Ctrl-C / `connection_interrupt`).
  * `max_memory`.
* **Memory [src + 2.0.1 run].**
  * DuckDB does **not** keep every iteration. Plain recursion keeps the current and the previous iteration buffers. Output
    is streamed after each iteration, and the consumer decides what to keep.
  * UNION additionally keeps the cumulative dedup hash table (every distinct row).
  * A referenced `recurring` table accumulates every row (plain) or holds the key state (USING KEY).
  * USING KEY keeps the key hash table plus the frontier.
  * Under `memory_limit='200MB'`:
    * UNION ALL with 30M streamed rows: fine (MEM1).
    * **UNION with 30M distinct rows: Out of Memory** (MEM2). The dedup hash table does not spill; with 2 GB it took 2.6 s.
    * UNION ALL plus a referenced `recurring` (30M accumulated rows): **completed in 9.4 s**, so the ColumnDataCollection
      was buffer-managed and spilled (MEM3).
    * USING KEY UNION with 1M keys × 30 epochs: fine (MEM4).
  * Size key states to fit in memory.
* **Performance machinery in 2.0.1** (relevant to cost models): invariant build reuse across epochs
  (`recursive_cte_invariant_build.test`; a hash-join build over an EDB is materialized once); direct key probes; parallel
  UNION/UNION ALL sinks; liveness-based column pruning of UNION ALL state (`recursive_cte_column_pruning.test`); per-epoch
  metrics through `CALL enable_logging('PhysicalOperator')` (`RuntimeMetrics` and `EpochSummary` with `epochs=…`, used
  above to count PageRank epochs).

### A.5 Other relevant features (2.0.1)

* **`MATERIALIZED` / `NOT MATERIALIZED` CTEs**: grammar `select.gram:39`, works (M1).
* **`query(sql)` / `query_table(name | [names], by_name)`** are `bind_replace` table functions
  (`src/function/table/query_function.cpp:107-131`). The argument is parsed (exactly one SELECT, `:12-44`) and returned as a
  `SubqueryRef`, which the binder binds in place of the call.
  * The argument must be a bind-time constant. Literals, constant expressions, macro parameters, `getvariable()` and
    prepared parameters work. A lateral column is refused (M4b, Q3).
  * A table macro over `query(<expression building SQL>)` works (Q1, Q2). This is the bind_replace substitute used in
    Part B.
* **Table macros**: `CREATE MACRO f(p) AS TABLE <SELECT>` works, including a recursive CTE with USING KEY inside (M12).
  A table name passed as a parameter must go through `query_table(p)`; a bare `FROM p` is not substituted (M5 vs M5b).
* **Lambdas**: `lambda x: …` works. The **arrow form `x -> …` is a Binder Error by default in 2.0.1** ("Deprecated lambda
  arrow"; `SET lambda_syntax='ENABLE_SINGLE_ARROW'` reverts it). This **breaks Logica's DuckDB dialect `Agg++`**,
  `LIST_REDUCE(LIST(%s), (a, b) -> a || b)` (`D:\repos\logica\compiler\dialects.py:491`), which I verified fails. List
  functions (`list_transform`, `list_filter`, `list_reduce`) work (M6).
* **`unnest(x, recursive := true)`** for nested lists and structs works (M7, M8).
* **STRUCT, LIST, MAP, JSON, UNION types** work, also inside recursive CTEs (M10, the mutual-recursion encodings).
  **VARIANT** exists (`42::VARIANT`, `variant_typeof` = INT32).
* **DML in CTEs** (`WITH x AS (INSERT … RETURNING …) SELECT …`) is new relative to 1.5.2 (M11), but not inside recursive
  CTEs.
* `CREATE RECURSIVE VIEW` works (M13). SQL variables (`SET VARIABLE`, `getvariable`) can parameterize depth (M14).

### A.6 Matrix: Logica recursion shape → one DuckDB 2.0.1 statement

| Logica shape | One statement? | Construct | Caveats / semantic differences versus Logica's unrolling |
|---|---|---|---|
| **Linear TC** `TC(a,b) :- E(a,b); TC(a,b) :- TC(a,c), E(c,b)` | **Yes** | plain `WITH RECURSIVE … UNION` (semi-naive set fixpoint) | Logica's default depth (8, or 32 in DuckDB diamond mode, `compiler/universe.py:753-756`) gives a **partial** result whenever the longest needed derivation is longer; the fixpoint CTE returns the **full closure** (benchmark: 312,637 rows at depth 8 against 1,094,194 at the fixpoint). For exact depth-N parity use `USING KEY (a,b,min(d)) UNION` + `d < N` (R2). `@Recursive(P, -1)` (until fixpoint) corresponds directly to UNION. |
| **Non-linear TC** `D(x,z) :- D(x,y), D(y,z)` | **Yes** | `recurring.D ⋈ recurring.D` (naive) or `(D ⋈ recurring.D) UNION ALL (recurring.D ⋈ D)` (semi-naive), in parentheses | Referencing `D` twice joins delta × delta and gives **incomplete** results (A1.5). Correct versions are about 100× slower than a linear rewrite on a 1M-row closure, so prefer linearization. Depth N under non-linear rules covers paths up to length 2^(N-1); counting epochs keeps parity. |
| **Mutual recursion** `A :- B…; B :- A…` | **Yes, through encoding** | one CTE with a tag column (plus STRUCT or UNION payloads); with USING KEY the tag goes in the key | No native support for CTEs that reference each other. All members advance in the same epoch, which matches Logica's component-wide step. Extra filtering, padding and type unification are needed. |
| **Aggregation in recursion, `Min=` / `Max=`** (shortest path, components) | **Yes** | `USING KEY (key, min(v) [, arg_min(...)]) UNION` (2.0.1): changed-key frontier, stops on convergence | Accumulation equals Logica's recomputation at the fixpoint. `Max=` on cycles diverges unless bounded, as in Logica. In 1.5.x: USING KEY UNION ALL plus explicit improvement filters on `recurring`. Order-dependent defaults (`LAST`) under parallel candidates: use explicit aggregates for determinism **[unverified detail]**. |
| **Aggregation in recursion, `Sum=` / `Count=` / `Avg=`** (PageRank-style, path counts) | **Yes, through the replacement pattern** | `USING KEY (key)` (LAST) + step that aggregates over `recurring.P` and re-emits the whole state; UNION ALL with a counter or stop, or UNION for auto-stop on exact equality | Do **not** use `USING KEY (k, sum(v)) UNION` for recompute semantics: it over-counts (P1d). Floating-point convergence needs rounding or a cap. A counter in the payload disables the UNION auto-stop. |
| **Negation, stratified** (`~Q` with Q in a lower stratum) | **Yes** | `NOT EXISTS` / anti-join against a CTE or table defined earlier | Matches Logica. |
| **Negation, non-stratified** (negating the recursive predicate, non-monotone steps such as Game of Life or "dies") | **Yes, as iteration** | full-state re-emission: plain `UNION ALL` + generation column (R3b, select the last generation), or `USING KEY (k) UNION ALL` over `recurring` (R3) | DuckDB does not check stratification. Plain `UNION` accumulates and cannot retract. Under USING KEY a key never disappears, so use a tombstone/alive column and filter at the end. Semantics = Logica's iterative step `P_{i+1} = F(P_i)`; there is no well-founded or stable-model semantics in either. |
| **Fixed depth N** (`@Recursive(P, N)`) | **Yes** | epoch counter in the row + `WHERE it < N`; for state iteration, a counter in a USING KEY payload | Exact for replacement iteration. For monotone rules, see the linear TC row. Logica's iterative (`> 20`) and diamond modes are host-driven loops of `CREATE OR REPLACE` statements; one CTE replaces them with one plan. |
| **Data-dependent stop** (`stop=` signal, convergence) | **Yes** | `WHERE NOT EXISTS (SELECT … FROM P/recurring.P WHERE <stop>)`, a scalar aggregate over `recurring` (`max(chg) > eps`), or USING KEY UNION's built-in "no key changed" | The stop signal is evaluated on the previous epoch's state, which is the same off-by-one as Logica's check after a step. `stop_cadence` would need `it % c` logic **[not tested]**. |
| **Runaway protection** | partial | `max_execution_time` (2.0.1), outer LIMIT, interrupt | No iteration-count limit setting. The UNION dedup and USING KEY hash tables do not spill. |

### A.7 Newer upstream work, i.e. what "enhanced recursion for iterative loops" refers to

Found in the 2.0.1 tree. I did not search upstream PRs (no network use).

* **`USING KEY` + `recurring`** (DuckDB 1.3+). `benchmark/recursive_cte/README.md` names the source: "How DuckDB is
  `USING KEY` to Unlock Recursive Query Performance" (db.cs.uni-tuebingen.de/publications/2025/using-key). Its workloads are
  BFS, Bellman-Ford, connected components, DVR, Game of Life, k-means, PageRank and Kruskal, all rewritten to "the current
  `USING KEY ... UNION ALL` syntax".
* **In 2.0.1, beyond 1.5:**
  * aggregates in `USING KEY` (#19481);
  * a real **UNION semantics for USING KEY**, the changed-key delta with convergence termination (test
    `recursive_cte_key_union.test`, 749 lines);
  * frozen state snapshots;
  * exact and partial key probes into the recurring state;
  * a final drain without re-execution (`recursive_cte_key_final_drain.test`);
  * invariant-build reuse, parallel sinks, column pruning, LIMIT early stop, ORDER BY inside members across epochs
    (`recursive_cte_ordered_member.test`), epoch logging.
* **"Iterative-like loops"**: the test corpus includes **Flummi**-generated programs (`recursive_cte_flummi.test_slow`;
  github.com/DBatUTuebingen/flummi). These are control-flow programs compiled into one recursive CTE with a label column (a
  trampoline). `recursive_cte_limit.test` shows the `"@loop"("$label", …)` pattern from issue #20838. The suite also
  includes Advanced SQL WS 2025/26 workloads (CYK, Sudoku, Marching Squares) and AoC 2022/2024. This is the Tübingen line of
  work (compiling iterative/PL-style programs to `WITH RECURSIVE`), and it is the most likely meaning of the user's phrase.
* **Not found:** any syntax for mutual recursion, for LATERAL recursion, for `ITERATE`/`LOOP`/`UNTIL`, for a recursion
  limit, or for `CYCLE`/`SEARCH` clauses (grammar `select.gram:34-41` has none).

---

## Part B — Teal (later target; expected stable with DuckDB 2.1)

Teal is a C# binding on DuckDB's C API v2 (`D:\repos\duckdb-capi2-dotnet`, HEAD `d2cdcce`, 2026-12-11). Branch `main`
follows DuckDB main (snapshot `main-3b0e327`, `v2.1.0-dev`). Branch `v2.0-cyanoptera` targets 2.0.1 (README.md:7-9). It is
local only and `[Experimental]` (`TEAL_V2_UNSTABLE`), and "a v2 binary is tied to one exact DuckDB build" (README.md:54-58).
The coordinator's framing applies: **Teal is a later target. The near-term integration is Fabricator on 2.0.1** (B.6).

### B.1 `bind_replace` or an equivalent

| mechanism | C API v2 in 2.0.1 (`src/include/duckdb_v2.h` of the 2.0.1 tree) | Teal |
|---|---|---|
| table function whose Bind returns SQL (C++ `bind_replace`) | **no.** The table-function API (`duckdb_v2.h:12979-14411`) has columns, cardinality and order, but no subquery setter | **missing.** It is item 3 of Teal's ask list: "`table_function_bind_set_subquery`, the C API's form of C++ `bind_replace`" (`docs/roadmap.md:10892`); also `docs/fabricator-mapping.md:51, 274` |
| replacement scan that produces SQL | **yes**: `duckdb_v2_replacement_scan_set_subquery(info, sql)` (`duckdb_v2.h:10420-10422`, unstable v2.0.0; exactly one SELECT, parsed at the call), plus `set_function_name` and `set_collection` | **yes**: `Subquery(string Sql)` replacement (`src/Teal/Registrations.cs:143-144`) |
| table macro (fixed SQL text with parameters) | **yes**: `duckdb_v2_macro_function_create(..., DUCKDB_V2_MACRO_FUNCTION_TYPE_TABLE, …)`, `set_body`, `extension_register_macro_function` (`duckdb_v2.h:9645-9835`) | **yes**: `Macro(Name, Parameters, Body, IsTable: true)`, extension registration only (`Registrations.cs:15`) |
| query pragma (SQL run in place of `PRAGMA x(...)`) | **yes**: `pragma_function_set_query_callback` (`duckdb_v2.h:10016`; the string may hold several statements) | yes (pragma functions, README.md:25-26) |
| **working substitute** | table macro over DuckDB's own `query(<scalar returning SQL>)`; verified with built-ins on 2.0.1 (Q1, Q2) | **measured by Teal**: `query(fluid(...))` behind a table macro gives "the same plan as hand-written SQL in all seven shapes", about 0.1 ms per bind (`roadmap.md:3201-3360`) |

### B.2 Running SQL on the calling connection

* **2.0.1: no.** Callbacks get a `duckdb_v2_context_handle` with an active transaction (`duckdb_v2.h:345-352`). The context
  only offers `context_get_config`, `get_factory`, `get_file_system` and `log` (`:1635, 2717, 2841, 4148`) plus the Arrow
  importer and exporter. There is no function that executes a statement through it. `connection_create` needs an
  `instance` (`:1980`), and no context, extension or factory call returns one. The extension entrypoint's struct says the
  context is "to read and run queries through" (`:2626-2630`), but 2.0.1 has no call that runs queries through it.
* **DuckDB main: yes, within limits** (Teal `CallContext.ConnectInTransaction()`, duckdb/duckdb#29485,
  `duckdb_v2_connection_create_in_transaction`; `docs/principles.md:143-153`, `docs/design.md:1485-1560, 1970-1985`):
  * The connection runs SQL inside the **calling statement's transaction**. It sees uncommitted rows and temp tables, and
    copies the search path.
  * It is closed when the callback returns (or when the binding's enumerator is disposed). It cannot
    begin, commit or roll back.
  * Using it in Bind makes DuckDB plan the caller's statement without table statistics (`roadmap.md:3354-3376`).
  * Open costs about 20 µs; a statement on it about 0.34 ms.
  * Still missing on main: a connection with a transaction of its own (`roadmap.md:10891`).

### B.3 Creating macros or views

* **At load time.**
  * **Macros: yes** (scalar and table macros, 2.0.1 and main).
  * **Views: no** v2 API. There is no catalog or DDL API (README.md:59).
  * Running `CREATE VIEW` at load through `ExtensionLoad.Context.ConnectInTransaction()` type-checks on main
    (`src/Teal/Extension.cs:26` exposes a `CallContext`), but I found **no test or doc showing it at load
    [unverified]**. On 2.0.1 it is impossible.
* **On demand (from a callback).**
  * 2.0.1: no.
  * main: yes, through `ConnectInTransaction()`. Per `design.md:1970-1985`: `CREATE VIEW` or `CREATE TABLE` without TEMP
    lands in the database at commit, and the caller's ROLLBACK removes it. Name objects uniquely; a failed DDL aborts the
    caller's transaction; prefer CTEs or subqueries.

### B.4 What `logica(...)` would look like in Teal today (main branch; the same shape works on the 2.0.1 branch)

**Recommended shape.** A deterministic scalar compiler plus a table macro over `query()`. DuckDB then plans the
generated `WITH RECURSIVE` natively (pushdown, parallelism, statistics), and nothing crosses the managed boundary at
execution.

```csharp
[DuckExtension("logica")]
public static partial class LogicaExtension
{
    // logica_sql(program VARCHAR, predicate VARCHAR) -> VARCHAR : one complete SELECT (WITH RECURSIVE ... SELECT ...)
    [DuckScalar("logica_sql")]
    static string Compile(string program, string predicate) => LogicaCompiler.ToDuckDbSql(program, predicate); // pure, cached

    static void Load(ExtensionLoad load)
    {
        load.Add(new Macro("logica", ["program", "predicate"],
            "SELECT * FROM query(logica_sql(program, predicate))", IsTable: true));
        // optional: FROM 'path/prog.l' or FROM logica_Path via a replacement scan returning new Subquery(sql),
        // reading the file through CallContext.Files
    }
}
// SQL:  SELECT * FROM logica('Path(a,b) :- E(a,b); Path(a,c) :- Path(a,b), E(b,c);', 'Path');
```

(Signature shapes follow `design.md §4.6/§6` and `Registrations.cs`; I did not compile this sketch.)

**Limits today.** These are inherited from `query()` and were measured in `roadmap.md:3356-3376`.

* Arguments must be bind-time constants (no per-row programs or lateral).
* Exactly one SELECT per call. Multi-statement or host-driven iteration plans have no place; use a query pragma for
  fixed statement lists.
* No `$n` parameters in the generated text, so quote literals.
* The compile runs at **every bind** (EXPLAIN, PREPARE, each use of a view), so it must be pure, deterministic and
  cached.
* Errors surface as ordinary statement errors.
* Program text with `'` must be escaped by the caller, or read from a file through a replacement scan.

**Missing pieces.**

* A real table-function `bind_replace` (`table_function_bind_set_subquery`), which would drop the `query()` indirection.
* Lateral/correlated arguments. Table in-out functions exist on main, but they produce rows, not plans.
* On 2.0.1, context-level SQL, e.g. to look up EDB schemas during the compile. DuckDB binds the generated SQL anyway, so
  this is needed only if the compiler wants types up front.
* Catalog integration: the predicates are not visible to `SHOW TABLES` or `information_schema`.
* A stable C API band. Each DuckDB build needs its own extension binary.

### B.5 Fabricator (near-term, 2.0.1): the shortest path

Fabricator is a C++ extension that hosts CoreCLR (`D:\repos\fabricator-extension\README.md`).

* It already ships **SQL-generating table functions with real `bind_replace`** (`kind == "table_sql"`):
  * C#: `ISqlTableFunction.GenerateSql(RecordBatch args) → string`;
  * C++: `FabricatorSqlGenBindReplace`, `src/catalog/fabricator_schema_entry.cpp:2519-2545, 3985-4004`;
  * design: `docs/macros-and-sqlgen-functions.md §2`.
* Plugins can declare global ones; `fluid_replacement_query` does.
* It also supports C#-declared macros (§1) and provider-declared views (§5, ABI v77), and has a host-query service
  (`fabricator_host_query.cpp`) if a host-driven iteration fallback is ever needed.
* **`logica(program, predicate)` as an `ISqlTableFunction` in a Fabricator plugin** gives exactly the bind-replace
  behaviour on 2.0.1, with the same authoring rules as `query()`: constant arguments, one SELECT, a pure generator, quote
  literals (`DuckSql.QuoteIdent` / `Literal`), `docs/macros-and-sqlgen-functions.md:438-466`.

### B.6 Design rules a library consumed by Teal should follow

From `docs/principles.md`, `CLAUDE.md`, the csproj files and `design.md §6`.

* **Target framework and language.**
  * Teal and Teal.Arrow are `net11.0` only (C# 15: unions, closed hierarchies; `src/Teal/Teal.csproj:3`).
  * Teal.Native is `net10.0;net11.0` (`src/Teal.Native/Teal.Native.csproj:4-5`).
  * Teal.Generators is `netstandard2.0`.
  * Logicanet's rule is **C# 14 / net10+**. A net10.0/C# 14 compiler library **can be referenced by** a net11.0 Teal
    extension project, but not the reverse.
  * So: keep the Logicanet core at net10.0 (optionally multi-target net11.0) with **no reference to Teal**. Put the
    DuckDB glue (Teal extension, or Fabricator plugin) in a separate net11/C# 15 project (Teal) or in whatever Fabricator's
    plugin contract targets **[I did not check Fabricator's TFM]**.
* **NativeAOT and trimming.** Teal writes to "the stricter of the two: no reflection, no run-time code generation"
  (`design.md:3624-3626`); `IsAotCompatible=true` on all assemblies. The library must be AOT/trim-clean:
  * no `System.Reflection.Emit`, no `dynamic`, no runtime assembly loading;
  * source-generated JSON or regex if used;
  * no warnings under `<IsAotCompatible>`.
  * Each NativeAOT extension has its own GC (`design.md:3614-3622`).
  * A CoreCLR-hosted variant (Fabricator) relaxes this, but stay AOT-clean so both hosts work.
* **Threads and state** (M7, M8). Callbacks arrive on DuckDB threads, so no thread statics or `AsyncLocal`. Any shared
  cache (for example compiled SQL by `(program, predicate)`) must be thread-safe. Compilation must be **pure and
  deterministic**: it is re-run per bind.
* **Errors** (M10). Callbacks are exception firewalls in Teal. The library should throw ordinary exceptions with precise
  messages, which surface as DuckDB errors; it should not rely on process-level handlers.
* **Allocation and text** (M1, M4, N5). Nothing per row on the hot path. Since the compiler runs at bind, allocation is
  acceptable there. Offer `string` APIs; `ReadOnlySpan<byte>` UTF-8 overloads are a plus.
* **Version coupling** (S5, K3, M11). The DuckDB SQL dialect target is 2.0.1 now and 2.1 later. Isolate dialect choices,
  e.g. `lambda` syntax and USING KEY UNION semantics, which differ between 1.5 and 2.0, behind a dialect/version switch.

---

## Appendix 1 — 1.5.2 versus 2.0.1, as observed

| case | 1.5.2 | 2.0.1 |
|---|---|---|
| `USING KEY (k, min(v))` and other aggregates | Parser Error | works |
| `USING KEY ... UNION` reproducing the same value | runs forever (UNION is a deprecated alias of UNION ALL) | terminates (changed-key delta) |
| `SET deprecated_using_key_syntax` | exists | removed |
| `max_execution_time` | unknown setting | exists, interrupts runaway recursion |
| `WITH x AS (INSERT ... RETURNING)` | Parser Error | works |
| arrow lambda `x -> …` | (not tested on 1.5.2) | Binder Error by default |
| plain-CTE `recurring`, non-linear references, aggregates/windows/NOT EXISTS in the member, mutual-recursion error, the trailing-branch parser rule | same | same |

## Appendix 2 — Case index

`a1.py` (A1.1–A1.31, plain recursion), `a3.py` (K1–K20, USING KEY), `a4.py` (P1–P5, aggregates and stops), `a5.py`
(P1d–P1f, M1–M14), `a6.py` (Q1–Q3 bind_replace substitute, MEM1–MEM4), `a7.py` (TC benchmarks), `a8.py` (R1–R4,
replacement iteration). Run them with `python -u <script>` from the scratchpad `rec` folder.
