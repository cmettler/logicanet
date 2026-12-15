# 13 — DbspNet as the incremental backend: what Logica's recursion needs and what DbspNet maintains

F13 of the review (`docs/deferred.md`, "later: after the adapter"; the adapter is done). The question, from the user's
request of 2026-12-15: what does DbspNet lack against the recursions of the corpus? OpenIVM is left out. It has no
recursion, as the user expected, and that is confirmed at its current HEAD `7dfe65b6`, unchanged since report 07:
- `docs/limitations.md:27`: "Recursive CTEs | Semi-naive evaluation not yet implemented";
- a `REC_CTE` falls to `MarkIncompatible` (`src/core/incremental_checker.cpp:641-643`, report 07 B5).

Sources:
- `D:\repos\dbsp-net` at `600edee`, read and run in a clone. Report 07 Part A was written at `df57304`, 148 commits
  earlier.
- Logicanet's own model of the corpus (rungs 3 to 7) at `a79d587`.
- Citations into DbspNet are `path:line` at `600edee`.

Probes are in `probes/dbspnet/`:
- `probes/`: a console project. Each case compiles a program through DbspNet's public API and pushes inserts and
  deletes over 100 to 400 seeded steps. After every step it compares the integrated output with an independent
  oracle in plain C#. The project ran on `net10.0` and `net11.0`; a subset also ran as NativeAOT.
- `classify/`: a classifier over Logicanet's model of every corpus program, its output, and the runs it made on
  DuckDB 2.0.1.

## 0. Answer

1. **DbspNet's recursion has not changed since report 07.**
   - There is no commit under `src/DbspNet.Core/Operators/Nested/` since `df57304`.
   - Mutual recursion, aggregation and negation inside recursion are not planned anywhere.
   - The 148 commits are robustness and production work: fail-stop, exactly-once output, checksums, mutation testing,
     a DuckDB oracle for non-recursive SQL.
   - Nested types (LIST, STRUCT values), `ARG_MIN`/`ARG_MAX`, `ARRAY_AGG` and multi-argument aggregates are still
     missing. They are listed as P1/P2 in `docs/skipped.md`.
2. **What it maintains correctly** (ran, inserts and deletes) is one positive, set-semantic recursive relation under
   two conditions:
   - each recursive branch reads the relation **once**;
   - each branch reads **at most one occurrence of one input**.

   Within that shape it is right, including mutual recursion written as **one tagged relation**, and a body that
   reads a derived table or another program view.
3. **Outside that shape it is silently wrong** (ran; the cause confirmed in the code):
   - **Non-linear rules** (`tc ⋈ tc`) miss tuples: on a chain 1→2→3→4 the first step lacks `(1,4)`. The frontier
     loop computes `step(frontier)` with the frontier as the only recursive input, which is frontier ⋈ frontier and
     never frontier ⋈ R (`SemiNaiveFixpointOperator.cs:194-206, 270-275`).
   - **A branch with two input occurrences** (`r ⋈ e1 ⋈ e2`, or one table read twice) is wrong whenever a step
     changes only some of them. The insert seed and the DRED seed evaluate the body with every input set to its delta
     at once (`:194, :220, :263-268`).
   - What it rejects is listed in §2: `MIN` in recursion, `NOT EXISTS`, `DISTINCT`, `LEFT JOIN`, `UNION`, two
     mutually recursive CTEs or views.
4. **What the corpus needs:**
   - 60 recursive components of Logicanet's own (no functor copies; socratic and neural excluded), in 53 programs.
   - Of these, **exactly one** fits the shape DbspNet maintains today: `L` of `psql_graph_coloring_test.l`. Its
     values grow without end, so it has no fixpoint at all.
   - **27 are non-linear.**
   - **48 do not qualify for a least fixpoint**: they are bags, aggregate other than `Min=`/`Max=`, negate or
     aggregate over a member, or have a stop or the iterative style.
   - **7 more need `Min=`/`Max=` inside the recursion.**
5. **The bound is a meaning, not only a guard.** The corpus has 23 programs with oracle goals whose components can be
   iterated to convergence. In **10** of them the rows depend on the faithful bound: the iteration to convergence
   never settles, overflows, runs out of memory, or gives other rows. An incremental backend that maintains only
   fixpoints would change the meaning of those programs. That is consistent with the decision of 2026-12-13:
   faithful by default, fixpoint by opt-in.
6. **Recursion aside**:
   - **69 of the 163 programs** with oracle goals have a list or record column in what their goals read, and **58**
     unnest a list.
   - About 30 use `List=`/`Array=`/`Set=` and about 20 `ArgMin=`/`ArgMax=` or their variants.
   - None of these exists in DbspNet. Only **70 programs** are free of nested types and unnesting.

   These gaps block more of the corpus than the recursion does.

**Conclusion.** A Logicanet backend on DbspNet cannot rest on DbspNet as it is, for recursion or for half of the
non-recursive programs. The work is mostly DbspNet's (§5). On Logicanet's side, a lowering of rung 6 to DbspNet's
`LogicalPlan` can start on the non-recursive programs without nested types. Recursion can follow in three classes:
the least fixpoint natively; the faithful rounds unrolled when the depth is fixed; everything else an error that says
why (§4).

## 1. What the corpus's recursion needs

**Method.** The classifier (`probes/dbspnet/classify/Classify.cs`) builds each corpus program as DuckDB, the way the
tests do. For every recursive component of `ProgramModel.Recursion` it records:
- the members, the helpers, the style and the depth;
- stop and satellites;
- set or bag (every member `distinct`);
- the aggregations of the members' heads;
- whether a member is read under a negation or inside a body's aggregation;
- the most member reads in one clause (linearity) and the most other relations read beside them (imports);
- unnesting, and list or record columns (from rung 4's signatures);
- whether `mode: "fixpoint"` accepts it (F1's check, `FixpointCheck`).

For each program with goals in the results oracle, it also runs every goal twice on DuckDB 2.0.1:
- the faithful plan;
- the plan with every eligible component (diamond, fixed depth, no stop) rewritten to `@Recursive(P, -1)`, iterated
  until nothing changes, capped at 5,000 steps.

Output: `components.tsv` (120 components), `programs.tsv` (338 programs that build), `failures.txt`.

**The components.**
- 120 components in all: 16 functor copies, 16 neural, 28 socratic, and **60 others in 53 programs**.
- 37 of those 60 are in the 30 programs whose goals the oracle runs.

| property | of 60 | of the 37 with oracle goals | what DbspNet does with it today |
|---|---|---|---|
| mutual recursion (more than one visible member) | 18 | 14 | right as one tagged relation, when each rule reads one member |
| non-linear (a clause reads members twice or more) | 27 | 16 | accepted, **wrong** |
| two or more inputs beside the recursive read in one clause | 8 | 6 | accepted, **wrong** unless hoisted into a view |
| a bag (some member not `distinct`) | 31 | 20 | the recursion is forced to a set |
| head aggregation `Min=`/`Max=` only | 8 | 6 | rejected |
| other head aggregation (`+=`, `ArgMin`, `List`, `Array`, TKP's `T2P`…`T4P`, `*=`) | 21 | 9 | rejected |
| a member read under a negation | 6 | 4 | rejected |
| a member read inside a body's aggregation | 7 | 3 | rejected |
| `stop:` | 6 | 3 | no notion of it |
| the iterative style | 5 | 5 | no notion of it |
| depth `-1` (until no member changes) | 6 | 3 | a fixpoint, but see the classes below |
| list or record columns in a member | 18 | 8 | no such types |

**Three classes.** These are report 07 §C6's semantics classes, counted.

| class | meaning | of 60 | of 37 | components |
|---|---|---|---|---|
| **A** | qualifies for `mode: "fixpoint"`, no aggregation: positive, sets | 5 | 4 | TC (`transitive_reduction.l`), Ancestor (`recursion.l`), L (`psql_graph_coloring_test.l`), Closure (`sqlite_rec_functor.l`), Path (`typing_palindrome_puzzle_test.l`). Four are non-linear; L is linear and has no fixpoint (its values grow) |
| **B** | qualifies with `Min=`/`Max=` | 7 | 5 | arrival, distance (Min); `duckdb_diamond_abc_test` (Max, 3 members); `psql_recursion_test`, `sqlite_recursion` (Min); `sqlite_flat_recursion_test`, `sqlite_nil_test` (Max, 2 members) |
| **C** | does not qualify: only the faithful rounds give its meaning | 48 | 28 | 39 of them have a fixed depth, no stop and the diamond style; 37 of these have a depth of at most 32 |

**Does the bound matter?** 23 programs have oracle goals and an eligible component. The bound changes their rows as
follows:

| outcome | programs |
|---|---|
| the same rows at convergence (13) | path_explanation_demo, recursion, ticket, trino_reachability, psql_flow, psql_game, psql_recursion, rec_small_cycle, sqlite_reachability, sqlite_rec_functor, sqlite_shortest_path, sqlite_winmove, typing_palindrome_puzzle |
| other rows (2) | `sqlite_recursion` (depth 2 cuts shortest paths short), `sqlite_pagerank` (six rounds of a numeric iteration) |
| no convergence within 5,000 steps (5) | `duckdb_diamond_abc_test`, `psql_win_move_test`, `sqlite_deep_recursion_test`, `sqlite_nil_test`, `ultra_short_cycle_test` (counters and cycles that grow) |
| the iteration fails on its way (3) | `psql_graph_coloring_test` and `sqlite_flat_recursion_test` (INT32 overflow), `rec_cycle_test` (out of memory at 2 GB) |

"The same rows" holds only for the test data. Under incremental updates the data grows, and a derivation deeper than
the bound can appear at any step. Only for class A and B (below) is the fixpoint the meaning by construction. For the others the
number of rounds is part of the program.

## 2. What DbspNet maintains (ran)

| case | accepted | right | note |
|---|---|---|---|
| linear transitive closure; two linear recursive branches | yes | yes | 405/405 and 305/305 steps |
| non-linear (`r ⋈ r`) | yes | **no** | 53/305 steps wrong; Core's `SemiNaiveFixpoint` 47/303; Core's naive `Fixpoint` right (303/303) |
| recursive branch `r ⋈ e1 ⋈ e2`, one table changes | yes | **no** | 197/303; with `e1 ⋈ e2` hoisted into an output view right (303/303) |
| base branch `s ⋈ e2`; base branch reading `e` twice | yes | **no** | 297/303; 72/205 |
| body reads a derived table, another view, a `UNION` view | yes | yes | 205/205 each |
| body reads a non-output view used once | **crash** | – | `KeyNotFoundException` at compile: the view was inlined and has no stream (`PlanToCircuit.cs:447-473, 5063`) |
| mutual recursion as one tagged CTE (`1 - r.tag`); the same in Core | yes | yes | 305/305; 403/403 |
| two mutually recursive CTEs; two mutually recursive views | no | – | "declared RECURSIVE but never references itself" (misleading); "unknown table" |
| `MIN … GROUP BY` in the recursive branch | no | – | `AggregatePlan is not supported inside a recursive CTE body` |
| `NOT EXISTS` against a base table or the recursive relation | no | – | `SemiJoinPlan is not supported …` |
| `SELECT DISTINCT`, `LEFT JOIN` in a branch; `UNION` instead of `UNION ALL` | no | – | DbspNet imposes set semantics itself and wants `UNION ALL`, the opposite of DuckDB |
| input deltas of weight 2 or 3 | yes | yes | such a step recomputes naively; the next weight-1 step of a non-linear rule is wrong again |
| a `RecursiveCtePlan` built as `LogicalPlan` records, used as a view's query | yes | yes | `CteRef.Plan`'s internal setter is not needed; read through `CteScanPlan` it silently compiles only the base case |
| a divergent counter; a chain of 10,001 edges | yes | – | throws at the cap of 10,000 iterations (not settable from SQL), after 3.4 s and 63.7 s; the circuit is then poisoned (`DbspPoisonedException`) |
| NativeAOT (the program path, structural rows) | yes | same verdicts | about 277 trim/AOT warnings in the libraries, most in the typed `Reflection.Emit` path |

**Cost** (read and measured). Every iteration rebuilds the whole relation R (`SetUnion` → `ZSet.Plus` →
`ToBuilder`, `ZSet.cs:266-281`), and the body's join re-hashes the whole input (`NestedScopeBuilder.cs:159-197`). A
step therefore costs O(iterations × (|R| + |I|)), not the cost of the newly derived rows that `skipped.md:133-134`
claims. On reachability over a chain:

| edges in the chain | first step | append one edge | delete the middle edge |
|---|---|---|---|
| 1,000 | 0.41 s | 0.9 ms | 0.10 s |
| 2,000 | 2.13 s | 1.0 ms | 0.91 s |
| 4,000 | 8.59 s | 12.3 ms | 3.74 s |

The first step and the delete both grow quadratically.

**The `LogicalPlan` boundary** (report 07 A1):
- Building plans directly works for recursion (above).
- The frontend split that would make `LogicalPlan` a supported input is still "plan only"
  (`docs/design-sql-frontend-split.md:3`); its phase 4 adds the Values, Sort and Correlate nodes and waits for a
  second consumer.
- The function registry is internal (`ScalarFunctionRegistry.cs:25, 85`).
- Dialect settings are process-global statics.
- A program compiled from plans cannot be recovered (`ProgramRunner.cs:388-393`).
- DbspNet targets `net10.0` only; a `net11.0` consumer builds and runs.

## 3. Beyond recursion: types and aggregates

Over the predicates that the oracle's goals read (the goal and its closure, without the DuckDB library) in the
**163 programs** with oracle goals:

| feature | programs | DbspNet |
|---|---|---|
| a list or record column | 69 | no LIST or STRUCT value; ROW flattened to leaf columns (`skipped.md:732-742`) |
| `x in list` (unnest) | 58 | no unnest of a column |
| `List=`, `Array=`, `Set=` | 15, 16, 3 | no `ARRAY_AGG`/`LIST` (P2, `skipped.md:485-486`) |
| `ArgMin=`, `ArgMax=` and their `…2`/`…3` variants | 14, 8, 9 | no `ARG_MIN`/`ARG_MAX`, one argument per aggregate (P1, `:490-491`) |
| `++=`, `StringAgg` | 2, 2 | none |
| `+=`, `Min=`, `Max=`, `Count=`, `AnyValue` | 26, 9, 14, 3, 3 | yes (`SUM`, `MIN`, `MAX`, `COUNT(DISTINCT)`, `MIN`) |
| negation | 14 | yes, as join plus `Difference` outside recursion |

70 of the 163 programs use no nested type, no unnesting and no `SqlExpr`, and 68 of these use only `+=`, `Min=`,
`Max=`, `Count=`, `Sum=` and `AnyValue`. That is the part of the corpus a non-recursive lowering could take on today's
DbspNet. One more gap: there is no constant relation in `LogicalPlan`, so facts would become input tables filled at
the first step. Whether DbspNet's scalar functions cover the functions Logicanet's rung 7 prints was not checked.

## 4. How Logica's recursion could map onto DBSP

The faithful meaning of a Logica recursion is **rounds**: N applications, Gauss–Seidel within a round, then a final
pass, or until a stop or no change. DBSP's nested circuit computes a **fixpoint**. Three lowerings follow, one per
class:

1. **Class A, the least fixpoint natively.** This is `mode: "fixpoint"` (F1), as DuckDB's `WITH RECURSIVE … UNION`
   is today. The lowering must:
   - write a component of several members as one tagged relation;
   - hoist every join that does not read a member into a program view that is an output;
   - print `UNION ALL` without `DISTINCT`, because DbspNet makes the relation a set itself.

   Even so, **four of the five A components are non-linear and wrong on today's DbspNet**. They need either DbspNet's
   fix (§5, item 1) or Core's naive `Fixpoint`. The naive operator is right but recomputes every step, which is no
   gain over DuckDB.
2. **Class B, `Min=`/`Max=` in the loop.** DuckDB runs it as `USING KEY`. DbspNet has no aggregate inside a nested
   scope, so it cannot be lowered at all. It needs either aggregation inside recursion, specialised to the monotone
   `MIN`/`MAX` lattice, or the generic incremental nested circuit (§5, item 3).
3. **Class C, the faithful rounds.** There are two forms:
   - **Unrolled**: a fixed depth N becomes N copies of the round as ordinary views, plus the final pass. That is the
     reference's vertical style generalised to the diamond. Every copy is a non-recursive view, which DbspNet
     maintains incrementally with aggregates, negation and bags. This works on today's DbspNet wherever the bodies
     need no nested types, at N times the operators and the state.
     - It covers 39 components (37 with N ≤ 32). It does not cover `-1` or `stop:`, whose number of rounds is not
       known.
     - Unrolling to N is result-equal to the loop even where the reference stops early: a round that changes nothing
       changes nothing again.
   - **Rounds as data**: every member gets a round column, `R(i, …)`:
     - member k in round i reads members before it at `i` and the others at `i − 1`;
     - `stop:` and `-1` become a gate on `i`, a negation or a comparison over the round before;
     - the final pass reads the last round.

     The program is then stratified by `i`, and its fixpoint is the faithful iteration. On DBSP this needs the
     **generic incremental nested circuit** with difference and aggregation inside, which DbspNet does not have
     (`NestedScopeBuilder.cs:19-26`, "the next stage"). It would cover every class C component, `-1` and `stop:`
     included. The state is every round's rows. This equivalence is reasoned, not run.

Report 12's encoding (F2, one SELECT with each table a `LIST<STRUCT>` in one row) does not carry over: a whole table
in one value has no useful deltas.

## 5. What would have to change, and where

**In DbspNet.** That work belongs to the DbspNet project, not to this repository (decision of 2026-12-13). Listed
in the order that matters for Logica:
1. **Correctness of the existing operator**, small and independent of Logica. These are silent wrong results for
   DbspNet's own SQL users too, and the probes are ready to hand over.
   - Semi-naive with one delta term per recursive occurrence (Δ ⋈ R ∪ R ⋈ Δ), or a refusal of non-linear rules.
   - Seeds that change one input occurrence at a time (ΔA ⋈ B_old ∪ A_new ⋈ ΔB), for inserts and for DRED.
   - A shape check at compile time that refuses what the operator cannot maintain.
   - The crash on an inlined view.
   - A cap that can be set.
2. **Cost**: incremental state inside the loop (no rebuild of R, no re-hash of the inputs per iteration), so that a
   step costs what it derives.
3. **Expressiveness of recursion**:
   - several recursive relations natively; until then Logicanet's lowering can tag them;
   - `MIN`/`MAX` inside recursion (class B);
   - or, covering B and C at once, DBSP's generic incremental nested circuit with `Difference`, aggregation and
     `Distinct` inside the scope.
4. **Types and aggregates**, independent of recursion and needed by about half the corpus:
   - LIST and STRUCT values, and unnest of a column;
   - `ARG_MIN`/`ARG_MAX`, ordered `ARRAY_AGG`/`LIST`, and aggregates of several arguments.
5. **The input boundary**: `LogicalPlan` as a supported input (the frontend split's phase 4, with a Values node) and
   access to the function registry's typing.

**In Logicanet**, when the user decides to start:
1. A lowering of rung 6's relations to DbspNet's `LogicalPlan`: one `ProgramView` per relation, facts as input
   tables, and an error for what does not map. The oracle is a random sequence of inserts and deletes, and after each
   step DbspNet's integrated output is compared with rung 7's rows on DuckDB. That is the symmetry of the other rungs:
   two lowerings of one plan give one result.
2. Recursion in the three classes of §4:
   - A natively, tagged and hoisted, once DbspNet item 1 is in (four of five A components are non-linear);
   - C unrolled for a fixed depth;
   - B, `-1` and `stop:` an error naming the reason, until DbspNet item 3.
3. Each step's test data must be able to grow past the bound, so that the faithful rounds and a fixpoint are told
   apart.

## Appendix: files

- `probes/dbspnet/probes/`: `Program.cs` (the cases), `Harness.cs` (the mirror of the tables and the step-by-step
  comparison), `Probes.csproj` (references a clone at `../dbsp-net`), `README.md` (how to run; NativeAOT), and
  `results.txt` (the raw output quoted here).
- `probes/dbspnet/classify/`: `Classify.cs` (a part of `FixpointCorpusTests`, to be copied into the test project to
  rerun), `components.tsv`, `programs.tsv` and `failures.txt` (the iterations that overflowed or ran out of memory).
