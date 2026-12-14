# Relational algebra: `Logicanet.Compiler.Algebra`

Rung 6 of the ladder: the relations of a program as operators, each recursive component as one `Fixpoint` node, and
the plan of a goal (what it needs, in an order that runs it). Its input is rung 5's conjunctive queries per (clause,
phase) (`docs/queries.md`) and rung 3's recursion decisions (`docs/model.md`); its consumer is rung 7 (DuckDB SQL
and the execution plan). The analysis behind it is report 10 (`docs/analysis/10-relational-algebra.md`); section
numbers below are that report's.

## What it holds

| part | is | reference |
|---|---|---|
| `ProgramAlgebra(model, types)` | the algebra of a program, built on demand and memoised | `LogicaProgram` at the predicate level |
| `Node(relation)` | a `RelationNode`: the rules (rung 5's queries), the columns, the `Body` (operators), the `Placement`, `Injectable`, the `Table` of a stored or external relation, `OrderBy`, `Limit`, `Error` | `PredicateSql`, `TranslateTable` |
| `RelationOf(p)` | what a predicate is when read or asked for: the final of a visible member of unfolded recursion, else the predicate | |
| `FixpointOf(p)` | the `Fixpoint` of p's component | the unfolding, `@Iteration`, Concertina's loop |
| `Plan(goal)` | the `Plan`: `Statements` in an order that runs them, `Loops`, `Reads`, `Nil`, `Closure`, or the first `Error` | `FormattedPredicateSql`, `BuildConcertina` |
| `Lowering.Lower(query)` / `Raise` | a conjunctive query as operators, and back | `RuleStructure.AsSql` |

**Operators** (§6.2), each something the reference prints: `Unit` (one row, no columns: a rule without tables),
`EmptyRelation` (no rows), `Read` (a relation, by rung 5's `RelationRef`), `Join` (the product of reads, FROM
order), `Unnest`, `Filter` (WHERE; the type hints `~` are not conjuncts), `Project` (the select list), `GroupBy` (a
`distinct` rule: the columns not aggregated are the keys; without keys one row, also over nothing), `UnionAll` (a
predicate's rules), `OrderLimit` (`@OrderBy`, `@Limit`). Scalars are rung 5's `QueryTerm`s; an aggregation or negation
is a `SubqueryValue` (a correlated scalar subquery over its own operators). Leaves name relations by reference, so
the algebra of a loop reads the loop's state without cycles.

**Placement** (§2): how often a relation read as a table is evaluated, a function of its rules and annotations alone:
`Shared` (a CTE, once per statement that reaches it: the default), `Stored` (`@Ground`: a table written once per
plan), `Expanded` (`@NoWith`: per reference), `External` (no rules: a table of the database), `LoopState` (a member's
state, a level, a snapshot, owned by a `Fixpoint`). A relation rung 5 injects is not read as a table.

**`Fixpoint`** (§6.5): `Component` (rung 3's decisions), `Members`, `Prelude` (steps run once), `Round` (the steps of
one round, in order), `Repetitions`, `Stop` (`NoStop`, `StopWhenNotEmpty(member)`, `StopWhenConverged(members)`),
`StopCadence`. A component in `mode: "fixpoint"` (F1, decision of 2026-12-14) has no `Fixpoint`: it is one relation,
`FixpointRelation(main)`, whose operator `NativeFixpoint` holds every member's rules in the step phase (members read as
their `StateRelation`), each member's final its rows of it (`MemberRows`), placed as one CTE; rung 7 prints DuckDB's
native recursion (`docs/sql.md`). A `LoopStep` has
a `Kind` (`Step`, `Level`, `Snapshot`, `Compare`), the `Relation` it computes, the table it `Writes`, and whether that
is the stop relation. `Run(execute)` is the loop's rule, executable: the prelude once, then the round's steps from a
queue; after its n-th run a step leaves if n ≥ `Repetitions`, or if n is a multiple of the cadence and the stop is
latched or the stop relation, as its last writer left it, has a row (which latches it); else it runs again after the
steps still queued (§4.3). That one rule gives the overshoot of the steps before the stop's writer, the extra round of
fixpoint detection and the overshoot of a cadence.

## How it works

**A rule** (`Lowering.Lower`, §6.3): its reads (`Unit` without tables, one `Read`, or a `Join`), its unnestings in
the order `SortUnnestings` allows (an unnesting after those whose elements its list uses), its constraints as a
`Filter`, then `Project`, or `GroupBy` for a `distinct` rule. Flags in string literals are substituted here.
`Raise(Lower(q))` is `q` without its type hints: the conservation test of the lowering, on every query of the
corpora.

**A relation** (`ProgramAlgebra.Node`): the union of its rules that are not nil, then `@OrderBy`/`@Limit`. Rules are
united by column name (R11 fixed); `@Limit(P, 0)` is a limit (R12 fixed); a direction in capitals is a direction (R13
fixed). The error a relation raises by itself is the reference's `PredicateSql` without what it reads: an annotation
that does not evaluate, the `@OrderBy` columns check, then rule by rule (several `distinct` rules, the rule's own
error), then a single nil rule or all rules nil.

| relation | rules | placement |
|---|---|---|
| a predicate | its clauses, phase `Rule` | `@Ground`: stored (the table as `@Ground` names it, default `<@Dataset>.P`); `@NoWith`: expanded; else shared; no rules: external |
| a diamond member's final | its clauses, phase `Final` (reading earlier finals, injected by the usual rule, and the states) | as a predicate; a user's `@Ground` stores it (R7 fixed) |
| an iterative member's final | phase `Final`, reading level g − 2 | stored, `<@Dataset>.m` |
| a vertical or horizontal member's final | phase `Final`, reading the last level | as a predicate |
| a member's state `State(m)` | phase `Step` | loop state |
| a level `Level(m, i)` | phase `Level i`; inherits m's `@OrderBy`/`@Limit` (D2, kept) | loop state (iterative), shared (unrolled) |
| a helper `Helper(h, phase)` | the helper's clauses in that phase | shared |

**A loop** (`ProgramAlgebra.FixpointOf`, §5):

| style | prelude | round | stop | final |
|---|---|---|---|---|
| diamond | none | `Step(m)` for m in round order, each over the states as they are (Gauss–Seidel); with fixpoint detection `Before(m)` for every member first and `Converged(main)` last | `StopWhenNotEmpty(stop)`, its writer `Step(stop)`; or `StopWhenConverged(members)`; cadence as given | `Final(m)` over the states and earlier finals |
| iterative | `Level(m, i)` for i ≤ g − 4 that are not proven empty | the halves: `Level(m, g − 3)` writes its own table (B) reading A; `Level(m, g − 2)` writes the table of level g − 4 (A) reading B (Jacobi inside a half) | both levels of the stop write it; cadence 1 | stored, reading A |
| vertical, horizontal | the levels, each a CTE | none | none | over the last level |

`Repetitions` is rung 3's (the depth for a diamond, `(N + 1 − g) // 2 + 1` for the iterative style; ∞ is 10⁹). A loop
is named as the reference's `@Iteration`: after the main predicate for a diamond, after the least member for the
iterative style.

**A plan** (`ProgramAlgebra.Plan`, §2, §4). The goal's rules are compiled in order and each is walked in the order
the reference prints it (`AsSql`): the select list (subqueries, list literals), the tables (each placed when first
read), the unnestings, the constraints. So what is placed first and which error comes first are the reference's.

- A shared relation is compiled when first read and appended to the reading statement's CTEs after what it reads
  (dependencies first); another statement that reaches it walks it again only to place what it reads there. An
  expanded relation is compiled at every reference.
- A stored relation is a statement of its own; the reader requires it. An external table is a statement with no work.
- A member's state read from outside its loop requires the step that writes it (`Step(m)`); a step or snapshot of the
  same loop reads the state as the round left it and requires nothing; `Converged` requires the snapshots and steps. A
  level requires the statement of that level.
- Every loop the plan reaches is whole: after the goal, every step of its round is a statement, repeated until no new
  loop is reached (R10 fixed). What the goal does not reach through `Requires` is the `Closure`.
- A relation that reads itself outside unfolded recursion is "Recursion in this rule is too deep" (the reference
  recurses until Python's limit).
- A goal compiled as a function (`@CompileAsUdf`, `F(x) --> e`) reads nothing: the reference prints its definition
  instead of a query (`FunctionSql`), which rung 7 will print.
- Errors of printing come where the reference prints: a list literal whose type is not fully defined ("Type is
  needed, but not determined for …", the element type is printed on DuckDB), `SqlExpr` with the wrong arguments.
- Order: a statement after the statements it requires, a loop's round as one block, ties by name. Any such order gives
  the same rows (§4.2).

## Choices

Report 10 §9 asked nine questions. The user answered D1, D3, D4 and D7 on 2026-12-14 (`CLAUDE.md`, Decisions); the
others follow the decisions already recorded.

1. **D1**: fixpoint detection compares every member, empty equal to empty (R3, R4 fixed); the overshoot round stays.
2. **D2**: `@OrderBy`/`@Limit` of a recursive member stay per style (final only in a diamond, every level otherwise):
   "keep quirks".
3. **D3**: a goal with `@Ground` is stored and selected from its table (R14 fixed); its `Statement.Table` says so.
4. **D4**: placement follows the reference but is not a contract for volatile functions; their results are
   unspecified and excluded from tests, and an optimiser may share or hoist only deterministic relations.
5. **D5**: correspondence at rung 6 is structural: the predicate level and the plans (below); operator trees by
   `Raise(Lower(q)) = q`.
6. **D6**: the level chains are built (the iterative style needs them); a user-written `@Iteration` waits with the
   deferred items.
7. **D7**: flags are substituted in string literals and table names, to their fixed point, not in finished SQL text
   (R16 fixed): a value cannot change a statement's structure.
8. **D8**: the iterative style's depth quirks are kept (R17): depth 1 applies the rules six times.
9. **D9**: a `stop:` predicate is an error in the opt-in fixpoint mode (built with F1, `mode: "fixpoint"`).

## Deliberate differences

Defects of report 10 §8, fixed: R3 and R4 (D1), R6 (a copied component is a component of its own: cannot occur), R7
(a user's `@Ground` on a diamond member stores the final), R9 (no stop file: the stop relation is read), R10 (loops are
whole), R11 (union by name), R12 (`@Limit(P, 0)`), R13 (a direction in capitals), R14 (D3), R16 (D7), R19 (no
hash-dependent order). The lacking columns of the `@OrderBy` check are listed in the order written (the reference
joins a Python set).

Kept: R1 and R2 (the overshoot of a stop and of a cadence), R5 (fixpoint detection is bag equality), R8 (D2), R15
(two statements writing one table without an edge run in name order), R17 (D8). R18 (back-quoted table names) is for
rung 7, which prints names; R20 (the script path runs a loop once) is not ported: there is one execution path.

## How correspondence is checked

`tools/reference/dump_ra.py` (from the prototype of report 10 §7.1) builds every program of both corpora typed as a
DuckDB program and records the predicate level (each predicate's rules, `distinct`, injectability, placement, table,
order, limit), every `@Iteration` (steps in round order, repetitions, stop writers, cadence), and every predicate of
the program's own text compiled as the goal with the reference's own `FormattedPredicateSql`, `BuildConcertina` and
`SortActions`: its statements (kind, table, copy, `requires`, the CTEs in order), the relations each compiled
relation reads in first-read order with their placement, the rules left out as nil, the closure, the loops. Machinery
names are mapped to Logicanet's (`State(X)`, `Step(X)`, `Level(X,i)`, `Before(X)`, `Converged(X)`, `Helper(H,phase)`).
It writes `artifacts/reference/ra/` (3.2 MiB, 3.7 minutes).

`AlgebraCorrespondenceTests.PlansAreTheReferences` compares all of it on 283 programs: every predicate outside the
machinery, 53 loops, 1,570 goals (1,238 plans and 332 errors with their messages), and checks that each plan's order
runs it. `Init` statements are not compared (the state starts empty without a statement). Known divergences it names:

- socratic and neural recursion, neural targets (out of scope, as at rung 5);
- the template of a recursion's helper compiled as a goal (it reads machinery without rules);
- R7: the test builds the algebra with the reference's dropping of a member's `@Ground`, an internal switch; the fixed
  behaviour has its own test;
- R13, and C3 of rung 5 (`..rest` after other fields);
- a functor's copy: the reference orders a copy's rules by their Python text, so what a copy reads and the CTEs of a
  statement that reaches one are compared as sets; a copy of a recursion reads its origin's loop in the reference and
  is a loop of its own here, so such programs compare loops by origin; 2 goals of `psql_graph_coloring_test.l` whose
  copies the dump cannot name are skipped;
- messages where the reference prints a Python dictionary for an expression without source text, and messages the
  dump cut at 600 characters (compared by prefix);
- a grounded name without rules is placed as a table in the dump, external here (both a table of the database).

`LoweringIsConserved` checks `Raise(Lower(q)) = q` on every query of every phase of every program. Changing one
placement, the order of two loop steps, one `requires` or the order of two CTEs in the reference's files makes the
test fail with both sides shown. `AlgebraTests` checks the operators, placement, plans, the loop's rule against the
counts report 10 verified (`duckdb_diamond_stop_order_test`: 10, 9, 9; a cadence of 3: 9, 6, 6), and every fixed
defect and decision.

```
python -X utf8 -B tools/reference/dump_ra.py
dotnet test --project test/Logicanet.Compiler.Tests/Logicanet.Compiler.Tests.csproj
```

## Cost

The plans of every predicate of the 337 programs that build a model (2,605 plans, 6,780 statements) take about 55 ms
once warm, on top of rung 5's queries; the reference's dump spends 221 s on its goals. A plan walks each relation it
reaches once per statement that reaches it, as the reference does.

## Known gaps

- `@CompileAsUdf` (`F(x) --> e`): only the plan of such a goal and the "more than 1 rule" error; the reference's other
  `FunctionSql` checks and the definition itself are rung 7's. On DuckDB the reference prints BigQuery's
  `CREATE TEMP FUNCTION`; Logicanet prints a macro (rung 7, D8).
- Vertical and horizontal recursion do not occur in the corpora typed as DuckDB; their levels follow report 10 §5.3.
  In the vertical style the prelude lists, per level, the other members (helpers included) and then the
  representative, and the other members once more at level `depth`, which the representative's final reads (F4 of the
  review; ten probe programs check both styles on results, `docs/sql.md`).
- User-written `@Iteration`, window functions, `table_aliases`, the setup statements (preamble) and the record type
  definitions are not built; the setup is rung 7's. Their place is
  decided by the review of the deferred items (`docs/deferred.md`).
- Messages that name the reference's machinery (`N_ifr3`) name the member here.
