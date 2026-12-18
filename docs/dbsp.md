# Logica on DbspNet: `Logicanet.Compiler.Dbsp`

Step 5 of report 13 (`docs/analysis/13-dbspnet.md` §5; decision of 2026-12-17 in `CLAUDE.md`): a goal of a Logica
program as a DbspNet program, so that DbspNet (`D:\repos\dbsp-net`, extended for Logica in its worktree
`D:\repos\dbsp-net.worktrees\recursion-correctness`) maintains the goal's rows incrementally while the tables it
reads change. This page covers 5b, the plans without recursion and how they are checked, and 5b2, what DbspNet was
given for them. Recursion (5c, 5d) is an error that says so for now.

## What it is

| part | is |
|---|---|
| `DbspCompiler(model, types, algebra)` | `Compile(goal)`: a `DbspProgram`, or the first error |
| `DbspProgram` | `Statements` (SQL text: a `CREATE TABLE` per table of the database the goal reads, then a `CREATE VIEW` per stored relation and one for the goal, in dependency order), `Inputs` (the tables), `Output` (the view `logicanet_goal`) |
| `DbspCompiler.Tables` | the column types of the database's tables the programs read, by their name in the program: Logica does not know them, a DbspNet input needs them |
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
| `++=`: `list_reduce(list(x), lambda a, b: a \|\| b)` | no lambdas | `string_agg(x, '')` of strings, `flatten(list(x))` of lists, by the argument's type, NULL when the group holds a NULL (`CASE WHEN COUNT(*) = COUNT(x)`), as DuckDB's fold is; the order is the values' where DuckDB's is its scan order, which SQL leaves open |

An error, with the reason: a recursive component (until 5c and 5d), a setup DbspNet has no counterpart of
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
  copies as the program had). After every step of five, DbspNet's view of each goal against rung 7's rows of the same
  changed program over the tables as they stand. Both lowerings read one program, so they must give one result.
- Each goal's outcome is checked against a committed ledger, `test/Logicanet.Dbsp.Tests/Expected/goals.tsv` and
  `incremental.tsv` (`LOGICANET_WRITE_DBSP=1` rewrites them): a goal that starts or stops working on DbspNet shows
  in the diff. `LOGICANET_DBSP_DUMP=<folder>` writes the program of each goal that is not "ok".
- Outcomes besides "ok": "ok, -0.0 as 0.0" (DbspNet does not tell them apart, as Feldera does not: row equality makes
  them one value; SQL's `=` does not either), "ok, lists in another order" (a list aggregated without an order: SQL
  leaves the order open, DuckDB keeps the input's, DbspNet's `LIST` sorts by value), "ok, doubles equal to 12 digits"
  (DuckDB sums a DOUBLE in the order it reads the rows, DbspNet exactly), "logicanet: …", "dbspnet <exception>: …",
  "rows: …", "skipped: …" (incremental: the changed program or its plan does not compile).

## Where it stands

On DbspNet's branch `recursion-correctness` after step 5b2 (constant relations and DuckDB's meaning for these
programs included), of the **641** goals the oracle runs reproducibly (`Expected/goals.tsv`):

| outcome | goals |
|---|---|
| the rows of rung 7 | 494, and 2 more with a list in another order, 1 with -0.0 as 0.0 |
| a recursive component (5c, 5d) | 100 |
| general correlated subqueries, which DbspNet lacks (below) | 28 |
| refused by Logicanet: `Fingerprint` and the functions built on it (9), `ReadFile` (3), `ATTACH`/`DETACH` in the setup (3), a table of the database without types (1) | 16 |

Incrementally (`Expected/incremental.tsv`): **222** goals keep rung 7's rows through five random steps of their
facts; the others are skipped, mostly for recursion (81), types that rung 4 finds only in the facts (24),
correlated subqueries (14) or a function Logicanet refuses (12).

What DbspNet lacks now is general correlated subqueries (28 goals): Logica's aggregations in a body and its combines
(`MagicalEntangle` over `unnest([0])`), a subquery that unnests an outer column (`unnest(R.col1)`), reads outer
columns in its select list or aggregate, sits in a FROM item (`unnest((SELECT …))`), or correlates by more than
equality (`x % y = 0`, the four `primes` goals). DbspNet decorrelates only `outer.col = inner.col` in WHERE. It is
the next step of DbspNet's, before recursion, whose combines need it too.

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
