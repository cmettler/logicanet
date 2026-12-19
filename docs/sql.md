# DuckDB SQL and the execution plan: `Logicanet.Compiler.Sql`

Rung 7 of the ladder: the plan of a goal (rung 6, `docs/algebra.md`) as DuckDB SQL (7a: a syntax tree and its
printer) and as an `ExecutionPlan` a host runs (7b). Correspondence with the reference is on **results** from here on
(decision of 2026-12-14). The analysis behind it is report 11 (`docs/analysis/11-duckdb-sql.md`); section numbers
below are that report's.

## What it holds

| part | is | reference |
|---|---|---|
| `SqlCompiler(model, types, algebra)` | `Compile(goal)`: the `ExecutionPlan`, or the first error | `FormattedPredicateSql` and the printing in `RuleStructure.AsSql`, `QL.ConvertToSql` |
| `ExecutionPlan` | `Setup` (what the units need), `Units` in an order that runs them (`TableUnit`: statements run once; `LoopUnit`: the initial state and the SQL of each step of a loop), `Result` (the goal's query), `Cleanup` (drops the loop state), `IsSingleStatement`, `Script()` | the plan Concertina runs |
| `ISqlHost` | `Execute(sql)`, `Flag(sql)`: what a host does; rows are read by the host its own way | Concertina's `sql_runner` |
| `PlanRunner.Run(plan, host)` | the setup, the units, each loop by rung 6's `Fixpoint.Run` | `ExecuteConcertina` |
| the tree (`SqlTree.cs`) | expressions (`SqlRaw` for numbers as written, `SqlString`, `SqlColumn`, `SqlTemplate` for the reference's function and operator templates, `SqlText` for `SqlExpr`, `SqlList` with its element type, `SqlStruct`, `SqlField`, `SqlCase`, `SqlCast`, `SqlScalarQuery`), types, queries (`SqlSelect`, `SqlUnionAll`, `SqlOrdered`, `SqlWith`), sources, statements | text |
| `SqlPrinter` | the tree as text: names quoted when they are not plain identifiers or are keywords of DuckDB 2.0.1; strings as `E'…'`; record types in place as `STRUCT(…)`; operands in the reference's parentheses | string templates |
| `Functions` | the built-ins, DuckDB's overrides, the infix operators, the analytic functions, and the 269 functions of the BigQuery catalogue with their arity and whether DuckDB has them (`BulkFunctions.cs`, generated from `processed_functions.csv`) | `BUILT_IN_FUNCTIONS`, `dialects.py`, `processed_functions` |

## How it works

**A relation** prints as the reference prints it (§2): one rule is `SELECT … FROM … WHERE … GROUP BY …`, several are
united, then `ORDER BY` and `LIMIT`. Differences that are text only: `GROUP BY` by position, no
`unused_singleton` for a rule without tables, `UNION ALL BY NAME` (rung 6 unites by name: R11), aliases named after the
predicate (`Edge`, `Edge_2`, `u` for an unnesting), unique across a relation's subqueries so that a correlated column
always names the table it means, and never the name of a column the relation reads (DuckDB compares names without
case, and in a correlated subquery took `Sensor.sensor.radar` for a field of the column `sensor`). The row of a table
read as `..r` after other fields is `t.* EXCLUDE (…)` in a select list and `struct_pack(*COLUMNS(t.* EXCLUDE (…)))` as
a value (C3, built by F3 of the review). What changes results is printed as the reference prints it:

- **Number literals as written** (§1.1): DuckDB types `1` as INTEGER, `2.50` as DECIMAL, `1e3` as DOUBLE.
- **List literals cast** to their element type (`[1, 2]::double[]`), records in place (`::STRUCT(a double)[]`).
- **The decoration of an aggregation subquery** (`MagicalEntangle` over `unnest([0])`): DuckDB binds an aggregate
  of outer columns to the outer query without it (finding 2). It comes from rung 5 and prints as the reference's.
- **A loop's typed empty state**: the reference's sample literals (`0`, `E'a'`, `true`, …, finding 4), from the
  member's signature.

**Placement** (rung 6) decides the source: a shared relation is a CTE of the statement (`WITH`, dependencies first), an
expanded one a derived table at every reference, a stored one its table, an external one its name (a back-quoted name
is quoted part by part: R18; a name written as SQL, `` `(…)` ``, loses the backticks and the parentheses as in the
reference's `UnquoteParenthesised`: `` `((SELECT …))` `` is a subquery, `` `("file.csv")` `` a file DuckDB reads), the
state of a loop its temporary table.

**Statements.** A stored relation is `CREATE [OR REPLACE] TABLE <name> AS …`, then `COPY` with `copy_to_file`; a goal
with `@Ground` is stored and read from its table, its order repeated (D3 of rung 6). A step of a loop is
`CREATE OR REPLACE TEMP TABLE logicanet_state_<m> AS …` (D3: the state is temporary, dropped by `Cleanup`), a level of
flat recursion `logicanet_level_<m>_<i>` (level g − 2 writes level g − 4's table); a step that writes the stop has the
query `SELECT count(*) > 0 FROM <its table>`; fixpoint detection copies each member to `logicanet_before_<m>` and stops
when every member equals its copy as a bag (`EXCEPT ALL` both ways), empty equal to empty (D1 of rung 6). No stop file.

**Materialisation** (`Materialization`, for the Fabricator adapter, decision of 2026-12-14): `Persistent`, the
default, stores a relation as `@Ground` says and runs its `COPY`; `Temporary` makes it a temporary table named after
it (`logicanet_stored_…`), dropped with the loop state, copies nothing, and reads a table the program itself stores
under another name (`@Ground(D, "logica_home.T")` after `@Ground(T)`) from that temporary table.

**One statement** (`OneStatement`, F2 of the review, report 12): a plan that needs no setup and stores nothing for
good is also one SELECT, each loop a recursive CTE (`USING KEY` on a constant, its tables as `LIST<STRUCT>`, one
round per iteration, the latch and overshoot of `Fixpoint.Run`), each stored relation a materialised CTE, the column
types asked of a host (`ProbeTypes`: the statements run with nothing read, each loop's round until its types
settle). `OneStatementTests` gives the host loop's header, types and rows on all 178 corpus goals that fit.

**The least fixpoint** (F1, `mode: "fixpoint"`, user's guide `docs/recursion.md`): a `NativeFixpoint` prints as one
`WITH RECURSIVE` CTE, `logicanet_fixpoint_<main>(tag, m__c, …)`: a tag per member, one column per member field. Base
rules (reading no member) form its anchor; a rule reading k members gives k semi-naive variants in its step, one read
of the working table and the others of `recurring` (DuckDB's accumulated rows). A member aggregating with
`Min=`/`Max=` makes it `USING KEY (tag, every other column, min(…)) UNION` (the changed-key frontier), else a plain
`UNION`. Its column types are DuckDB's, found in the statement: the anchor unites the base rows with the recursive
rules evaluated over no rows of the level below, as many levels as the component has members and one more, each level
taking only the rules whose members are typed below. A member's final is `SELECT m__c AS c … FROM it WHERE tag = 'm'`.
`FixpointTests` runs closures (linear, non-linear, past the default bound), mutual recursion, `Min=` and the
refusals, and compares the least fixpoint with the faithful iteration at `-1` on random graphs (8 seeds × 5 shapes:
linear and non-linear closure, mutual recursion, shortest path `Min=`, longest path `Max=` without cycles); reading a
member only from the working table (without `recurring`) makes 9 of them fail. `FixpointCorpusTests` switches every
qualifying corpus component (no stop, no satellites, not a copy, accepted by the check) to fixpoint and compares every
goal with the same component at `-1` run as the host loop (capped): 9 components in 9 programs qualify, 22 goals of 6
of them converge and agree in header, types and rows (most of the corpus's recursion is not `distinct`). The examples of
`docs/recursion.md` run too (`DocExampleTests`).

**Setup**: only what the units need (S19 fixed): `ATTACH` for `@AttachDatabase`, the schema of `@Ground` tables in
the dataset (`logica_home` by default; a dotted `@Dataset("memory.logica")` names a catalog and a schema, quoted part
by part), the sequence when `UniqueNumber` is printed, `SET threads`, `LOAD` for extensions, and the macros of the
functions the plan calls. No `CREATE TYPE` (D2).

**Calls**, in the reference's order of cases: analytic functions, `SqlExpr` (Python's `str.format` with named holes),
`TypeRepr`, `Cast`/`TryCast` (to a record: its type in place), `FlagValue`, the built-ins with their arity check, the
functions of `@CompileAsUdf` as macros (D8: `F(x) --> e` is `CREATE OR REPLACE TEMP MACRO F(x) AS (e)`; rung 5's
`ConjunctiveQueries.Function` compiles the body with its arguments as parameters, as `FunctionSql`, and rung 6 lowers
it as a rule's terms, so that an aggregation in it is a subquery), the infix
operators. A name of the catalogue DuckDB lacks is "Function F is not supported by DuckDB dialect." (D7);
`PrintToConsole` is an error until a host offers it (D9).

**Out of scope is an error.** A goal that needs a predicate a `@NeuralTarget` learns, or its loss, or a recursive
component of mode `"neural"` or `"socratic"` (neural Logica and Socrates' engine, F8 of `docs/deferred.md`) does not
compile: "The goal Report needs W, learned by @NeuralTarget(Loss); neural Logica is not supported.", "The goal Test
needs V, recursive with mode "neural"; …". Compiled as if the annotation were not there, the first read the unlearned
values, the second ran a loop with no bound and no fixpoint check, and the third failed on injection with the
reference's message about Python's recursion limit (found 2026-12-15). A goal of the same program that needs none of
it compiles as usual.

## Choices

Report 11 §8 asked ten questions; the user answered D3, D4, D6 and D8 on 2026-12-14, the others as recommended
(`CLAUDE.md`, Decisions).

1. **D1**: number literals print as written.
2. **D2**: record types print in place as `STRUCT(…)`; no type definitions.
3. **D3**: a loop's state lives in temporary tables, dropped when the plan ends.
4. **D4**: the tests run SQL through DuckDB.NET (DuckDB 2.0.1); Teal follows as a second host on `net11.0`.
5. **D5**: results run on 2.0.1 and are compared with the oracle made on 1.5.2.
6. **D6**: the broken built-ins get the report's replacements; `Median=` is `quantile_disc(x, 0.5)`; `DateAddDay`
   returns a DATE.
7. **D7**: `LogicalOr`, `LogicalAnd`, `RegexpContains`, `Div`, `ToJsonString`, `JsonExtractScalar`, `ParseTimestamp`,
   `FormatTimestamp` and `DateTrunc` map to DuckDB's functions; every other name of the catalogue that DuckDB lacks is
   a compile error. Since U2 (`docs/duckdb-functions.md`) a name that is neither Logica's nor the program's calls
   DuckDB's function of that name (exact or CamelCase): `SqlCall` prints it with positional arguments and
   `name := value` for a macro's; a table function or table macro is a FROM item (`SqlFunctionSource`) after the items
   its arguments use (DuckDB's lateral call).
8. **D8**: functions of `@CompileAsUdf` are DuckDB macros.
9. **D9**: `PrintToConsole` is a compile error.
10. **D10**: the oracle covers every predicate of every program as a goal.

## Deliberate differences

Defects of report 11 §7, fixed: S1 `Sort` (`list_sort`), S2 `Median`, S3 `DateAddDay`, S4 `DateDiffDay`
(`date_diff`), S5 `SomeValue` (`any_value`), S6 `RangeOf` (`range(len(l))`), S7 `Unique`
(`list_sort(list_distinct(l))`), S8 `TimestampAddDays` (`CAST(t AS TIMESTAMP) + to_days(n)`: cast as S3 casts, so it
binds when `t`'s type is not known, a loop's untyped state column or a string), S9 `++=` (no arrow lambda, which
2.0.1 rejects), S10 (D9), S11 (D8), S12 (a positional field is `colN`), the window functions (F6: an empty partition or order list leaves its
clause out, where the reference prints `PARTITION BY` with nothing after it, a syntax error; a predicate literal is
the record `{predicate_name: 'P'}`, as BigQuery's `STRUCT("P" AS predicate_name)`, where the reference prints the
string `'predicate_name:P'`, so `p.predicate_name` fails to bind), S13 and S14 (names quoted), S15 (`Range` of a DOUBLE), S19 (setup), S20
(`..r` of a record literal expands its fields), S22 (D7), S26 (an empty record is an error). Kept: S16 (`Format` with
`%s` of a number), S17 (`Concat` is for lists), S18 (DECIMAL literals), S21 (an untyped column of a loop's state is
NULL), S23 (unordered `List=`, `StringAgg=`, ties of `ArgMin`), S24 (`ToInt64` rounds). A field named with a string
(`{"Q": x}`) is the string's name, as DuckDB reads the reference's bare `"Q"`.

Between 1.5.2 and 2.0.1 Logicanet follows 2.0.1 (`x % 0` an error, `LN(0)` −Infinity).

## How correspondence is checked

`tools/reference/dump_results.py --goals own` (with `resultlib.py`; from the prototype of report 11 §5) runs every
predicate of every program of both corpora, typed as a DuckDB program, with the reference's own compiler and
Concertina on DuckDB 1.5.2, twice, and records header, column types, rows, whether the second run agreed and whether
the SQL is volatile. It writes `artifacts/reference/results-own/` (57 MiB, about 10 minutes): 2,219 goals, **655 run**.
Without `--goals own` it writes `artifacts/reference/results/`: the `Test` goals and the 22 DuckDB goldens, whose text
it checks against the golden files (22 of 22); their `Test` goals are among the 655.

`ResultsCorrespondenceTests` compiles each of the 655 goals with Logicanet, runs the plan on a fresh in-memory DuckDB
2.0.1 through DuckDB.NET (`DuckDbHost`), and compares (§5.4): the header exactly; the column types as DESCRIBE prints
them, with the quoting of field names that differs between the versions removed and a NULL column taken as INTEGER;
the rows as a bag, or in order for a goal with `@OrderBy` (unless the reference's own two runs differ in order); lists
sorted where the reference's two runs differ inside lists; header and types only for the 7 goals whose two runs differ
and the volatile one. All 655 agree. Values are compared as DuckDB's JSON of them, canonical by type (DOUBLE to twelve
digits, DECIMAL by value). Printing `1.0` for `1` (82 programs fail), dropping the cast of list literals (32) or the
decoration of aggregation subqueries (2) makes the test fail. `SqlTests` runs the fixed built-ins, the decisions, the
printer's quoting and the plan's shape on small programs.

Two tests from the review of the deferred items (`docs/deferred.md`) cover what that oracle cannot:

- **`ExpectedResultsTests`** (F4, V5) reads `test/Logicanet.Compiler.Tests/Expected/`: one JSON file per program in the
  oracle's format with a `why`, compared as above. Ten are the vertical and horizontal recursion probes of reports 02
  and 10, their `.l` files beside them, recorded from the reference by
  `dump_results.py --corpus-names expected` (after `dump_parse.py --sources test/Logicanet.Compiler.Tests/Expected`);
  the order inside one `List=` is marked as unspecified. Fourteen are corpus programs the reference cannot run on
  DuckDB because of a defect Logicanet fixes (S1, S12, S13, S20, R13, C3, D2, D8), 24 goals, written from the
  reference's golden files where there is one and checked against them: equal, except DuckDB's text of a DOUBLE
  (`22.0`, where ClickHouse's golden has `22`) and a positional field named `col0` (S12, where SQLite's has `"0"`).
- **`PlansBindTests`** (T1) binds every plan Logicanet compiles for the oracle's goals, whatever their outcome in the
  reference: the external tables are created empty with the columns the plan reads and the types its queries give them,
  every statement runs once (a loop's steps and stop queries of one round; `COPY` only explained), and the result is
  read. Left out: goals the reference runs as Python plans or with Clingo (out of scope), plans that `LOAD` or `ATTACH`,
  and two Advent of Code scripts whose own `SqlExpr("char(…)")` is SQLite's. A failure equal to the reference's own run
  error is the program's. It found four defects, fixed: the parentheses of `` `(…)` `` tables, aliases named like a
  column, the schema of a dotted dataset, and a macro whose value aggregates. All plans of all 351 programs bind.

The test database is capped at 2 GB with spilling to disk off, so that a runaway query fails instead of filling memory
and disk.

```
python -X utf8 -B tools/reference/dump_results.py --goals own --out artifacts/reference/results-own
dotnet test --project test/Logicanet.Compiler.Tests/Logicanet.Compiler.Tests.csproj
```

## Cost

The 655 goals, each compiled and run on a fresh database, take about 60 s per runtime, most of it DuckDB executing
loops (rewriting a table per step and round, report 03 §7.2); compiling is milliseconds per goal. The reference spends
632 s on its 2,219 goals.

## Known gaps

- Window functions (`CumulativeSum`, `WindowMax`, …) run on DuckDB (F6); the only corpus program that uses them is a
  BigQuery program, checked as a DuckDB copy in `Expected/analytic_duckdb.l` against its golden rows.
- Not built: the Concertina JSON export, `table_aliases`, `@DifferentiallyPrivate`, an `ArtisticTable` port, Teal as a host, the user's ideas on what a run
  leaves in DuckDB and on reading DuckDB's own objects. Each has its place in the review of the deferred items
  (`docs/deferred.md`).
- Vertical and horizontal recursion print their levels as CTEs; no corpus program typed as DuckDB uses them, the ten
  probes of `Expected/` do.
- Goals that only Logicanet runs and that have no golden (a helper `…_MultBodyAggAux` queried as a goal, which the
  reference cannot run; the base predicates of socratic programs) are bound, not checked on rows.
