# Logica on DbspNet: `Logicanet.Compiler.Dbsp`

Step 5 of report 13 (`docs/analysis/13-dbspnet.md` §5; decision of 2026-12-17 in `CLAUDE.md`): a goal of a Logica
program as a DbspNet program, so that DbspNet (`D:\repos\dbsp-net`, extended for Logica in its worktree
`D:\repos\dbsp-net.worktrees\recursion-correctness`) maintains the goal's rows incrementally while the tables it
reads change. This page covers 5b, the plans without recursion and how they are checked, 5b2 and 5b3, what DbspNet
was given for them, and 5c, the loops without a stop condition. A loop with one (5d) is an error that says so for now.

## What it is

| part | is |
|---|---|
| `DbspCompiler(model, types, algebra)` | `Compile(goal)`: a `DbspProgram`, or the first error |
| `DbspProgram` | `Statements` (SQL text: a `CREATE TABLE` per table of the database the goal reads, then a `CREATE VIEW` per stored relation and one for the goal, in dependency order), `Inputs` (the tables), `Output` (the view `logicanet_goal`) |
| `DbspCompiler.Tables` | the column types of the database's tables the programs read, by their name in the program: Logica does not know them, a DbspNet input needs them |
| `DbspCompiler.ViewColumns` | the host's DbspNet typing of a view (a program's statements and the view's name give its columns): a loop's state needs its column types, which are what DbspNet makes of the steps |
| `SqlTarget.DbspNet` | the target of rung 7's compiler (`SqlCompiler.Target`, its function templates) and printer (`SqlPrinter.Print(…, target)`, its spelling) |

The text is what DbspNet's public `SqlProgram.Compile(statements, outputs)` takes; the compiler references no DbspNet.
Building plans of DbspNet directly (its `LogicalPlan`) was the other way: DbspNet does not offer it as an input, its
typing and function resolution are internal, and a program compiled from plans cannot be rebuilt after a failure,
which DbspNet does from the SQL.

## How it works

Rung 7 plans the goal with temporary materialisation, for the DbspNet target. The plan's stored relations
(`@Ground`) become views named as their temporary tables, the goal the view `logicanet_goal`; shared relations stay
CTEs of the views that read them, expanded ones derived tables. A table of the database becomes a `CREATE TABLE` with
the columns `Tables` gives it, else the goal is an error naming the table.

DbspNet reads DuckDB's SQL with these differences, which the DbspNet target prints another way (DuckDB's meaning,
DbspNet's spelling):

| DuckDB | DbspNet | printed for DbspNet |
|---|---|---|
| `UNION ALL BY NAME` (rung 6 unites by name, R11) | unites by position | each branch's items in the first branch's order; a branch that is not a SELECT selected from by name |
| `GROUP BY 1, 2` (positions) | a position since 5b2; before, a constant key: **one group, silently** | the group keys' expressions |
| `E'…'` strings (the reference's) | no `E` strings | plain strings, the characters as they are |
| `{name: e}` | the same, or `{'name': e}` | `{'name': e}` (a key that is a keyword of DbspNet stays a key) |
| a column named `date`, `key`, `next`, `first`, `text`, … | keywords of DbspNet's lexer | quoted (`SqlPrinter.DbspNetKeywordSet`, kept equal to DbspNet's lexer by a test) |
| `INT64`, `INT32`, `STRING`, `FLOAT8`, … (DuckDB's names of types) | not known | `BIGINT`, `INTEGER`, `VARCHAR`, `DOUBLE`, … (`INT8` is `BIGINT`, as in DuckDB) |
| `x / y`: a DOUBLE, also of integers (`1/4` is 0.25) | divides integers as integers (0) | `CAST(x AS DOUBLE) / y` |
| `pow` | `power` (and `pow` since 5b2) | `POWER` |
| `ORDER BY k DESC`: NULLs last (DuckDB's default) | NULLs first under DESC (PostgreSQL's) | `NULLS LAST` spelled out for `@OrderBy` |
| `true = NOT x` | `NOT` binds below `=`, as in PostgreSQL: a parse error | `(NOT x)` |
| `++=`: `list_reduce(list(x), lambda a, b: a \|\| b)` | no lambdas | `string_agg(x, '')` of strings, `flatten(list(x))` of lists, by the argument's type, NULL when the group holds a NULL (`CASE WHEN COUNT(*) = COUNT(x)`), as DuckDB's fold is; the order is the values' where DuckDB's is its scan order, which SQL leaves open |

**A loop** (5c) is one `WITH MUTUALLY RECURSIVE` (decision of 2026-12-17), the view `logicanet_loop_<Main>`:

- each step of the round a binding, in the round's order, named as the state table it writes and its query the
  step's, so that a step reads the steps before it in the same round and the others' previous round (the reference's
  Gauss–Seidel round); the bindings start empty, as the reference's typed empty states do;
- a depth of n rounds (`@Recursive(P, n)`, 32 by default) is `RETURN AT RECURSION LIMIT n`, the values after n
  iterations (or before, once no binding changes); fixpoint detection (`@Recursive(P, -1)`) is the same with the
  reference's bound of 10^9 rounds, its snapshots and comparison the block's own end (no binding changed). Without a
  limit DbspNet's own of 10,000 iterations would fail a loop the reference runs longer;
- its result is every member's state, tagged (`logicanet_member`, each member's columns `m<i>_<c>`), and each member's
  state a view of its own named as its table (`logicanet_state_<m>`), which the final pass and the rest of the plan
  read as they read the table on DuckDB.

A binding declares its column types, and they must be what DbspNet makes of the step. DuckDB retypes a state table in
every round; DbspNet's block fixes them. The types are DbspNet's own, asked of the host (`ViewColumns`) as rung 7's
one-statement plan asks DuckDB (`OneStatement.ProbeTypes`): the empty states' types, then each step's query over the
states as typed so far, in the round's order, until a round changes none; a column no round types (Logica did not
know it) is INTEGER, as DuckDB types such a table's column. A step DbspNet does not compile, or types that do not
settle in 16 rounds, is an error naming the loop. (DuckDB keeps a column no round types of NULL's type, which a
binding cannot declare: INTEGER here, its values NULL either way.) Refused by name besides: a DECIMAL whose scale
changes from round to round (DuckDB's grows with every product, its types never settling, until it overflows;
DbspNet caps the scale, its types settle, and its values would be rounded, silently), two members whose names differ
only in case (one table on DuckDB), and an error of a relation the loop reads (named as that relation's, not the
loop's). A stop condition (`stop:`, its cadence) and the iterative style
(`mode: "iterative"`, two tables per member taking turns) are 5d: an error until then. `mode: null` (unrolled) and
`mode: "fixpoint"` (one recursive CTE) are no loops of the plan and print as any other view.

An error, with the reason: a loop with a stop condition or of the iterative style (until 5d), a setup DbspNet has no counterpart of
(`ATTACH`/`DETACH`, `LOAD`, the sequence of `UniqueNumber`, a macro of `@CompileAsUdf`), a table of the database
without column types; and what a program that gives the same rows for the same input cannot have: `Rand`,
`CurrentTimestamp`, `UniqueNumber`, `Fingerprint` and the functions built on it (`NaturalHash`, `UniformHash`,
`NormalHash`: their values are DuckDB's hash function's), `ReadFile` (DuckDB's `read_text` reads a file, no input of
the program).

A host compiles the text in DuckDB's dialect, `SqlDialect.DuckDb` (a DOUBLE and a BOOLEAN cast to text as DuckDB
writes them: `1e-05`, `nan`, `true`, where DbspNet's default writes Feldera's `0.00001`, `NaN`, `TRUE`), with exact
DOUBLE sums, `CompileOptions.ExactDoubleSums` (a goal's rows after any sequence of changes are those of its data).

## How it is checked

On results, as rung 7 (decision "faithful means results"): DbspNet's rows of a goal against rung 7's rows of the
same goal run on DuckDB 2.0.1 through DuckDB.NET. DbspNet's rows are written back into DuckDB as literals cast to the
columns' types and both sides are compared as DuckDB's JSON of each row, so one piece of code renders both. The
programs compile as a host compiles them (`Harness.Compile`: DuckDB's dialect, exact DOUBLE sums).

- **`CorpusTests`**: every goal the results oracle runs (both corpora, the goals that are reproducible), its
  DbspNet program stepped once.
- **`IncrementalTests`**: each predicate made only of facts becomes a table of the database: its facts leave the
  program, its columns get DbspNet's types of the facts, and random steps insert and delete them (at most as many
  copies as the program had). For a goal with a loop the later steps also insert and delete rows the program never
  had, each column a value the column has (new edges between known nodes lengthen paths and close cycles), so that
  the data can grow past the loop's bound (a loop of depth 20 or 50 over a few nodes it does not reach); not for the
  others, where such rows make ties SQL leaves open (an ArgMin's, a phone of two) that DuckDB and DbspNet break
  otherwise. After every step of five, DbspNet's view of each goal against
  rung 7's rows of the same changed program over the tables as they stand. Both lowerings read one program, so they
  must give one result.
- **`DbspCompilerTests`**: one construct each, loops included (a depth that cuts paths, `-1` over a cycle, a round's
  order, an aggregate in a loop, three members); checked by hand that they fail with the limit one more, the bindings
  in reverse order, `-1` given a limit or a member's tag wrong.
- Each goal's outcome is checked against a committed ledger, `test/Logicanet.Dbsp.Tests/Expected/goals.tsv` and
  `incremental.tsv` (`LOGICANET_WRITE_DBSP=1` rewrites them): a goal that starts or stops working on DbspNet shows
  in the diff. `LOGICANET_DBSP_DUMP=<folder>` writes the program of each goal that is not "ok".
- Outcomes besides "ok": "ok, -0.0 as 0.0" (DbspNet does not tell them apart, as Feldera does not: row equality makes
  them one value; SQL's `=` does not either), "ok, lists in another order" (a list aggregated without an order: SQL
  leaves the order open, DuckDB keeps the input's, DbspNet's `LIST` sorts by value), "ok, doubles equal to 12 digits"
  (DuckDB sums a DOUBLE in the order it reads the rows, DbspNet exactly), "logicanet: …", "dbspnet <exception>: …",
  "rows: …", "skipped: …" (incremental: the changed program or its plan does not compile).

## Where it stands

After step 5c (the loops without a stop condition, on DbspNet's branch `recursion-correctness` as 5b3 left it: 5c
needed nothing new of DbspNet), of the **641** goals the oracle runs reproducibly (`Expected/goals.tsv`):

| outcome | goals |
|---|---|
| the rows of rung 7 | 591, and 9 more with a list in another order, 1 with doubles equal to 12 digits (`sqlite_pagerank`'s sums), 1 with -0.0 as 0.0 |
| the rows of rung 7 but a text concatenated in another order (below) | 2 |
| a loop with a stop condition (4) or of the iterative style (17): 5d | 21 |
| refused by Logicanet: `Fingerprint` and the functions built on it (9), `ReadFile` (3), `ATTACH`/`DETACH` in the setup (3), a table of the database without types (1) | 16 |

Every goal with a loop of the diamond style and no stop condition (79, of depths 2 to 1000 and `-1`, one to six
members, aggregates, negation and combines in the steps) gives rung 7's rows, but two of `ticket.l`, refused for its
setup (`DETACH`).

Known limits of the loops on DbspNet, found by the inversion review of 5c and not fixed here:

- A `SUM` of integers in a loop overflows on DbspNet where DuckDB answers: DuckDB sums into a HUGEINT (128 bits),
  DbspNet into a BIGINT, and a loop easily passes 2^63 (counting paths). An error, not a wrong value.
- A loop of thousands of rounds costs DbspNet more than DuckDB for some shapes: `C() Max= C() + 1 :- C() < n;
  C() Max= C();` grows quadratically with the rounds (0.5 s for 500, 6 s for 2,000, 164 s for 10,000, where DuckDB
  takes 6.6 ms a round), in DbspNet's nested circuit; the same loop without the filter and the copy takes 13 ms for
  1,000.

The review also found, and 5c fixed: a member's columns named as DbspNet's keywords (`first`, `key`, `date`) unquoted
in the block; `-1` failing after 10,000 rounds; the DECIMAL rounding above; an error of an earlier relation blamed on
the loop; members differing in case; the incremental tests' random steps changing from run to run (the facts' order
was a hash set's).

Incrementally (`Expected/incremental.tsv`): **295** goals keep rung 7's rows through five random steps of their
facts, the data growing for the goals with a loop; the others are skipped, for types that rung 4
finds only in the facts (24), a loop of 5d (17), a function Logicanet refuses (12), a setup DbspNet has no counterpart
of (3) or a functor that needs the facts (2).

The two goals whose text differs (`array_test` and `sqlite_array_test`, `Test`) concatenate a list's elements with
`GROUP_CONCAT` and no order: SQL leaves the order open, DuckDB keeps the order it reads the rows in (here the list's,
through `unnest`), DbspNet's `string_agg` orders by value, as its `LIST` does ("lists in another order" above). A
Z-set has no order to keep: reproducing DuckDB's would need an unnest with the elements' positions.

Step 5b3 gave DbspNet general correlated subqueries (DbspNet's `docs/design-decorrelation.md`; decided with the user
2026-12-18): a subquery may read the columns of every query it is nested in, anywhere in its body, and one whose
correlations are not all equalities in its WHERE is decorrelated over the domain of the outer values it reads (the
distinct values, the subquery evaluated for all at once with ordinary plan nodes, joined back NULL to NULL). A scalar
subquery may also stand in an aggregate's arguments, a `GROUP BY` key and an `UNNEST`'s list. These were the 28 goals
5b2 left: Logica's aggregations in a body and its combines (`MagicalEntangle` over `unnest([0])`), a subquery that
unnests an outer column (`unnest(R.col1)`), reads outer columns in its select list or aggregate, sits in a FROM item
(`unnest((SELECT …))`), reads two levels out (`psql_purchase`), or correlates by more than equality (`x % y = 0`, the
four `primes` goals). DbspNet checks it against DuckDB 2.0.1 over random steps (`CorrelatedSubqueriesDuckDbTests`:
52 forms, every compile path and the batch oracle), and its sqllogictest gate's 2,351 queries of select1–3 that were
skipped as correlated by `<` or `>` now all give SQLite's answers. A correlation by more than equality costs a cross
product and a filter, as in DuckDB and Feldera; recursion's combines (5c) will use the same.

An inversion review of 5b3 (an independent agent, each finding checked on DuckDB 2.0.1 over six compile paths) found,
and 5b3 fixed: an aggregate that reads only outer columns computed in the subquery, where SQL makes it the enclosing
query's (now refused by name); the circuit growing exponentially with the subqueries of one query on the program
path, which Logicanet uses (each domain held the earlier subqueries' joins, which the optimizer copied: now each is
over the plan before them, and the circuit grows linearly); WHERE's own conjuncts applied after the subqueries (a
cross product's cost, and an error for a row they drop); an equality with an outer value in `JOIN … ON` crossed
rather than keyed; a scalar subquery with a `GROUP BY` of its own guarded over all its keys; `GROUP BY 1` over a
subquery item refused; an ungrouped name bound one level out; and, older, NOT IN's hidden count seen by `SELECT *`.
None of them changed a corpus goal's outcome.

Step 5b2 gave DbspNet, from the gaps 5b measured (63 goals; decided with the user 2026-12-17), each with DuckDB
2.0.1's meaning and checked against it in DbspNet's tests (`Sql/DuckDbSemanticsTests`,
`EndToEnd/DuckDbSemanticsDuckDbTests`):

| what | was |
|---|---|
| `GROUP BY 1` a position | a defect: the constant 1, one group |
| `POWER` and `SQRT` of a `DECIMAL` | a defect: its mantissa converted, an error at run time ("No coercion operator") |
| `CompileOptions.ExactDoubleSums`: SUM, AVG and the moments of a DOUBLE exact in every aggregate, a variance computed from them exactly and rounded once | a running double sum depended on the order of the changes; loops' sums were exact since 4a |
| `mod`, `any_value` (the smallest value: a function of the group), `sin` … `atan2`, `cot`, `degrees`, `radians`, `pi`, `pow`, `printf` (DuckDB's fork of fmt's printf, rounding a double's exact value) | unknown functions |
| `ROW(a, b)` a TUPLE, a `ROW(…)` type in a cast a STRUCT; a STRUCT cast by field name (a TUPLE by position) | a parse error; a cast only between the same names |
| `VARCHAR` cast to `BOOLEAN`, to a `LIST` and to a `STRUCT` (DuckDB's text, JSON objects too); `BOOLEAN` to a number | unsupported casts |
| `SqlDialect.DuckDb`: a DOUBLE and a BOOLEAN as text as DuckDB writes them | Feldera's text only |

and Logicanet prints `++=` without a lambda and refuses `Fingerprint`, `ReadFile`, `UniqueNumber`, `Rand` and
`CurrentTimestamp` by name, and DuckDB's volatile functions, its clock and its `hash` called by name (U2: `now()`
would be DbspNet's logical clock, another value).

An inversion review of 5b2 (an independent agent asking how each change could be wrong while its tests pass, every
finding checked on DuckDB 2.0.1) found, and 5b2 fixed: DuckDB's text lost where a cast is built only when the query
is compiled (`array_to_string`'s elements, a struct's fields, a list's elements) or written into a buffer
(`concat_ws`, `md5` of `||`), which Logica reaches through `Join` and `Md5`; a `TRY_CAST` of a list's text NULL as a
whole where DuckDB makes only the element NULL; `STDDEV` and `VARIANCE` cancelling every digit of exact but rounded
moments (now computed from the exact ones, rounded once); `++=` dropping a NULL where DuckDB's fold is NULL;
`printf`'s flags (`%-05d`, `%.d`, `%h`, `%u`, `%b`, `%a`, thousands, a DATE's text: its parser is now DuckDB's
fork of fmt's, ported); DuckDB's functions by name past the refusals; `GROUP BY -1`; `CAST(true AS DECIMAL)`.
Left as they are: a TUPLE does not unify with a STRUCT in `=`, `UNION` or a list (Logicanet never writes one); a NaN
is written `nan` where DuckDB writes `-nan` for a computed one, and `%.0g` rounds as C (DuckDB's gives 2.5 for 2.5).

## Building

`test/Logicanet.Dbsp.Tests` references `DbspNet.Sql` from `DbspNetRoot`, by default
`../dbsp-net.worktrees/recursion-correctness` next to this repository; DbspNet targets `net10.0`, and the tests run
on both runtimes. The compiler itself references no DbspNet.
