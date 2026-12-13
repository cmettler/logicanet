# Synthesis — what to build, and what the user decides

Draws together reports 00–07 (2026-12-13). Each claim cites the report that holds its evidence; the reports
cite `file:line` in Logica at `dd47d30`. Decisions the user still has to make are in §9 and in `CLAUDE.md`.

## 1. The reference, described as a machine

**Parser** (01). There is no tokenizer and no grammar: a cascade of "try this shape, else the next" over string
slices, splitting at bracket depth 0. The output is untyped dicts. The parser already rewrites a lot:
negation and `=>` become `IsNull(combine Min= 1 :- …)`, `|` is expanded to DNF, `:=` becomes `@Make`, `l[i]`
becomes `Element`, multi-body aggregation gets an auxiliary predicate, imports are prefixed. Cost is quadratic
in infix-chain length and nesting (80 operators: 1.5 s; 100: `RecursionError`); the 310-file corpus takes 33 s.

**Compiler** (02). `LogicaProgram` runs, in order: recursion unfolding (generates Logica *source text* from
`recursion_library.py` and re-parses it), annotation collection, functor expansion (`@Make`), the dialect
library (re-parsed on every construction: 1.8 s of a 2 s compile), `CompleteFunctorIslands` (in
`neural_logica.py`, but on the plain SQL path), whole-program type inference (mutates the AST). Then per rule:
`RuleStructure` (the only real IR) → injection → variable elimination → per-rule types → SQL text. The product
is a **plan** (preamble, named actions with SQL and `requires`, iterations, final predicates), not a script.

**Runtime** (03). Concertina executes the plan: each intermediate predicate becomes
`CREATE OR REPLACE TABLE logica_home.X AS …`; loops re-queue members until a count is reached or a stop signal
fires. The stop signal is a file: DuckDB `COPY`s the stop table to `/tmp/logical_stop_<time>_<pred>.json` and
Python checks whether it is non-empty. Fixpoint ("∞") is a SQL comparison of two sorted `ARRAY_AGG`s of the
whole relation, surfaced through the same file.

**Where the bytes live.** All relation data stays in DuckDB, in ordinary tables in schema `logica_home`, never
dropped. Each loop round rewrites every member table in full: evaluation is naive, not semi-naive. The host
holds only the final rows and the stop-file text. Worst case: members × rounds DDL statements, each rewriting a
full table (in the user's database file when it is file-backed), plus two full sorts per round for a fixpoint
check (03 §7).

## 2. Semantics the port must pin down

- **Recursion is bounded iteration, not a fixpoint.** On DuckDB the default is "diamond" mode with **32**
  rounds (02 §3, 03 §1; 8-level unrolling is the default on the other engines only, and the website's "8").
  Members run in order within a round (Gauss–Seidel). Deeper closures are **silently truncated** at the bound.
  `@Recursive(P, ∞)` runs to a fixpoint (bag equality of the main predicate); `stop: S` stops when `S` is
  non-empty.
- **Stop scheduling has a quirk the goldens depend on**: the check is per member, so members ordered before the
  stop member run one more time (03 §1); `duckdb_stop_test` returns 14 for the condition `N() > 10` (02 §3).
- **Negation** is a correlated scalar subquery: `(SELECT MIN(…) … WHERE <correlation>) IS NULL` (02 §4).
  DuckDB plans it as a single-row subquery join, not an anti join (07 §5).
- **Parser quirks are semantics**: `a * b / c` is `a * (b / c)`; `&&` and `||` swap precedence between
  propositions and expressions; `_` breaks keyword detection (01 §7, 33 quirks verified).
- **Types are required for DuckDB**: list literals are emitted as `[…]::T[]` and do not compile without an
  inferred element type; external tables are untyped (`Any`), and nothing reads DuckDB schemas (03 §5). The
  production inference is `type_inference/research/`; the rest of `type_inference/` is legacy.
- **Reference defects** (reproduced by the agents): a functor copy of an `∞` diamond stops early (24 of 45 pairs),
  a user `@Ground` on a diamond predicate is dropped, `print` order depends on `PYTHONHASHSEED` (02); a saved
  plan run twice gives wrong results because the stop file is never deleted, and the plain script path returns
  8 rows instead of 12 for a recursive program (03).

## 3. The design: a ladder of immutable representations

Reports 02, 03 and 07 independently arrive at the same shape. One program, several pictures, each with an
explicit transformation to the next (representation independence):

| # | representation | holds | replaces in the reference |
|---|---|---|---|
| 1 | **Syntax tree** | the parsed program, spans into the source | parser dicts |
| 2 | **Core program** | desugared rules with `Not` and `Aggregate` kept explicit | the parser's rewrites (negation is lowered to `IsNull(combine)` only in the SQL backend) |
| 3 | **Program model** | predicates, typed annotations, dependency graph, SCCs, strata | `LogicaProgram` bookkeeping |
| 4 | **Types** | a type per expression and predicate, in side tables | in-place AST mutation |
| 5 | **Conjunctive queries** | one per rule, after injection and elimination | `RuleStructure` |
| 6 | **Relational algebra DAG** | Scan, Values, Select, Map, FlatMap, Join, SemiJoin, AntiJoin, UnionAll, Distinct, Aggregate, Window, TopK, **Fixpoint** | the CTE/ground/subquery decisions in `PredicateSql` |
| 7a | **DuckDB SQL AST** → text | | string templating |
| 7b | **Execution plan** | setup, materialisations, loops, outputs, column types | Concertina plan |
| 7c | later: DbspNet `LogicalPlan`; OpenIVM-shaped SQL | | — |

**The Fixpoint node** is where recursion lives: `Members` (the mutually recursive relations of one SCC),
`Imports` (loop-invariant inputs hoisted out), per-member `Init` and `Step`, `Bound` (n or unbounded), `Stop`
(none, convergence, stop relation), `Schedule` (Gauss–Seidel as in the reference), set or bag semantics, and
computed facts (linear, monotone). Recursion unfolding becomes a lowering decision of the backend, not a
source-text rewrite at the start of compilation (02 §8, 07 §6).

How the five Dirac properties apply:

- **Conservation**: the meaning of a program is invariant under every lowering. The Fixpoint node carries the
  exact semantics (bound, stop, schedule); a backend that cannot preserve them must refuse, not approximate.
- **Symmetry**: the same Fixpoint lowered as host loop, unrolled CTE chain, or single recursive statement gives
  identical results. That is a property test over the corpus, not a hope.
- **Representation independence**: the ladder above; the Concertina JSON is one more picture of 7b (§7).
- **Notation**: annotations are typed records, so an annotation that cannot work on DuckDB (`@CompileAsUdf`
  emits BigQuery syntax) is a compile error, not broken SQL. The generated names (`_diamond`, `_portal`, `_fN`,
  …) are an inter-pass contract in the reference (04 §1); in Logicanet they are internal and need not leak.
- **Correspondence**: same program, same results as the reference on the integration corpus, and the reference's
  plans run on Logicanet's executor and vice versa.

## 4. Running recursion inside DuckDB 2.0.1

Every loop shape the reference emits can be written as **one** DuckDB 2.0.1 statement (03 §3): a single
recursive CTE whose working table is the complete previous state, with tagged rows per member plus a control
row `(it, stopped)`; the step recomputes all members in order and evaluates the stop predicate. It reproduced
`duckdb_diamond_stop_order_test` row for row, quirk included. A `USING KEY (tag)` variant with each relation as
one `LIST<STRUCT>` keeps only the latest state.

Measured on a 200-edge chain, run to a fixpoint (03 §3):

| variant | time | rows held |
|---|---|---|
| native semi-naive `UNION` (Logica semantics only in some cases) | 0.24 s | 20,100 |
| single statement, `USING KEY` + list state | 1.2 s | latest only |
| single statement, `UNION ALL` state | 2.4 s | 2.69 M accumulated |
| host loop (reference behaviour) | 3.1 s | latest tables |

**What DuckDB 2.0.1's recursive CTEs actually do** (06 Part A, every claim run on the 2.0.1 binary and
checked against 1.5.2):

- Inside the recursive part, the CTE name is only the **delta** (rows of the previous iteration); it stops when
  an iteration yields nothing. `UNION` deduplicates against everything seen: a semi-naive set fixpoint.
  `recurring.<cte>` holds all rows so far.
- **Non-linear rules** referencing the CTE twice join delta × delta and are **silently incomplete** (06: 32 of
  55 rows; 03: 21 of 36). Correct forms go through `recurring`, but are slow (27 s for a 1.09 M-row closure
  against 0.2 s linear): the compiler should linearise where it can.
- **Mutual recursion** is not supported; one CTE with a tag column (NULL-padded union of columns, or a STRUCT /
  UNION payload) works, and all members advance in the same step.
- **`USING KEY … UNION` is new in 2.0.1**: the state is a key hash table, aggregates such as `min`, `arg_min`,
  `sum`, `list` may sit in the key list, the next iteration sees one row per key that is new or changed, and it
  stops on convergence. On 1.5.2 the same query loops forever. `USING KEY (node, min(dist)) UNION` gives
  correct shortest paths on cyclic graphs, so **`Min=`/`Max=` recursion fits natively**.
- **`Sum=`/`Count=` do not**: USING KEY accumulates across iterations where Logica recomputes each step
  (3 paths instead of 2 on a small DAG). The "replacement" pattern (default `LAST`, re-emit the whole state
  from `recurring`) matches Logica.
- **Exact depth-N parity** for monotone rules: `USING KEY (a, b, min(d)) UNION … WHERE d < N` matched the
  reference's unrolled 8-step chain (312,637 rows; the full closure has 1,094,194). Data-dependent stops work
  as conditions on `recurring`.
- **Keys cannot be retracted**: non-monotone steps need a tombstone column or full-state re-emission with a
  generation column.
- **Memory**: intermediate iterations are not kept, output streams. But the `UNION` dedup table and key tables
  never spill: deduplicating 30 M rows under a 200 MB limit runs out of memory; a 30 M-row `recurring` spilled
  and finished. There is no recursion-limit setting (only `max_execution_time`, `max_memory`, interrupt).
- **Traps for the SQL printer**: in `anchor UNION q1 UNION q2` only the last branch is recursive, so write
  `anchor UNION (q1 UNION ALL q2)`; the arrow lambda `x -> …` is a Binder Error by default in 2.0.1, so the
  reference's DuckDB `Agg++` fails there; use `lambda a, b: …`.
- This is what "iterative-like loops" refers to: the 2.0.1 tree carries the USING KEY work from the Tübingen
  paper "How DuckDB is USING KEY to Unlock Recursive Query Performance" and a test that compiles loop programs
  into one recursive CTE with a label column. There is no new syntax for mutual recursion or loops.

| Logica shape | one statement? | how (06 §6) |
|---|---|---|
| linear transitive closure | yes | plain `UNION`; full closure, whereas Logica's bound returns a partial one |
| non-linear closure | yes | through `recurring`; slow, linearise |
| mutual recursion | via encoding | tag column |
| `Min=` / `Max=` | yes | `USING KEY (k, min(v)) UNION` |
| `Sum=` / `Count=` | yes | replacement pattern |
| stratified negation | yes | anti-join against an earlier CTE |
| non-monotone steps | yes, as iteration | generation column or tombstones |
| fixed depth N | yes | iteration column |
| data-dependent stop | yes | condition on `recurring` |

**What still needs the host** is side effects, not recursion: persisted `@Ground` and `COPY`, `ATTACH` /
`LOAD` / `SET`, the sequence behind `UniqueNumber()`, several outputs sharing intermediates, column types unknown
at compile time (03 §3).

## 5. Integration

**Fabricator, now** (05; measured on 2.0.1):

- **bind_replace works today with no C++ change.** An `ISqlTableFunction` returns SQL text; DuckDB re-binds it
  in the caller's context, the call vanishes from the plan, filters push down natively. Arguments must be
  constant; one SELECT only.
- **The generator runs on every bind** (EXPLAIN, DESCRIBE, CREATE VIEW, each use of a view, each EXECUTE).
  Logicanet needs its own compile cache and must not write anything during generation.
- **Host queries run on a separate connection** and read committed state only; temp tables made during bind
  are invisible to the statement being bound, except through `Publish(sql)` (single-use, no projection
  pushdown).
- **Ranked options**: (1) pure bind_replace for single-statement programs; (2) hybrid: a generated SELECT that
  calls a Logica-owned table function `logica_fixpoint(...)` which runs a host loop at execute time;
  (3) iterate during bind and `Publish` (works: a 49-round closure in 0.5–0.8 s against 0.003 s native);
  (4) a table function running the whole program; (5) persistence: `logica_define(name, program, pred)` creating
  a view or table macro through host exec.
- Since every loop shape fits one statement (§4), option 1 covers far more than expected; option 2 is needed
  only for the side-effect cases, and for recursion whose dedup or key state would not fit in memory (§4).
- **Packaging**: Logicanet is a dependency-free library (program → SQL or plan); a thin adapter references
  `Fabricator.Abstractions`. Fabricator ships `net11.0;net10.0;net8.0`; its framework-dependent payload has a
  `net8.0` floor (05 §6).

**Teal, later** (06 Part B): C API v2 has no table-function bind_replace (on 2.0.1 or main). The substitute,
measured by Teal at about 0.1 ms per bind with the same plans as hand-written SQL, is a pure cached scalar
`logica_sql(program, predicate)` plus a table macro
`logica(program, predicate) AS TABLE SELECT * FROM query(logica_sql(program, predicate))`; the same route
already works in Fabricator (05). Teal cannot run SQL on the calling connection on 2.0.1; on DuckDB main
`CallContext.ConnectInTransaction()` can. Rules for a library Teal consumes: no Teal reference in the core, the
DuckDB glue in a separate project (Teal is `net11.0`/C# 15), AOT- and trim-clean, no thread statics or
`AsyncLocal` (callbacks arrive on DuckDB threads), thread-safe caches, deterministic output, a dialect that can
switch by DuckDB version (lambda syntax, USING KEY semantics).

**Incremental, stage two** (07): DbspNet takes a public `LogicalPlan`, so Logicanet lowers rung 6 to it
directly; Logica's SQL text would not even parse there. OpenIVM wants one view per predicate, `NOT EXISTS` for
negation, and no recursion. Neither engine maintains Logica's recursion fully today; see §8 for what DbspNet
would need.

## 6. Scope

| now | later | never |
|---|---|---|
| parser (faithful port), core compiler, type inference (`research/` path), DuckDB backend, execution plan + executor, Concertina-JSON interop, `CompleteFunctorIslands` semantics, `@Extension` (`LOAD`), the iteration-plan seam (empty registry) | a native recursion engine in the spirit of Socrates (in-process, Arrow instead of CSV); TKP and timeline functions as C# functions; the proposition REPL; OpenIVM and DbspNet backends | neural/JAX runtime, `logix.py`, `tkp_logica.py` learning, the Python→C++ extension toolchain, LLM UDFs (SQLite only), visualisation, Clingo (seams documented in 04), the `/tmp` stop file, BigQuery UDF emitters |

## 7. Testing

- **Parser**: an AST JSON writer matching the reference's `json.dumps(sort_keys=True, indent=' ')`, diffed over
  all 310 `.l` files plus a quirk corpus (01 §6).
- **Compiler**: compare **query results**, not SQL bytes. Byte equality would mean replaying the reference's
  counter allocation and is impossible for stop programs (02 §8).
- **Executor**: run the reference's saved plans (`logica <file> compile`, `tools/plan_exec.py`) on Logicanet's
  executor and the other way round; delete stop files and normalise timestamps first (03 §6).
- **Lowering symmetry**: host loop, unrolled, and single-statement lowerings must agree on every recursive test.
- **Benchmarks**: parse and compile time against the reference's ~2 s per program; execution time per lowering.
- Running the reference on Windows needs a stub: `logica.py` imports `readline` (02, 03).

## 8. Requirements for DbspNet (for the DbspNet project)

From 07, for the user's option to extend DbspNet and offer changes upstream (`CLAUDE.md`, Decisions):

- mutual recursion: one fixpoint over several relations (DBSP nested circuit with several feedback streams);
- `Min=` / `Max=` inside recursion (shortest-path programs);
- check two suspected gaps (from reading only): non-linear recursion is not rejected; the semi-naive seed may
  miss ΔA⋈B when a step joins two imported tables;
- list/array values; `ArgMin`/`ArgMax`, list and string aggregates;
- AOT compatibility (today: `Reflection.Emit`, compiled expression trees);
- a stable public `LogicalPlan` construction API (today: internal setters, internal function registry,
  process-global dialect settings).

Logica programs whose result depends on the round count (bag recursion, `Sum`/`Count` in recursion, stop
predicates, negation through recursion) have no DBSP fixpoint meaning; they stay bounded iteration (07 §6).

## 9. Questions for the user

See the conversation of 2026-12-13 and `CLAUDE.md` → "Open questions" / "Decisions" for the answers.

1. **Recursion semantics.** Faithful bounded iteration (depth 32 default on DuckDB, silent truncation), a true
   fixpoint by default, or both with an explicit switch?
2. **Reference defects and quirks.** Reproduce them (correspondence with the goldens) or fix them and
   regenerate the affected goldens? Covers parser quirks such as `a * b / c`, the stop-scheduling overshoot,
   the functor-copy stop defect, and DuckDB library functions that are broken in the reference (`Sort`,
   `Median`, `DateAddDay`, BigQuery-only "bulk" functions).
3. **Target frameworks.** `net10.0;net11.0` (guidelines), or add `net8.0` for Fabricator's framework-dependent
   payload?
4. **C# version.** 14 (guidelines) or 15 (Teal, .NET 11 SDK)?
5. **Where the Fabricator adapter lives**: in this repository (`Logicanet.Fabricator`) or in
   fabricator-extension as a plugin (`Fabricator.Logica`)?
6. **License** of Logicanet: Apache-2.0 like the reference?
