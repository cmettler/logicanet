# Logica on DbspNet: `Logicanet.Compiler.Dbsp`

Step 5 of report 13 (`docs/analysis/13-dbspnet.md` §5; decision of 2026-12-17 in `CLAUDE.md`): a goal of a Logica
program as a DbspNet program, so that DbspNet (`D:\repos\dbsp-net`, extended for Logica in its worktree
`D:\repos\dbsp-net.worktrees\recursion-correctness`) maintains the goal's rows incrementally while the tables it
reads change. This page covers 5b: the plans without recursion, and how they are checked. Recursion (5c, 5d) is an
error that says so for now.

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
| `GROUP BY 1, 2` (positions) | a number is a constant key: **one group, silently** | the group keys' expressions |
| `E'…'` strings (the reference's) | no `E` strings | plain strings, the characters as they are |
| `{name: e}` | the same, or `{'name': e}` | `{'name': e}` (a key that is a keyword of DbspNet stays a key) |
| a column named `date`, `key`, `next`, `first`, `text`, … | keywords of DbspNet's lexer | quoted (`SqlPrinter.DbspNetKeywordSet`, kept equal to DbspNet's lexer by a test) |
| `INT64`, `INT32`, `STRING`, `FLOAT8`, … (DuckDB's names of types) | not known | `BIGINT`, `INTEGER`, `VARCHAR`, `DOUBLE`, … (`INT8` is `BIGINT`, as in DuckDB) |
| `x / y`: a DOUBLE, also of integers (`1/4` is 0.25) | divides integers as integers (0) | `CAST(x AS DOUBLE) / y` |
| `pow` | `power` | `POWER` |
| `ORDER BY k DESC`: NULLs last (DuckDB's default) | NULLs first under DESC (PostgreSQL's) | `NULLS LAST` spelled out for `@OrderBy` |

An error, with the reason: a recursive component (until 5c and 5d), a setup DbspNet has no counterpart of
(`ATTACH`/`DETACH`, `LOAD`, the sequence of `UniqueNumber`, a macro of `@CompileAsUdf`), a table of the database
without column types.

## How it is checked

On results, as rung 7 (decision "faithful means results"): DbspNet's rows of a goal against rung 7's rows of the
same goal run on DuckDB 2.0.1 through DuckDB.NET. DbspNet's rows are written back into DuckDB as literals cast to the
columns' types and both sides are compared as DuckDB's JSON of each row, so one piece of code renders both.

- **`CorpusTests`**: every goal the results oracle runs (both corpora, the goals that are reproducible), its
  DbspNet program stepped once.
- **`IncrementalTests`**: each predicate made only of facts becomes a table of the database: its facts leave the
  program, its columns get DbspNet's types of the facts, and random steps insert and delete them (at most as many
  copies as the program had). After every step of five, DbspNet's view of each goal against rung 7's rows of the same
  changed program over the tables as they stand. Both lowerings read one program, so they must give one result.
- Each goal's outcome is checked against a committed ledger, `test/Logicanet.Dbsp.Tests/Expected/goals.tsv` and
  `incremental.tsv` (`LOGICANET_WRITE_DBSP=1` rewrites them): a goal that starts or stops working on DbspNet shows
  in the diff. `LOGICANET_DBSP_DUMP=<folder>` writes the program of each goal that is not "ok".
- Outcomes besides "ok": "ok, lists in another order" (a list aggregated without an order: SQL leaves the order
  open, DuckDB keeps the input's, DbspNet's `LIST` sorts by value), "ok, doubles equal to 12 digits" (a DOUBLE summed
  incrementally depends in its last bits on the order of the changes; DuckDB sums anew), "logicanet: …", "dbspnet
  <exception>: …", "rows: …", "skipped: …" (incremental: the changed program or its plan does not compile).

## Where it stands

On DbspNet at `995fc5f` (its branch `recursion-correctness`, constant relations included), of the **641** goals the
oracle runs reproducibly (`Expected/goals.tsv`):

| outcome | goals |
|---|---|
| the rows of rung 7 | 468, and 2 more with a list in another order |
| a recursive component (5c, 5d) | 104 |
| what DbspNet lacks (below) | 63 |
| refused by Logicanet: `ATTACH`/`DETACH` in the setup (3), a table of the database without types (1) | 4 |

Incrementally (`Expected/incremental.tsv`): **202** goals keep rung 7's rows through five random steps of their
facts; the others are skipped, mostly for recursion (85), what DbspNet lacks (44), or types that rung 4 finds only
in the facts (24).

What DbspNet lacks, by the goals it costs (each a DbspNet change, to be decided with the user):

| gap | goals | what it is |
|---|---|---|
| general correlated subqueries | 24 | Logica's aggregations in a body and its combines (`MagicalEntangle` over `unnest([0])`): a subquery that unnests an outer column (`unnest(R.col1)`), reads outer columns in its select list or aggregate, sits in a FROM item (`unnest((SELECT …))`), or correlates by more than equality (`x % y = 0`). DbspNet decorrelates only `outer.col = inner.col` in WHERE |
| DuckDB's functions | 19 | `mod` (9), `any_value` (6), `printf` (2), `sin`, `tan` |
| `row(…)` and a `ROW(…)` type in a cast | 6 | DuckDB's unnamed struct; DbspNet's `ROW` is flattened DDL only |
| `hash` (Logica's `Fingerprint`) | 5 | its values are DuckDB's hash function's; also `CAST(… AS string)` |
| casts | 4 | `DECIMAL` to `DOUBLE` fails at run time ("No coercion operator", a defect); `VARCHAR` to `BOOLEAN`; `VARCHAR` to a `STRUCT` (JSON) |
| `read_text`, `struct_pack(name := …)` | 3 | a DuckDB table function that reads a file: no incremental input |
| lambdas (`++=` is `list_reduce(list(x), lambda a, b: a \|\| b)`) | 2 | DbspNet has no lambdas |

Found on the way, DbspNet's own defects whatever the caller: `GROUP BY 1` groups by the constant 1 (every row in one
group) where PostgreSQL and DuckDB read a position; a `DECIMAL` cast to `DOUBLE` fails at run time; a `DOUBLE` sum
outside a loop depends in its last bits on the order of the changes (step 4a made loop sums exact).

## Building

`test/Logicanet.Dbsp.Tests` references `DbspNet.Sql` from `DbspNetRoot`, by default
`../dbsp-net.worktrees/recursion-correctness` next to this repository; DbspNet targets `net10.0`, and the tests run
on both runtimes. The compiler itself references no DbspNet.
