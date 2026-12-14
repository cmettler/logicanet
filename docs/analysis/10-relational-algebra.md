# 10 — The predicate level, the plan and its loops: towards the relational algebra DAG with a Fixpoint node (rung 6)

Source: `D:\repos\logica` at `dd47d3089332cceaec2168a5497b08e6386d307a`. Paths are relative to that root, line
numbers from that commit. Runs: Python 3.12.12 (`-X utf8 -B`) with duckdb 1.5.2 for the reference's plans; the
DuckDB 2.0.1 CLI (`D:\repos\fabricator-extension\build\release-v2\duckdb.exe -no-agent`) for claims about DuckDB
itself. `logica.py` is not started; the probes import `parser_py.parse`, `compiler.universe` and
`common.concertina_lib`. Nothing was written inside `D:\repos` (`git status` of the reference is unchanged). Probes,
programs and outputs are in `probes/ra/` (`progs/`, `out/`); the oracle is `tools/reference/dump_ra.py`, which writes
`artifacts/reference/ra/` (generated, not committed); §11 lists them. Paths like `out/…` below are relative to
`probes/ra/`.

Legend: **[V: file]** verified by running, the file under `probes/ra/out/` (or the probe) holds the evidence;
**[R]** read from the source only.

Earlier reports are not repeated. The passes that compile one rule are in 09; the recursion decisions are in 02 §3
and `docs/model.md`; Concertina's parts are in 03 §1. This report adds what lies between a compiled rule and a
result: where a predicate is placed, how a plan is built and run, and what a loop computes exactly.

---

## 0. Findings that shape the port

1. **The predicate level is a pure function of the predicate.** Whether a predicate that is read becomes part of
   the reader (injected, rung 5), a CTE, a stored table, an inline subquery or an external table depends only on its
   rules and annotations, never on the reader or on the goal (§2). Over the corpora typed as DuckDB: 3,351
   predicates, 1,031 injectable, 2,377 placed as CTE when read as a table, 974 stored, none inline (`@NoWith` is
   never used) **[V: `out/check_ra.txt`]**. The goal is the one exception: it is never a CTE or a table, also
   when it is `@Ground` (§2.4).
2. **Placement is semantics only for volatile functions.** A CTE read twice in one statement is evaluated once, on
   DuckDB 1.5.2 and on 2.0.1; an injected predicate and an inline subquery are evaluated per occurrence; a CTE is
   evaluated again in every statement that lists it, and in every round of a loop; the final of a diamond member is
   evaluated again by every statement that reads it **[V: `p7_random_cte`, `p8_nowith_twice`, `r11_final_twice`,
   `cte_random.v201.txt`]**. For programs without `Rand`, `UniqueNumber`, `CurrentTimestamp` and the like, placement
   changes cost and text only.
3. **A plan is statements, edges and loops; the loop's exact rule is short.** The members of a loop sit in a FIFO in
   `@Iteration` order. After its *n*-th run a member leaves if *n* ≥ repetitions; else if *n* is a multiple of the
   cadence and the stop is latched or the stop relation, as its last writer left it, is not empty (then the stop is
   latched); else it goes to the back (§4.3). This one rule gives every observed behaviour: the overshoot of the
   members before the stop, a whole extra round with fixpoint detection, an overshoot of a full cadence, both
   halves of the flat style. An executor written from this rule, with the stop read from the table instead of the
   file, ran the reference's plans with the same number of executions of every node and the same rows as
   Concertina on 22 of the 23 corpus programs with loops that run on DuckDB (up to 2,064 executions; the 23rd
   has the same executions and differs in rows as two runs of the reference do) and on 23 loop probes
   **[V: `model_exec.py`, `out/model_exec.corpus.txt`, `out/model_exec.probes.txt`]**.
4. **What a recursion computes follows from rung 3's decisions and rung 5's (clause, phase) queries, with one
   closed form per style** (§5). Diamond: *N* rounds of in-place steps in round order, then one final application:
   *N* + 1 applications. Iterative: *g* − 3 levels once, a two-buffer loop, a stored final: *N* + 1 applications when
   the parity rule chose the ignition, at least *g*. Vertical and horizontal: *N* + 1 levels as CTEs of one
   statement. A chain of 40 edges gives paths up to length 33 by default **[V: `r1_bound`]**.
5. **Annotations of a recursive member attach to different phases per style.** In a diamond `@OrderBy` and
   `@Limit` apply to the final only; in the flat styles and the vertical one every level inherits them, so a
   `@Limit` cuts the state at every level and the result differs (`[7, 6, 0]` against `[100, 7, 6]`)
   **[V: `r12b_iter_limit`, `r12c_diamond_limit`, `r12d_vertical_limit`]**. A user's `@Ground` on a member is
   dropped (diamond), a compile error (iterative), or materialises every level into one table (vertical)
   **[V: `r9_ground_*`]**.
6. **Fixpoint detection is weaker than its name.** It compares the main predicate only: a component stops while
   another member still changes and returns `M = {1}` where the fixpoint is `{1, 2}` **[V: `r4_fix_main_only`]**.
   It never fires when the main relation is empty (`NULL = NULL`), so such a loop runs 10⁹ rounds
   **[V: `r5_fix_empty.cap6.txt`]**. It is bag equality, so a non-distinct recursion over a cycle never converges
   **[V: `r5b_fix_bag.cap8.txt`]**.
7. **New defects** (§8, all verified): rules of one predicate are united by column position, not by name (R11);
   `@Limit(P, 0)` is ignored (R12); the iteration closure runs once, so a loop reached only through another loop's
   stop predicate is left incomplete and Concertina cannot schedule the plan (R10).
8. **The proposed rung 6** (§6): eleven operators, each justified by something the reference prints; relation
   nodes with a placement (`Shared`, `Stored`, `Expanded`, `External`, loop state); and a `Fixpoint` node that
   carries the round as an ordered list of steps over buffers, so that one executor rule (finding 3) runs both
   loop styles. The reference's machinery predicates (`X_portal`, `X_before`, `X_fixpoint`, the stop file) have no
   node: they are `Init`, `Stop = Converged(main)` and the stop relation.
9. **The oracle exists as a prototype** (`dump_ra.py`, §7): 351 programs (327 typed, 4 untyped, 7 type errors, 8
   compile errors, 5 crashes: the split of the earlier dumps), every predicate of a program's own text as a goal:
   2,150 goals, 1,727 plans, 423 errors; 7,104 statements, 4,536 of them tables, 535 loops in plans; 3.2 MiB,
   221 s; byte-identical under two hash seeds on 73 programs. No machinery name is written.
10. **Results oracle for rung 7**: 22 golden files are DuckDB goldens that the reference reproduces byte for byte
    on this machine, 10 of them with loops **[V: `out/golden_check.txt`]**; 98 corpus programs with a `Test` run
    on DuckDB through the reference when forced to DuckDB; 4 of them give different rows on two runs of the
    reference itself (`List`/`StringAgg` order, `ArgMin` ties) **[V: `twice.py`, `out/model_exec.corpus.txt`]**.

---

## 1. Where the predicate level sits

`LogicaProgram.FormattedPredicateSql(name)` (`compiler/universe.py:1114-1176`) compiles a goal. In order:

| # | step | code | what it leaves |
|---|---|---|---|
| 1 | `InitializeExecution` | `1068-1084` | a fresh `Logica` execution (`63-101`): preamble from `Annotations.Preamble()` (`182-222`), `iterations` from `@Iteration` (`313-332`), `workflow_predicates_stack = [name]` |
| 2 | `PredicateSql(name)` | `886-932` | the goal's SELECT; as a side effect everything it reads is placed (step 3) |
| 3 | per table of a rule: `SubqueryTranslator.TranslateTable` | `1480-1498`, called from `RuleStructure.AsSql` (`rule_translate.py:523-540`) | the FROM text; entries in `table_to_defined_table_map`, `table_to_with_sql_map`, `table_to_with_dependencies`, `table_to_export_map`, `dependency_edges`, `data_dependency_edges` |
| 4 | `PerformIterationClosure` | `1090-1112` | every member of an iteration one of whose members was placed is compiled too |
| 5 | `UpdateExecutionWithTyping` | `1086-1088` | `preamble += typing_preamble` (DuckDB counts as "PostgreSQLish", `compiler/dialects.py:519-520`) |
| 6 | `GenerateWithClauses(name)` | `1331-1344` | `WITH a AS (…),\nb AS (…)` in front of the goal's SELECT |
| 7 | `UseFlagsAsParameters` | `1151`, `1164-1174`, `1178-1195` | `${flag}` replaced in the finished text of every statement and of the preamble |

The product is `program.execution`. `concertina_lib.BuildConcertina` (`common/concertina_lib.py:566-633`) turns one or
more executions into the plan: nodes, `requires`, iterations, final predicates (§4).

`PredicateSql` is the predicate-level function. It is called for the goal (`1127`), for a CTE (`1453`, and once
more per other statement that reads it, `1460`), for a stored table (`1394`), for an inline subquery (`1491`), and
through `TranslateTable` for the closure (`1107`). Per call (`886-932`):

- `CheckOrderByClause` (`861-884`): with a signature, the `@OrderBy` columns must exist (09's C11 lives here).
- One rule: `SingleRuleSql(rule, must_not_be_nil=True) + OrderByClause + LimitClause` (`891-900`).
- Several rules: a `distinct` rule is an error (`904-910`; after the parser's multi-body rewrite it does not
  arise); rules whose SQL starts with `/* nil */` are left out (`913-915`); none left is an error (`916-919`); else
  `SELECT * FROM (r1 UNION ALL r2 …) AS UNUSED_TABLE_NAME <order by> <limit>` (`921-926`).
- No rules: "No rules are defining P, but compilation was requested." (`927-932`).

So a predicate is: the bag union of its rules, in program order, then an optional ORDER BY and LIMIT.
`UNUSED_TABLE_NAME` is only the alias SQL requires for the derived table.

---

## 2. Placement of a predicate that is read

### 2.1 The decision

A rule reads predicates as tables (`RuleStructure.tables`). For each, in this order:

| # | test | code | the predicate is | notes |
|---|---|---|---|---|
| 0 | exactly one rule, not `distinct`, and `OkInjection`: none of `@OrderBy`, `@Limit`, `@Ground`, `@NoInject`, `@With` | `1209-1211`, `260-267` | **injected** into the reader (rung 5; 09 §5) | happens before SQL is printed; `@NoWith` does not block it **[R]** |
| 1 | the name is in `table_aliases` | `1482-1483` | the alias text | an API parameter; the command line never sets it |
| 2 | it has `@Ground` | `1484-1487`, `1377-1443` | a **stored table** (§2.3); without rules, a table that exists already | adds an edge table → current statement |
| 3 | it has rules and `With()` is true: `@With`, or neither `@NoWith` nor `@Ground` | `1488-1490`, `428-444`, `1445-1471` | a **CTE** (§2.2) | the default |
| 4 | it has rules and `@NoWith` | `1491-1492` | an **inline subquery** `(sql)`, compiled anew at every reference | |
| 5 | it has no rules | `1495-1498` | an **external table**: its name as written; `` `(sql)` `` loses the backquotes (`1474-1478`) | adds a data edge; a `data` node of the plan |

`@With` and `@NoWith` together are an error (`435-438`). **[V: `p1_place.Test.txt`: one program with every row of
the table; `One` (one rule) is injected, `Two` (two rules), `D` (distinct), `Agg`, `W` (`@With`), `NI`
(`@NoInject`) and `OL` (`@OrderBy`, `@Limit`) are CTEs, `NW` is inline, `G` and `GN` are tables, `Ext` is
external]**

Facts are rules: `Base(1, "a"); Base(2, "b");` is a predicate with two rules, so a CTE that is a UNION ALL of two
FROM-less SELECTs **[V: `p1_place.Test.txt`]**.

Tables inside an aggregation or negation subquery go through the same function with the subquery's outer
vocabulary (`rule_translate.py:525-528`); their CTEs join the enclosing statement's WITH list.

### 2.2 CTEs: named once, listed per statement, evaluated per statement

`TranslateWithedTable` (`1445-1471`):

- The first reference in an execution allocates the CTE's name and compiles its body once
  (`table_to_with_sql_map`, `1448-1454`). The text is reused by every statement.
- The CTE is appended to the WITH list of the statement on top of the workflow stack, *after* its body was
  compiled, so dependencies come first (`1464-1470`). A statement is the goal or a stored table; a CTE never
  pushes the stack, so the CTEs of CTEs land in the same list.
- When another statement reads a CTE that exists, its body is compiled again and thrown away, only to register
  the stored tables it needs and its own CTEs under the new statement (`1455-1462`).

So every statement carries its own copy of every CTE it reaches without crossing a stored table
**[V: `p2_shared_cte.Test.txt`: `Base` and `Shared` are in the WITH lists of `G1`, `G2` and `Test`, `Mid` in those
of `G1` and `G2`]**. DuckDB evaluates a CTE that is read twice in one statement once: with `r == Rand()` in a
CTE two reads of the same row agree, an injected predicate and a `@NoWith` subquery disagree
**[V: `p7_random_cte.Test.txt`, `p8_nowith_twice.Test.txt` on 1.5.2; `cte_random.v201.txt` on 2.0.1, also for
`nextval`; `AS NOT MATERIALIZED` and a subquery written twice are evaluated twice]**.

### 2.3 Stored tables (`@Ground`)

`TranslateTableAttachedToFile` (`1377-1443`), once per execution and predicate (`1384-1385`):

- table name: `@Ground(P, "name")`, or the table of `Q` for `@Ground(P, Q)`, else `<dataset>.P`
  (`397-418`); `<dataset>` is `@Dataset`, default `logica_home` (`351-360`);
- statement: `CREATE OR REPLACE TABLE <name> AS [WITH …] <sql>;` and, with `copy_to_file`,
  `COPY <name> TO '<file>';` in the same node (`1410-1433`); `overwrite: false` gives `CREATE TABLE`
  **[V: `u3_dataset_external.Test.txt`: `CREATE TABLE main.Once AS`]**;
- the body is compiled with the table on the workflow stack (`1393`), so its CTEs are its own;
- an edge (table → the statement that reads it) (`1380-1383`); the plan orders by these edges only.

`@Ground(P, Q)` makes `P` write `Q`'s table: `A` creates `logica_home.A`, `B` replaces it from itself, readers of
`B` read `logica_home.A` **[V: `p9_ground_share.Test.txt`]**. This is the mechanism of every loop (§5).

A `@Ground` without rules names a table of the database; it becomes a `data` node, with no edge to whoever
writes that table **[V: `u3_dataset_external.Test.txt`: `Ext` is `data`, requires nothing]**.

### 2.4 The goal

The goal is compiled by `PredicateSql` directly, so it is never a CTE and never a table. A goal with `@Ground`
is a plain SELECT; its table is not created and its `copy_to_file` is not executed **[V: `p3_ground_goal.G.txt`]**.
With several goals, a goal that another goal needs as a table appears twice: as the table `⤓G` and as the final
`G`, computed twice (`concertina_lib.py:613-618`) **[V: `p3_ground_goal.G,Other.txt`]**.

### 2.5 The iteration closure

`PerformIterationClosure` (`1090-1112`): for each iteration of the program, if any predicate placed so far is one
of its members, every member is passed to `TranslateTable` with no edge. This is why a stop predicate runs
although the goal does not read it. In a plan these members and what only they read are not required by the goal
(the dump's `closure` list; 208 of 1,727 corpus plans have one) **[V: `out/check_ra.txt`]**.

It is one pass over a list taken before the pass (`1095-1096`). A loop that is first reached by a member compiled
in this pass is not closed (R10, §8).

---

## 3. What each construct contributes

"Volatile" means: only programs that call a non-deterministic function see a difference.

| construct | what it does | changes results? |
|---|---|---|
| injection (one plain rule) | the callee's tables, unnestings and constraints join the reader | no; volatile: evaluated per occurrence **[V: `p7`]**. A function-like predicate exists only injected (09 §0.3) |
| CTE (default) | once per statement that reaches it | no; volatile: shared inside a statement, recomputed per statement and per loop round **[V: `p7`, `r11`]** |
| `@With` | forces a CTE where the predicate would be injected | volatile only |
| `@NoWith` | inline subquery per reference | volatile only **[V: `p8`]**; cost |
| `@NoInject` | blocks injection, so a CTE | volatile only; a function-like predicate then fails to compile **[R]** |
| several rules | `UNION ALL`, bag semantics, **columns by position** | yes; R11 **[V: `u1_union_names`]** |
| a rule that reads `nil` | left out of the union | no rows either way; the errors of 09 §9 |
| `distinct`, head aggregation | GROUP BY the non-aggregated columns; no key: one row, also over nothing | yes |
| multi-body aggregation | the helper `P_MultBodyAggAux` (a CTE, UNION ALL) and one aggregating rule over it **[V: `p5_multibody`]** | it is the meaning; the helper as a CTE is text |
| `@OrderBy` | ` ORDER BY c1, c2 desc` after the predicate's SQL, wherever it is compiled | on the goal: the order of the result. Elsewhere only together with `@Limit` |
| `@Limit(P, n)` | ` LIMIT n`; `n = 0` prints nothing (R12) | yes: top *n* with `@OrderBy` **[V: `p6_orderlimit`]**, any *n* rows without |
| `@Ground(P)` | a statement, a table that stays in the database, evaluation once per plan | side effect; volatile; not for the goal (§2.4) |
| `@Ground(P, "t")`, `(P, Q)`, `overwrite:`, `copy_to_file:` | the table's name; `CREATE TABLE`; `COPY` after it | side effects; a shared table makes order matter (R15) |
| `@Ground` without rules | reads an existing table under that name | yes: which table |
| `@Dataset` | the schema of default table names | where the side effect lands |
| flags | `${name}` replaced in finished SQL: in string literals, table names, the preamble; `FlagValue("name")` is a literal | yes; R16 **[V: `p4_flags.Test.b.txt`]** |
| preamble | `create schema`, the empty record type, `create sequence`, `set threads`, `LOAD`, `ATTACH`, then one `drop type … cascade; create type …` per record type (08) | needed to run; no rows |
| library | ordinary predicates appended to the program; nearly all are injected | as any predicate |

A back-quoted table name is printed with its backquotes, which DuckDB rejects
**[V: `p4_flags.Test.b.txt`: `Parser Error: syntax error at or near "`"`]** (R18).

---

## 4. The plan and how it runs

### 4.1 Nodes and edges

`BuildConcertina` (`concertina_lib.py:566-633`) over the executions of all goals:

| node type | from | action |
|---|---|---|
| `data` | sources of data edges, and sources of table edges that have no SQL (a `@Ground` without rules) (`574-587`) | none |
| `intermediate` | every stored table reached (`588-599`) | its statement(s), one `sql_runner` call |
| `final` | each goal | its SELECT; the rows are fetched |

`requires` of a node is the set of sources of its edges (`570-572`, `592`). Preambles of all executions are a set
and are all run first (`632`, `662-664`). The run path is `run_in_terminal.Run` (`tools/run_in_terminal.py:133-177`):
`FormattedPredicateSql`, then `ExecuteLogicaProgram` (`concertina_lib.py:636-641`), one `connection.sql` per node
execution (`run_in_terminal.py:114-121`). `logica_lib.RunPredicate` (`common/logica_lib.py:137-152`) instead sends
one script; it is wrong for loops (03 §1.1) and is the path of the golden tests without `use_concertina`
(`common/logica_test.py:166-172`).

### 4.2 Order

`UnderstandIterations` (`145-198`) widens the requirements of loop members: each member requires what any member
of its half requires from outside the half (`186-198`). A diamond is one half; otherwise the list is cut in the
middle (`171-180`).

`SortActions` (`86-143`) fixes the order of first execution:

1. candidates ("atamans") are the nodes outside loops and the *first listed* member of each loop (`93-101`);
2. repeatedly: walk the remaining candidates in name order, appending each whose requirements are complete; when
   the appended one starts a loop, append all other members of that loop in `@Iteration` order, whatever they
   require, and start a new walk (`107-136`);
3. if a walk appends nothing: `AssertionError: Could not schedule` (`138-142`).

So a loop is one block, placed when the first half's outside requirements are complete. Any order that respects
the edges and keeps loops as blocks gives the same rows; the model executor uses a different tie-break and agrees
on every program (finding 3). The one case where the tie-break is observable is two statements that write one
table and do not depend on each other (R15).

### 4.3 A loop, exactly

`Run` (`333-336`) executes the head of the queue. For a loop member, after its run
(`UpdateStateForIterativeAction`, `256-273`; `ActionIterationWantsToStopBySignal`, `238-254`):

```
count[m] += 1
if count[m] >= repetitions:            m is complete
elif stop_signal and count[m] % cadence == 0 and
     (the signal is latched or the stop file exists and is not empty):
                                        latch the signal; m is complete
else:                                   put m back, after the run of members of this loop at the queue's head
```

The queue holds the loop's members contiguously, so "put back" is "append to the loop's FIFO". The file is what
the last execution of a stop writer left: the writer's statement ends in `COPY <its table> TO '<file>'`, and DuckDB
writes an empty file for an empty table (03 §1.5). The latch (`wrench_in_gears`, `207-210`, `245-253`) is per
file. Equivalent statement without the file, which is what `model_exec.py` runs:

> A member leaves the loop after its *n*-th run if *n* ≥ `repetitions`, or if *n* is a multiple of `cadence` and
> the stop is latched or the stop relation, as its last writer left it, is not empty (which latches the stop).
> Otherwise it runs again after the members that are still in the loop.

Consequences, with *k* the first round in which a stop writer leaves the stop relation non-empty:

| case | runs | verified |
|---|---|---|
| no stop | every member `max(repetitions, 1)` | `r1_bound` (32), `r6_iter1` (repetitions −1: once) |
| stop, cadence 1, *k* < repetitions | members before the stop writer in the round: *k* + 1; the writer and the members after it: *k* | `r3b_stop_orders` (7, 6, 6, 6); `duckdb_diamond_stop_order_test` (10, 9, 9) |
| fixpoint detection (the writer is last) | `Before` and every step *k* + 1, `Converged` *k* | `duckdb_diamond_fixpoint_test` (13, 13, 12) |
| stop at *k* = repetitions | all `repetitions`: no overshoot | [R] |
| cadence *c* > 1 | the stop is looked at only in rounds *j* ≡ 0 (mod *c*). A member before the writer sees the relation of round *j* − 1; the writer and the members after it see round *j*. If the relation was non-empty in round *j* − 1: every member runs *j* times. If it becomes non-empty in round *j* itself: the writer and later members run *j*, earlier members *j* + *c* | `r3_cadence_4` (6, 6, 6), `r3_cadence_5` (9, 6, 6), `r3_cadence_6`, `_7` (9, 9, 9) |
| two stop writers (flat style: both halves) | the same rule; the first writer that leaves a row decides who has run once more | `r6b_iter_stop_9` (upper half fires: 5, 5, 4, 4 / 4, 4, 4, 4), `r6b_iter_stop_10` (lower half fires: 5, 5, 5, 5 / 5, 5, 4, 4) |

The overshoot is the quirk the decisions already keep (`CLAUDE.md`, 2026-12-13); the cadence and two-writer rows
are the same mechanism.

A loop whose iteration has a Python `plan` (neural, socratic) is handed to that object (`281-283`, `294-331`);
out of scope.

### 4.4 Truncation

`repetitions` is a hard bound per member: a diamond stops after *N* rounds whatever the data (default 32); `∞` is
10⁹ (`functors.py:823-824`), for the flat style 499,999,999 rounds of two applications. Nothing reports that the
bound was hit **[V: `r1_bound`: 792 of the 820 pairs of a 40-edge chain, longest path 33]**.

---

## 5. What each recursion style computes

Notation: rung 3 gives, per component, `Style`, `Order` (the visible members: round order for a diamond, sorted
otherwise), `Depth` *N*, `Stop`, `StopCadence`, `Fixpoint`, `Ignition` *g*, `Repetitions`. Rung 5 gives, per clause
and phase, a query whose member atoms are `State(a)`, `Final(a)`, `Level(a, i)` or nil. *F*ₘ(phase) is the bag
union of the non-nil queries of member *m*'s clauses in that phase (for a multi-body aggregation: the aggregating
query over `Helper(h, phase)`, itself the union of the helper's clauses in that phase).

### 5.1 Diamond (the default on DuckDB)

Generated by `GetDiamondRecursionFunctor` (`compiler/dialect_libraries/recursion_library.py:150-282`).

| part | what | reference |
|---|---|---|
| state | one table per member, `State(m)` | `logica_home.m_portal`: `m_portal` and `m_diamond` are grounded onto it (`210-217`) |
| init | `State(m)` := no rows, with *m*'s columns typed by the final signature | the rule `m_portal(f: TypeRepr("m", "f"), …) :- 1 = 0` (`129-147`, `218-222`); compiled only for members whose state a compiled step reads **[V: `duckdb_diamond_stop_order_test.Test.txt`: no `Stop_portal`]** |
| round | for *m* in `Order`: `State(m)` := *F*ₘ(Step), reading every `State(a)` as it is at that moment | `m_diamond := m_ROne(a_RZero: a_portal, …)` (`223-226`); `CREATE OR REPLACE TABLE logica_home.m_portal AS …` |
| loop | the round's steps under §4.3 with `repetitions = N`, the stop writer `Step(Stop)`, the cadence | `@Iteration(main_diamond_iter, predicates: […], repetitions: N, mode: "diamond", stop_signal:, stop_cadence:)` (`269-281`) |
| fixpoint detection (`Fixpoint`: unbounded, no stop, not neural or socratic) | round = `Before(main)`, the steps, `Converged(main)`. `Before` copies `State(main)`; `Converged` has a row iff the sorted list of the rows of `Before(main)` equals that of `State(main)`; it is the stop writer | `198-200`, `258-267`: `main_before(..r) :- main_portal(..r)`, `main_fixpoint() :- Array{r -> r :- main_before(..r)} == Array{r -> r :- main_diamond(..r)}` |
| after the loop | `Final(m)` := *F*ₘ(Final): reads `Final(a)` for *a* before *m* in `Order`, `State(a)` for *a* = *m* and later | `m := m_ROne(a_RZero: a | a_diamond)` (`232-253`) |
| what the rest reads | `Final(m)`, an ordinary predicate: injected, a CTE, or as its annotations say; evaluated by each statement that reads it | **[V: `r11_final_twice`: two tables that read `N` see different `Rand()` values]** |

Counts. Without a stop every step runs *N* times and the final applies the rules once more: *N* + 1 applications
in Gauss–Seidel order **[V: `r1b_depth3`: depth 3, paths up to 4; `r2_gs`: ring `A → B → C` with depth 5 gives
(15, 16, 17), which is 5 rounds of three increments plus a final pass of three; `r14_bag_3`, `_4`: a bag
recursion returns 8 and 10 rows, so the bound is part of the result]**. With a stop: §4.3. Finals that nothing
reads are not computed (09 §11.2).

User annotations of a member stay on `m` and so on the final only: `@OrderBy(N, "col0 desc"); @Limit(N, 3)` gives
`ORDER BY … LIMIT 3` on the final and nothing on the step **[V: `r12_goal_member.N.txt`]**. A user's `@Ground` on
a member is removed (`functors.py:551-556`; R7).

Two components: the loop of the one that is read runs first; the reading step lists the other's final as a CTE
and evaluates it in every round **[V: `r10_two_components`: `[TC_diamond] x4, [Reach_diamond] x3`]**.

### 5.2 Iterative (`mode: "iterative"`)

Generated by `GetFlatIterativeRecursionFunctor` (`285-365`); *g* = `Ignition` = members + 3, plus one when that
has *N*'s parity, or `ignition:` (`functors.py:680-682`, `703`).

| part | what | reference |
|---|---|---|
| levels 0 … *g* − 4 | `Level(m, i)` := *F*ₘ(Level *i*), reading `Level(a, i − 1)`; level 0 reads nil. Each a stored table, computed once, only if something needs it | `m_ifr<i> := m_ROne(a_RZero: a_ifr<i-1>)`, `@Ground(m_ifr<i>)` (`327-347`) |
| buffers | per member two tables: **A** = the table of level *g* − 4, **B** = the table of level *g* − 3 | `@Ground(m_ifr<g-2>, m_ifr<g-4>)` (`346-347`): level *g* − 2 writes the table of level *g* − 4 |
| round | upper half: for *m* sorted, B(*m*) := *F*ₘ(Level *g* − 3) reading A; lower half: for *m* sorted, A(*m*) := *F*ₘ(Level *g* − 2) reading B. Jacobi inside a half | `predicates: [m_ifr<g-3> …, m_ifr<g-2> …]` (`349-357`) |
| loop | §4.3 with `repetitions = (N + 1 − g) // 2 + 1`; stop writers are both levels of `Stop` | `361`; `copy_to_file` on every level of the stop (`338-347`) |
| after the loop | `Final(m)` := *F*ₘ(Final) reading A; a stored table `m` | `m := m_ifr<g-1>()` (`352`), which inherits `@Ground` (09 §11.1) |
| what the rest reads | the table `Final(m)`, computed once | |

Counts. Applications of a member's rules: (*g* − 3) + 2 · max(`repetitions`, 1) + 1. When the default rule chose
*g* this is *N* + 1; with `ignition:` of *N*'s parity one less; for *N* < *g* − 1 it is *g*
**[V: `r6_iter` (N = 12: 13 applications, Even up to 12), `r6_iter13` (g = 6), `r6_iter_ign6` (12 applications,
Even up to 10), `r6_iter1` (N = 1: repetitions −1, six applications, Even up to 4)]** (R17).

Only what is needed is computed: `duckdb_stop_test` has no `S_ifr0`, `S_ifr1`
**[V: `duckdb_stop_test.Test.txt`]**. The final reads buffer A, so the overshoot of an upper-half member is not seen by the final;
that of a lower-half member is **[V: `r6b_iter_stop_9`: (12, 11, 11); `r6b_iter_stop_10`: (14, 13, 13)]**.

User annotations of a member are renamed onto the template (`functors.py:485-488`), and every copy inherits
`@Limit`, `@OrderBy`, `@Ground`, `@NoInject`, `@Iteration` (`functors.py:356-377`). So `@Limit` cuts every level
**[V: `r12b_iter_limit`: `[7, 6, 0]`; the diamond gives `[100, 7, 6]`]**, and a user's `@Ground` collides with the
generated one: "@Ground annotates N_ifr0 more than once" **[V: `r9_ground_iter.Test.txt`]**.

### 5.3 Vertical and horizontal (`mode: null` on DuckDB)

No loop, no stored table: levels are CTEs of the statement that reads the recursion (unless the user grounds).

| style | levels | final | reference |
|---|---|---|---|
| vertical (the representative *p* is on every cycle) | `Level(p, i)`, *i* = 0 … *N* − 1, each reading `Level(p, i − 1)`; the other members are not levelled: their rules are copied per level and placed like any predicate (injected or CTE) | `Final(p)` is level *N*; `Final(c)` of another member reads `Final(p)` | `GetRecursionFunctor` (`19-34`), `GetRenamingFunctor` (`36-62`), `functors.py:588-636` |
| horizontal | `Level(m, i)` for every member, reading `Level(a, i − 1)` (Jacobi) | `Final(m)` is level *N* | `GetFlatRecursionFunctor` (`64-101`) |

*N* + 1 applications in both **[V: `r7_vertical`: depth 5, paths up to 6, one statement; `r7b_vertical_mutual`;
`r8_horizontal`: seven levels, values alternate between `A` and `B` as Jacobi does]**. Annotations are inherited
by every level as in §5.2 **[V: `r12d_vertical_limit`: `[7, 6, 0]`; `r9_ground_vertical`: nine statements, each
`CREATE OR REPLACE TABLE logica_home.my_n AS … FROM logica_home.my_n`]**.

Neither style occurs when the corpora are typed as DuckDB (the default mode is diamond); the probes are the
evidence.

### 5.4 Summary

| | diamond | iterative | vertical | horizontal |
|---|---|---|---|---|
| state | 1 table per member, in place | 2 tables per member, ping-pong | CTE per level | CTE per level and member |
| order within a round | `Order`, each step sees earlier ones (Gauss–Seidel) | by name; a half sees the other half's last output (Jacobi) | – | Jacobi |
| applications without stop | *N* + 1 | *N* + 1 (R17) | *N* + 1 | *N* + 1 |
| stop, cadence | yes | stop yes; cadence is not passed (`recursion_library.py:285-286`) | no | no |
| fixpoint detection | yes | no | no | no |
| final | ordinary predicate, per reading statement | stored table, once | CTE | CTE |
| `@OrderBy`, `@Limit` of a member | final | every level and final | every level and final | every level and final |
| user `@Ground` of a member | dropped | compile error | every level, one table | every level |

---

## 6. Design for rung 6

### 6.1 Shape

Rung 6 is a function from rung 5 (queries per clause and phase) and rung 3 (annotations, recursion decisions) to
a DAG of **relation nodes**. A relation node is what a `RelationRef` of rung 5 resolves to; its body is a tree of
operators whose leaves read other relation nodes. Like rung 5 it is built on demand and memoised per relation;
a **plan** for a set of goals is the part of the DAG they reach. Nothing in it is a name the reference generates.

```csharp
namespace Logicanet.Compiler.Algebra;

/// <summary>How often a relation is evaluated (§2): the reference's CTE / @Ground / @NoWith decision.</summary>
public enum Placement
{
    Shared,     // a CTE: once per statement that reaches it (the default)
    Stored,     // @Ground: once per plan, into a table that stays
    Expanded,   // @NoWith: once per reference
    External,   // no rules: a table of the database
    Goal,       // the requested predicate: its rows are the result; never Shared or Stored (§2.4)
    LoopState,  // owned by a Fixpoint: State(m), Level(m, i) inside the loop
}

public sealed record Column(FieldKey Name, LogicaType? Type);

public sealed class RelationNode
{
    public RelationRef Ref { get; }                  // rung 5's key
    public ImmutableArray<Column> Columns { get; }   // the first rule's select order (the portal's rule uses it too)
    public Operator Body { get; }
    public Placement Placement { get; }
    public StoredTable? Table { get; }               // Stored: name, Overwrite, CopyTo
    public Fixpoint? Owner { get; }                  // a Final, State or Level of a recursion
}

public sealed record StoredTable(string Name, bool Overwrite, string? CopyTo);
```

### 6.2 Operators

Each operator is justified by something `RuleStructure.AsSql` or `PredicateSql` prints.

| operator | meaning | the reference |
|---|---|---|
| `Unit` | one row, no columns | a rule without tables: SELECT without FROM, or `(SELECT 'singleton' as s) as unused_singleton` (`rule_translate.py:519-521`, `549-550`); every fact |
| `Empty(columns)` | no rows, typed | the portal's rule `… :- 1 = 0` |
| `Read(node)` | the rows of another relation node | a FROM item: CTE name, table name, `(subquery)`, external name (§2.1) |
| `Join(inputs)` | the product of its inputs, in FROM order | the comma list of `tables` (`523-540`, `551`) |
| `Unnest(input, list)` | per input row one row per element of `list`, which may use the row's columns | `(select unnest(l) as unnested_pod) as x` after the tables, in dependency order (`SortUnnestings`, `265-…`; `541-548`) |
| `Filter(input, conjuncts)` | WHERE, the conjuncts in order | `constraints` (`555-564`); `~` type hints are not printed (`558-560`) |
| `Project(input, columns)` | the select list of a rule that is not `distinct` | `select` (`508-517`) |
| `Aggregate(input, keys, aggregates)` | a `distinct` rule: group by the non-aggregated select columns, in select order; no keys: exactly one row | `GROUP BY` by expression (`565-583`); 09 §8 |
| `UnionAll(inputs)` | bag union of a predicate's rules that are not nil | `… UNION ALL …` (`universe.py:921-926`) |
| `OrderLimit(input, order, limit)` | `@OrderBy`, `@Limit` | `OrderByClause`, `LimitClause` (`446-466`) |
| `Fixpoint` | §6.5 | the unfolding, `@Iteration`, Concertina's loop |

Scalars are rung 5's `QueryTerm`s with columns re-based on the operator's input, plus one node:

| scalar | meaning | the reference |
|---|---|---|
| `SubqueryValue(operator, isNegation)` | a correlated scalar subquery: an aggregate over the rows that match the outer row | a combine: `(SELECT agg(…) FROM … WHERE …)`; negation is `(…) IS NULL` (02 §4) |

Compared with synthesis §3 and 02 §8:

- **`Values`, `Map`, `FlatMap`**: `Project` and `Unnest` are the same things under the names of what is printed.
  `Values` is `UnionAll` of `Project(Unit)`; a backend may print it as `VALUES`, the algebra does not need it.
- **`Distinct`** is `Aggregate` without aggregates; one node.
- **`SemiJoin`**: nothing in the reference is a semi join. A positive atom is a join and keeps multiplicities.
  Not in the set.
- **`AntiJoin`**: not a node of the faithful DAG either. Negation stays the scalar the reference prints, with
  `IsNegation` kept from the core program. A lowering may turn a negation that is a whole WHERE conjunct into an
  anti join: on a sample with NULL keys and duplicate rows the reference's form, `NOT EXISTS` and `ANTI JOIN` give
  the same bag on DuckDB 2.0.1 **[V: `antijoin.v201.txt`]**. Inside an expression it must stay a scalar.
- **`Window`**: the reference has six analytic functions (`CumulativeSum`, `WindowMax`, …,
  `expr_translate.py:104-123`) written as the aggregate `Aggr=` of a `distinct` rule; they print `… OVER (…)` in
  the select list. The one corpus program is a BigQuery test and is a type error as DuckDB
  **[V: `analytic.DataWindowedSum.txt`]**. They can stay scalar
  functions of an `Aggregate` column until someone needs them; no node now.
- **`TopK`**: `OrderLimit` with both parts.
- **`Materialize`**, **shared nodes**: the `Placement` of a relation node, not operators.
- **Equi-join keys** are not extracted: the reference prints a product and a WHERE, and DuckDB finds the keys.
  DbspNet's lowering can extract them from `Filter(Join(…))` (07).

The decoration of a combine (`MagicalEntangle(e, v)` over `v in [0]`) is the identity on the aggregate's value
**[V: `antijoin.v201.txt`, last query]**. Rung 5 keeps it because it is the reference's structure; rung 6 keeps it
as an `Unnest` of `[0]` and a call, and marks the subquery, so that rung 7 may print or drop it.

### 6.3 A conjunctive query to operators

For a `ConjunctiveQuery q` (rung 5), in this order:

```
from    = q.Tables is empty ? Unit : Join(Read(node(t.Relation)) for t in q.Tables)
unnest  = fold over q.Unnestings in dependency order: Unnest(previous, list)
where   = q.Constraints (without ~ hints) is empty ? unnest : Filter(unnest, constraints)
rule    = q.Distinct ? Aggregate(where, keys: the columns with !IsAggregated, aggregates: the others)
                     : Project(where, q.Select)
```

- `node(ref)` is the relation node of §6.4; a nil rule has no operator.
- Unnestings that do not use each other commute; the reference's order among them follows its `x_N` names and is
  text (09 finding 2). An unnesting whose list uses another's element must come after it; a cycle is the error
  rung 5 already reports.
- A subquery term is lowered the same way with the enclosing query as scope; its `QueryColumn(up ≥ 1, …)` become
  references to the outer operator's columns.
- `Aggregate` with no keys yields one row over no input; with keys, none **[V: `union_by_name.v201.txt`]**. The
  reference relies on it (`Test(n? += 1) distinct :- P(x)` over an empty `P` is one row).

Conservation test (as rung 2's lowering and raising): from the operator tree of a rule the canonical structure
of rung 5 can be read back; `Raise(Lower(q)) = q` on every query of the corpora.

### 6.4 The predicate-level node

For a predicate `p` in a phase (`Rule`; `Final`, `Step`, `Level i` for a member; a helper per phase):

```
body(p, phase)  = rules = the non-nil Lower(q) of p's clauses in that phase, in program order
                  one rule: it;  several: UnionAll(rules)
                  then OrderLimit if p has @OrderBy or @Limit in that phase (§5: per style)
placement(p)    = Stored if @Ground (and p has rules);  External if no rules;
                  Expanded if @NoWith;  else Shared            (§2.1; a goal: Goal)
errors          = no rules; one rule and it is nil; all rules nil; several distinct rules   (PredicateSql)
```

`UnionAll` matches columns **by name** (R11 fixed); differing column sets are a compile error. `@Limit(p, 0)`
is a limit of 0 (R12 fixed).

A **statement** of rung 7b is a `Stored` node or a goal together with the `Shared` nodes it reaches without
crossing a `Stored` node; `requires` are the `Stored` nodes and loops it reads. That is exactly the reference's
plan (§2.2, §4.1) and what the oracle compares (§7).

### 6.5 The Fixpoint node

One per recursive component that the plan reaches (a functor copy of a component is its own component,
`docs/model.md`). It is a relation-producing node with several outputs: `Final(m)` per member.

```csharp
public sealed record Fixpoint(
    RecursiveComponent Component,                  // rung 3: style, order, depth, stop, cadence, ignition, ...
    ImmutableArray<FixpointMember> Members,        // the visible members; diamond: round order, flat: by name
    ImmutableArray<RelationNode> Imports,          // relation nodes outside the component that its bodies read
    ImmutableArray<LoopStep> Prelude,              // executed once, in order: the levels 0 .. g-4 that are needed
    ImmutableArray<LoopStep> Round,                // one round, in the reference's order (§5.1, §5.2)
    long Repetitions,                              // a step leaves after this many runs (at least one)
    StopCondition Stop,                            // None | NonEmpty(member) | Converged(main)
    int StopCadence,                               // 1: looked at after every run
    FixpointSemantics Semantics);                  // Reference | LeastFixpoint (opt-in, §6.6)

public sealed record FixpointMember(
    string Name,
    ImmutableArray<Column> Columns,                // the initial state is Empty(Columns)
    RelationNode Final,                            // what the rest of the program reads
    OrderLimit? OrderLimit,                        // the user's @OrderBy/@Limit
    bool OrderLimitOnEveryLevel);                  // false: diamond (final only); true: the other styles

/// <summary>A buffer of a member: the table a step replaces and other steps read.</summary>
public readonly record struct Buffer(string Member, int Slot);   // diamond: slot 0; iterative: 0 = A, 1 = B; level i

public sealed record LoopStep(
    string Member, StepKind Kind,                  // Step | Level | Snapshot (X_before) | Compare (X_fixpoint)
    Operator Body,                                 // union of the member's (clause, phase) queries; reads Buffers and Imports
    Buffer Writes,
    bool WritesStop);                              // its output is the stop relation
```

How rung 3's decisions and rung 5's queries fill it:

| field | diamond | iterative |
|---|---|---|
| `Members` | `Order` | `Order` (sorted) |
| `Prelude` | empty | `Level(m, i)` for *i* ≤ *g* − 4, those the loop or a final needs; writes buffer level *i* |
| `Round` | `Step(m)` for *m* in `Order`: body *F*ₘ(Step) with `State(a)` ↦ `Buffer(a, 0)`, writes `Buffer(m, 0)`; with `Fixpoint`: a `Snapshot` of main first and a `Compare` last | `Level(m, g − 3)` for *m* sorted: reads A, writes B; then `Level(m, g − 2)`: reads B, writes A |
| `Repetitions` | `Depth` | `Repetitions` (`(N + 1 − g) // 2 + 1`) |
| `Stop` | `NonEmpty(Stop)`: the writer is `Step(Stop)`; or `Converged(main)` | `NonEmpty(Stop)`: both levels of `Stop` write it |
| `StopCadence` | `StopCadence ?? 1` | 1 |
| `Final(m)` | *F*ₘ(Final): `Final(a)` for earlier *a* (possibly injected, rung 5), buffer 0 for the rest; placed by §6.4 | *F*ₘ(Final) reading A; `Stored` |
| `Imports` | every relation node outside the component that a step, level or final reads | the same |

For the vertical and horizontal styles there is no loop: `Prelude` is the chain of levels, `Round` is empty,
levels are `Shared` nodes, and the final reads the last level. A vertical component's other members need rung 5
to compile their clauses per level of the representative (`docs/queries.md`, known gaps).

**Semantics in `Reference` mode**, the contract every lowering of rung 7 must keep (conservation, synthesis §3):

```
for m in Members: every buffer of m := Empty(m.Columns)
for s in Prelude: s.Writes := eval(s.Body)
fifo := Round;  count := 0 per step;  latched := false;  stopNotEmpty := false
while fifo is not empty:
    s := fifo.pop_front();  s.Writes := eval(s.Body);  count[s] += 1
    if s.WritesStop: stopNotEmpty := (s.Writes has a row)
    if count[s] >= Repetitions: continue
    if Stop is not None and count[s] % StopCadence == 0 and (latched or stopNotEmpty):
        latched := true;  continue
    fifo.push_back(s)
then Final(m) is its body over the buffers as they are
```

- `eval` reads buffers as they are at that moment: this is the Gauss–Seidel order of a diamond and the
  ping-pong of the flat style, with no further rule.
- `Compare` writes a row iff the snapshot and the state of main are both non-empty and equal as bags
  (the reference's sorted `ARRAY_AGG`; R4 for the empty case).
- An import is evaluated per step execution when it is `Shared`, once when it is `Stored`. A backend may hoist a
  `Shared` import out of the loop only if it is deterministic (§2.2); the node should carry that fact per import
  (computed from the function table: `Rand`, `UniqueNumber`, `CurrentTimestamp`, `SqlExpr`, extension calls).
- "Computed facts" for later lowerings (synthesis §3): per component, whether every member is `distinct` (set
  semantics), whether the rules are linear in the members, whether negation or aggregation goes through a member.
  These decide what the opt-in mode and a DbspNet lowering may do.

What the reference's machinery maps to:

| reference | in the node |
|---|---|
| `X_ROne`, `X_RZero`, `X_recursive_head`, `X_recursive` | nothing: the member's clauses and rung 5's relation references |
| `X_portal` (rule and table) | the initial `Empty(Columns)` and buffer 0 |
| `X_diamond` | `Round` step of kind `Step` |
| `X` after a diamond | `FixpointMember.Final` |
| `X_ifr<i>`, `X_fr<i>`, `X_r<i>` | `Prelude` and `Round` steps of kind `Level`; `@Ground(X_ifr<g-2>, X_ifr<g-4>)` is `Writes = Buffer(X, 0)` |
| `X_before`, `X_fixpoint` | `Stop = Converged(main)`; steps of kind `Snapshot` and `Compare`, or a backend's own test |
| the stop file, `copy_to_file`, `stop_signal` | `WritesStop` and `Stop` |
| `@Iteration` | `Round`, `Repetitions`, `StopCadence` |
| `X_MultBodyAggAux_fN` | the `UnionAll` under the member's `Aggregate`, per phase |
| `nil`, `Nullified…` | a rule left out; a level that is not there |
| `PerformIterationClosure` | the node is whole: every step is in `Round` |
| `CompleteFunctorIslands`, the `_fN` family | nothing: a copied component is a component (R6 cannot occur) |

### 6.6 Where the opt-in true fixpoint differs

`Semantics = LeastFixpoint`, per predicate or per program (decision 2026-12-13):

| | `Reference` | `LeastFixpoint` |
|---|---|---|
| bound | `Repetitions`; silent truncation | none |
| stop | the stop predicate or `Converged(main)`, with cadence and overshoot | every member unchanged; no cadence; a `stop:` predicate is an error or an early exit (decision) |
| order of a round | part of the result | irrelevant: for monotone set programs the least fixpoint is unique |
| bag or set | bags; the count of derivations depends on the round count **[V: `r14_bag_*`]** | sets: every member must be `distinct`, else refuse |
| negation, non-monotone aggregation through a member | computed as written | refuse (or stratify where possible) |
| final pass | one more application | none: at a fixpoint *F*(state) = state; `Final(m)` is the state, then `OrderLimit` |
| `@Limit` on a member | per §5 | on the final only |
| imports | per step | once |
| lowering | host loop, or one recursive CTE that carries the whole state (03 §3) | native `UNION` / `USING KEY … UNION` where valid (06, synthesis §4) |

### 6.7 What rung 7 reads

Rung 7a prints one SQL statement per statement of §6.4 (CTEs for `Shared`, inline for `Expanded`). Rung 7b prints
the plan: setup, statements with `requires`, loops as `Round` with the rule of §6.5. The Concertina JSON is one
printing of it (03 §6): `X_portal`/`X_diamond`/`X_before`/`X_fixpoint` are then names for `Init`, `Step`,
`Snapshot`, `Compare`. A host that runs the loop reads the stop relation with a query instead of the file
(`model_exec.py` does so and agrees with Concertina).

---

## 7. The oracle

### 7.1 For rung 6: `dump_ra.py`

A structural oracle is needed because results are compared only at rung 7. The reference has no operator tree:
below the predicate it prints text from the structure that rung 5's oracle already covers. What is new at this
rung, and what the dump records, is the predicate level and the plan.

The prototype imports `dump_model.py` and `dump_types.py`, reads the manifests of `dump_parse.py`, rewrites
every `@Engine` to `"duckdb"`, builds `LogicaProgram`, and for every program writes one JSON file:

| key | holds |
|---|---|
| `outcome`, `message` | as the types dump |
| `setup` | the statements of `Annotations.Preamble()` |
| `predicates` | per predicate with rules: `ref`, `rules`, `distinct`, `injectable`, `placement` (`cte`, `inline`, `table`), `table` (`name`, `overwrite`, `copy`), `order_by`, `limit` |
| `external` | `@Ground` without rules |
| `loops` | per `@Iteration`: `ref`, `style`, `steps` in round order, `repetitions`, `stop` (the steps that write the stop relation), `cadence`, `mode`, `python_plan` |
| `recursion` | members, style, round order per unfolded component |
| `goals` | per goal: `outcome`; `statements` (`ref`, `kind`: `goal`, `table`, `external`; `requires`; `ctes`: the WITH list, dependencies first; `table`, `overwrite`, `copy`); `order` (`SortActions`); `loops`; `reads` (per compiled predicate the tables its rules read after injection, with how each is placed); `nil` (rules left out of a union); `closure` (statements the goal does not require) |

**Goals.** Every predicate of the program's own text and every `@Make`'d name is compiled as the goal with the
reference's own `FormattedPredicateSql`; the plan is the reference's own `BuildConcertina` and `SortActions`. Three
methods are wrapped only to record (`TranslateTable`, `PredicateSql`, `SingleRuleSql`). Nothing is executed.

**Names.** No machinery name is written. With `dump_types.OriginMap`: `X_portal` is `Init(X)` as a statement and
`State(X)` when read or as a table; `X_diamond` is `Step(X)` / `State(X)`; `X_ifr<i>` is `Level(X,i)`; `X_before`,
`X_fixpoint` are `Before(X)`, `Converged(X)`; a helper's copy is `Helper(H,phase)`; `X` is `X`; a functor copy's
family is a suffix `#fN`; a stop file is `"stop"`; a default table name is `{"of": ref}`. Example
(`duckdb_stop_test.l`, goal `Test`, abridged):

```json
{"goal": "Test", "outcome": "ok",
 "statements": [{"ref": "Level(N,0)", "kind": "table", "requires": [], "ctes": [], "table": {"of": "Level(N,0)"}},
                {"ref": "Level(N,3)", "kind": "table", "requires": ["Level(N,2)"], "table": {"of": "Level(N,1)"}},
                {"ref": "Level(S,2)", "kind": "table", "requires": ["Level(N,1)"], "copy": "stop"},
                {"ref": "N", "kind": "table", "requires": ["Level(N,3)"], "table": {"of": "N"}},
                {"ref": "Test", "kind": "goal", "requires": ["N"], "ctes": []}, …],
 "order": ["Level(N,0)", "Level(N,1)", "Level(N,2)", "Level(S,2)", "Level(N,3)", "Level(S,3)", "N", "Test"],
 "loops": ["Loop(N)"], "nil": {"Level(N,0)": 1}, "closure": ["Level(S,2)", "Level(S,3)"]}
```

**Run over both corpora** **[V: `artifacts/reference/ra/`, `out/dump_ra.log`, `out/check_ra.txt`]**:

| | count |
|---|---|
| programs | 351: 327 typed, 4 untyped, 7 type errors, 8 compile errors, 5 crashes (the split of `dump_types.py` and `dump_cq.py`) |
| predicates | 3,351: 1,031 injectable; read as a table: 2,377 CTE, 974 stored, 0 inline; 948 with several rules; 894 distinct; 179 `@OrderBy`, 10 `@Limit` (7 both) |
| stored tables | 960 under their own name, 12 onto another predicate's table (the flat style's ping-pong), 2 named by the user; 15 write a stop relation; 16 `@Ground` without rules |
| loops | 127: 103 diamonds (10 with a stop, 2 with fixpoint detection, 8 in functor copies), 7 iterative (1 with a stop), 17 neural targets; 64 are Python plans (neural, socratic); none has a cadence |
| goals | 2,150: **1,727 plans, 420 compile errors, 3 type errors** |
| goal errors | 357 "Found no way to assign variables" (function-like predicates, 09 §0.3), 44 "Type is needed, but not determined", 12 `@OrderBy` column checks, 4 `SqlExpr` arity, 3 type errors of the second pass, 2 disjunctions in a negation, 1 "too deep" |
| plans | 7,104 statements: 1,727 goals, 4,536 tables, 841 externals; 3,137 CTE listings; 932 plans are one statement; 795 have tables; 427 have loops (535); 208 have closure-only statements; 18 leave nil rules out |
| statements by kind | 617 `Init`, 647 `Step`, 218 `Level`, 4 `Before`, 4 `Converged`, 5,614 predicates |
| failures of the dump | none. 9 goals of 5 neural programs are plans Concertina cannot schedule (a learned weight as the goal); their `order` holds the assertion's text |
| size, time | 3.2 MiB in 352 files; 221 s |
| stability | 73 programs (every recursion, ground and functor test) are byte-identical under `PYTHONHASHSEED` 1 and 7 and equal to the main run |

**What the test compares**, for each program the reference builds:

| what | how |
|---|---|
| each predicate | `rules`, `distinct`, `injectable`, `placement`, `table`, `order_by`, `limit` against the relation node (a member: its final) |
| each loop | steps and their order, repetitions, stop writers, cadence against `Fixpoint.Round`, `Repetitions`, `Stop`, `StopCadence`; `Before`/`Converged` against `Stop = Converged(main)` |
| each goal | outcome (and message, as rung 5 does); the set of statements with kind, table and copy; `requires` as sets; per statement the `ctes` as a set and as an order that respects dependencies; `reads` per relation, in order; `nil`; `closure`; the loops reached |
| `order` | only that Logicanet's order is a valid one: it respects `requires` and keeps loops as blocks (§4.2) |
| not compared | `Init` statements (Logicanet's state starts empty without a statement); `Template`; Python plans; `setup` beyond what Logicanet emits |

Known divergences the test must name: the fixed defects (R6, R7, R10, R11, R12 and those decided in §9); neural
and socratic loops; functor copies of a recursion (`#fN`: compare the copy's loop with its origin's shape, as
rungs 4 and 5 do); vertical and horizontal styles do not occur.

**Sensitivity**, as for the earlier rungs: changing one `placement`, one entry of `ctes`, the order of two steps
or one `requires` in a reference file must fail with both sides shown.

**Beyond the dump**, rung 6 can test itself: `Raise(Lower(q)) = q` (§6.3); every `Read` resolves; the DAG is
acyclic outside a `Fixpoint`; column names and types of a `UnionAll`'s inputs agree.

### 7.2 For rung 7: results

Three sources, in this order of authority:

1. **The golden files that are DuckDB goldens.** `probes/golden_check.py` reads `integration_tests/run_tests.py`
   (165 `RunTest` calls with literal arguments), keeps the tests whose program runs on DuckDB (an
   `@Engine("duckdb")`, none at all, or `duckify_psql`), runs each the way the test does (Concertina and
   `ArtisticTable(header, rows)`, or one script and a pandas frame) and compares the text:
   **22 reproduce their golden byte for byte**, 10 of them with loops; 104 are for another engine; 25 are Python
   plans; 11 need Clingo; 3 need an extension that is not installed **[V: `out/golden_check.txt`]**. Logicanet's
   test formats its rows with a port of `ArtisticTable` (`common/sqlite3_logica.py:172-213`) and compares text, so
   value formatting (`None`, lists, floats) is covered; `--write DIR` stores header and rows as JSON for a
   comparison that does not depend on Python's `str`.
2. **The reference run on DuckDB, for programs whose golden is for another engine.** With `@Engine` forced to
   DuckDB, 98 of the 179 corpus programs with a `Test` run through the reference; 28 fail in DuckDB (functions of
   the other engine), 37 are Python plans, 16 do not build or compile **[V: `out/model_exec.corpus.txt`]**. A
   driver in the manner of `docs/analysis/probes/compiler/run_patched.py` (stub `readline`, redirect and delete
   the stop files, a fresh connection per run) writes header and rows per program into
   `artifacts/reference/results/`. Rows are compared as a bag unless the goal has `@OrderBy`; then the ordered
   columns must agree in order.
3. **Probes of this report**, for what the corpus does not exercise: cadence, both halves of the flat style,
   vertical and horizontal, `@Limit` per style (`probes/progs/r*.l`).

Rules for the driver: run every program twice and exclude or relax those whose two runs differ (`psql_test.l`:
`StringAgg` order; `sqlite_shortest_path_test.l`: `ArgMin` ties; `psql_purchase2_test.l`, `psql_purchase3_test.l`:
list order **[V: `twice.py`; `out/model_exec.corpus.txt`]**); record for each fixed defect which goldens change
(R6: `diamond_functor_test`); never reuse a stop file.

---

## 8. Defects and quirks of the reference in these parts

"Keep" and "fix" follow the decision "keep quirks, fix bugs". All verified by running unless marked.

| # | what | where | evidence | recommendation |
|---|---|---|---|---|
| R1 | Stop overshoot: members before the stop writer run once more; with fixpoint detection a whole round more | `concertina_lib.py:238-273` | `r3b_stop_orders`, goldens of `duckdb_stop_test`, `duckdb_diamond_stop_order_test` | keep (decided 2026-12-13) |
| R2 | With `stop_cadence` *c* members before the stop writer run up to *c* rounds more, or stop on the previous round's stop relation | the same | `r3_cadence_4` … `_7` | keep: the same rule; no corpus use |
| R3 | Fixpoint detection compares the main predicate only; the loop stops while other members still change (`M = {1}`, `C = 3` where the fixpoint is `{1, 2}`, `10`) | `recursion_library.py:258-267` | `r4_fix_main_only` | decision D1; no golden depends on it (both corpus cases have one member) |
| R4 | Fixpoint detection never fires for an empty main relation (`NULL = NULL`): 10⁹ rounds | `262-264` | `r5_fix_empty.cap6.txt`; `union_by_name.v201.txt` | fix: empty equals empty |
| R5 | Fixpoint detection is bag equality; a non-distinct recursion over a cycle never converges | the same | `r5b_fix_bag.cap8.txt` | keep; a warning when a member of an unbounded component is not `distinct` |
| R6 | A functor copy of an unbounded diamond stops at once (stop file `….json_f3` is CSV with a header) | `neural_logica.py:1043-1062` | 02 §3.6 | fix (decided); cannot occur: a copy is its own component |
| R7 | A user's `@Ground` on a recursive member: dropped (diamond), "@Ground annotates N_ifr0 more than once" (iterative), every level into one table (vertical) | `functors.py:551-556`, `485-488` | `r9_ground_diamond`, `r9_ground_iter`, `r9_ground_vertical` | fix (decided for the diamond): in every style it stores the final |
| R8 | `@OrderBy`/`@Limit` of a member apply to the final (diamond) or to every level (other styles), so the same program gives `[100, 7, 6]` or `[7, 6, 0]` | `functors.py:485-488`, `620-624`, `356-377` | `r12b`, `r12c`, `r12d` | decision D2 |
| R9 | The stop file is never deleted: a saved plan run twice is wrong | 03 §1.5 | 03 | fix (decided): no file |
| R10 | The iteration closure is one pass: a loop reached only through a member compiled by the closure is left with some steps, and Concertina fails with `AssertionError: Could not schedule` | `universe.py:1095-1107` | `r16_closure_once.Test.txt` (goal `Test` crashes, goal `Direct` runs) | fix: a Fixpoint is whole |
| R11 | Rules of one predicate are united by position: `P(a: 1, b: 20); P(b: 30, a: 4);` gives the row `(a: 30, b: 4)` | `universe.py:921-926` | `u1_union_names`; `union_by_name.v201.txt` | fix: by name; differing column sets are an error |
| R12 | `@Limit(P, 0)` prints no LIMIT | `universe.py:446-451` | `u2_limit0` | fix |
| R13 | `@OrderBy(P, "col0", "DESC")` is rejected on a typed engine (09's C11) | `universe.py:868-869`, `453-466` | 09; 5 corpus goals | fix (already listed for rung 6) |
| R14 | A goal with `@Ground` is not stored and its `copy_to_file` is not executed; with several goals it is computed twice (`⤓G` and `G`) | `universe.py:1127`, `concertina_lib.py:613-618` | `p3_ground_goal.*` | decision D3 |
| R15 | Two statements that write one table without depending on each other run in name order; a `@Ground` without rules has no edge to the statement that writes its table | `concertina_lib.py:119`, `universe.py:1392` | `u3_dataset_external` (plan only) | keep; add the edge when a stored table's name equals an external one's |
| R16 | Flags are replaced in finished SQL text, inside string literals and identifiers; a quote in a value leaves the literal; the `data` node keeps the unreplaced name | `universe.py:1178-1195` | `p4_flags.Test.b.txt` | fix: substitute in the tree, print literals escaped (decision D7) |
| R17 | Iterative style: a depth below the ignition is ignored (depth 1 applies the rules six times); `ignition:` of the depth's parity loses one application; `repetitions` can be −1 | `functors.py:680-682`, `recursion_library.py:361` | `r6_iter1`, `r6_iter_ign6` | keep (results of an explicit mode); document |
| R18 | A back-quoted table name is printed with backquotes, which DuckDB rejects | `universe.py:1498` | `p4_flags.Test.b.txt` | fix at rung 7: print a quoted DuckDB name |
| R19 | `PerformIterationClosure` walks a `set`: statement order of `print` depends on the hash seed | `universe.py:1100-1102` | 02 §6 | fix (decided); text only |
| R20 | The script path runs a loop body once | `logica_lib.py:137-152` | 03 §1.1 | not ported: one execution path |

Also noticed, not counted: a predicate named like a built-in with an aggregated head (`Count(n? += 1)`) crashes
type inference with `KeyError: 'expression'` (`infer.py:358`; found while writing `r12_goal_member.l`); `inner` as
a predicate name gives SQL that does not parse (the alias is the keyword; rung 7 must quote); the preamble's
`drop type … cascade` runs on every execution **[R]**.

---

## 9. Decisions for the user

1. **D1, fixpoint detection (R3, R4).** Compare main only, as the reference, or every member? *Recommended:* in
   the default mode compare **every member** and treat empty as equal to empty: `@Recursive(P, ∞)` then means what
   it says, no golden changes (both corpus cases have one member), and a loop over an empty relation ends. The
   overshoot round (R1) stays. The alternative is to keep main-only as a quirk and leave the true test to the
   opt-in mode.
2. **D2, `@OrderBy`/`@Limit` on a recursive member (R8).** *Recommended:* keep per style (final only for a
   diamond, every level otherwise): it is what the reference computes, the node has the field, and on DuckDB the
   other styles are opt-in. The alternative is final-only everywhere.
3. **D3, a goal with `@Ground` (R14).** *Recommended:* store it and select from the table, so the table and the
   `copy_to_file` exist whether the predicate is the goal or not, and it is computed once with several goals.
   Rows are the same.
4. **D4, volatile functions and placement (§2.2).** The reference's placement decides how often `Rand()`,
   `UniqueNumber()` and `CurrentTimestamp()` are evaluated. *Recommended:* rung 6 records the reference's
   placement and the default lowering follows it, but it is not a contract: results of volatile programs are
   unspecified and tests exclude them; an optimiser may share or hoist only deterministic relations.
5. **D5, the oracle (§7.1).** Structural correspondence at rung 6 is the predicate level and the plan
   (placements, statements, WITH lists, `requires`, loops), with every own predicate as a goal; operator trees
   are checked by reading the rung-5 structure back. Agreed?
6. **D6, styles and loops beyond the corpus.** Vertical and horizontal need `mode: null` on DuckDB and do not
   occur in the corpora typed as DuckDB; a user-written `@Iteration` does not occur at all (rung 3 types it). *Recommended:*
   implement the level chain now (the iterative style needs the same parts), vertical's non-representative
   members when rung 5 has them; defer user-written `@Iteration` to the review of deferred items.
7. **D7, flags (R16).** *Recommended:* substitute `${name}` in string literals and table names of the tree, with
   literals printed escaped; a value can then not change the statement's structure. Programs that used a flag to
   splice SQL would break; none in the corpus does.
8. **D8, iterative depth quirks (R17).** *Recommended:* keep.
9. **D9, stop predicate in the opt-in mode (§6.6).** Error, or an early exit? *Recommended:* an error; a stop is a
   statement about rounds, which the opt-in mode does not have.

---

## 10. What is not verified

- **Stop at exactly the last round** and **a stop predicate that is the main predicate** were read, not run
  (`DiamondOrder` would list main twice).
- **`table_aliases`**, **`` `(sql)` `` table names**, **`@AttachDatabase`**, **`LOAD`**, **`set threads`** in the
  preamble: read only.
- **The lower half's requirements** in the flat style are not waited for by `SortActions` (§4.2); no program was
  built where they differ from the upper half's.
- **Two statements writing one table** (R15) was shown as a plan, not as a wrong result.
- **`drop type … cascade`** against tables kept from an earlier run: not run.
- **The single-statement lowering** of a loop with a cadence, with two stop writers, or of the flat style was not
  written; 03 §3 verified the diamond with a stop on 2.0.1 only.
- **Hoisting imports** out of a loop and **the anti join lowering** were checked on one sample each, not over the
  corpus.
- **Window functions** do not compile as DuckDB in the corpus; their place in the algebra is by reading.
- **Socratic and neural loops** are in the dump as loops with `python_plan`; their plans were not compared.
- **The dump under a third hash seed** and on the 278 programs outside the 73 checked ones: not run.
- The whole analysis is for the DuckDB dialect.

---

## 11. Probes

All under `probes/ra/`. Run with `python -X utf8 -B` from that directory.

| file | what |
|---|---|
| `ralib.py` | loads a program as the compiler does; records every `TranslateTable`, `PredicateSql`; builds the plan; runs it through Concertina with a log of every execution and stop check; redirects stop files to `out/tmp` |
| `plan.py <file.l> <Pred>[,<Pred>…] [--sql] [--run] [--flags k=v,…] [--force-duckdb]` | placement of every table, reads per statement, WITH lists, the plan, `SortActions`' order, and with `--run` the executions (`[A B C] x9, A`), who saw the stop, the rows. Outputs `out/<program>.<goal>.txt`, also for `duckdb_stop_test`, `duckdb_diamond_stop_order_test`, `duckdb_diamond_fixpoint_test`, `duckdb_iteration_closure_test` of the reference |
| `model_exec.py --corpus` / `<files…>` | the executor of §4.3 and §6.5 against Concertina: same executions per node, same rows. `out/model_exec.corpus.txt`, `out/model_exec.probes.txt` |
| `run_capped.py <file.l> <Pred> <cap>` | a run with every loop cut to `<cap>` rounds, for loops that would not end |
| `twice.py <file.l> <Pred>` | two runs of the reference; do the rows agree? |
| `golden_check.py [--only RE] [--write DIR]` | which goldens of `run_tests.py` are DuckDB goldens and reproduce. `out/golden_check.txt` |
| `out/cte_random.sql`, `union_by_name.sql`, `antijoin.sql` with `*.v201.txt` | DuckDB 2.0.1: a CTE read twice; union by position and by name, aggregates over nothing, `NULL = NULL`; negation against `NOT EXISTS` and `ANTI JOIN` |
| `tools/reference/dump_ra.py`, `check_ra.py` | the oracle and its counts (`artifacts/reference/ra/`, `out/dump_ra.log`, `out/check_ra.txt`) |

Programs in `progs/`:

| program | shows |
|---|---|
| `p1_place.l` | every placement in one goal |
| `p2_shared_cte.l` | a CTE listed by three statements |
| `p3_ground_goal.l` | a `@Ground` goal, alone and with a second goal (`⤓G`) |
| `p4_flags.l` | flags in literals, table names, a back-quoted name |
| `p5_multibody.l`, `p6_orderlimit.l` | the helper of a multi-body aggregation; ORDER BY and LIMIT on a CTE and on the goal |
| `p7_random_cte.l`, `p8_nowith_twice.l` | evaluation counts with `Rand()` |
| `p9_ground_share.l` | `@Ground(B, A)` |
| `u1_union_names.l`, `u2_limit0.l`, `u3_dataset_external.l` | R11, R12; `@Dataset`, `overwrite: false`, a `@Ground` without rules |
| `r1_bound.l`, `r1b_depth3.l` | the bound: 33 and 4 applications |
| `r2_gs.l` | Gauss–Seidel in a round and in the final pass |
| `r3_cadence_4.l` … `_7.l`, `r3b_stop_orders.l` | the stop rule with a cadence; members before and after the stop |
| `r4_fix_main_only.l`, `r5_fix_empty.l`, `r5b_fix_bag.l` | R3, R4, R5 |
| `r6_iter.l`, `r6_iter13.l`, `r6_iter1.l`, `r6_iter_ign6.l` | the flat style: ignition, parity, repetitions |
| `r6b_iter_stop_9.l`, `_10.l` | the stop fires in the upper and in the lower half |
| `r7_vertical.l`, `r7b_vertical_mutual.l`, `r8_horizontal.l` | the unrolled styles |
| `r9_ground_iter.l`, `_diamond.l`, `_vertical.l` | R7 |
| `r10_two_components.l` | two loops, one reading the other |
| `r11_final_twice.l` | the final of a diamond is evaluated per reading statement |
| `r12_goal_member.l`, `r12b_iter_limit.l`, `r12c_diamond_limit.l`, `r12d_vertical_limit.l` | `@OrderBy`/`@Limit` on a member, per style (R8) |
| `r14_bag_3.l`, `_4.l` | bag recursion depends on the bound |
| `r15_iter_goal.l` | a member of a flat recursion as the goal |
| `r16_closure_once.l` | R10 |
