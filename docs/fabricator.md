# Logica in DuckDB through Fabricator: `Logicanet.Fabricator`

The first host adapter (decision of 2026-12-13): a folder plugin of Fabricator (`D:\repos\fabricator-extension`,
0.2.20, DuckDB 2.0.1) that makes a goal of a Logica program a relation of DuckDB SQL. Its surface was decided on
2026-12-14 (`CLAUDE.md`, Decisions); the analysis behind it is report 05 (`docs/analysis/05-fabricator.md`), section
numbers below are that report's.

## What it offers

| function | kind | what it does |
|---|---|---|
| `logica(program, predicate, flags := …, import_root := …, parser := 'faithful' \| 'grammar', run := 'execute' \| 'bind' \| 'statement')` | SQL-generating table function (`bind_replace`) | a goal as a relation, without side effects |
| `logica_file(path, predicate, …)` | the same | the program read from a file; imports resolved relative to it |
| `logica_execute(program, predicate, import_root, flags, parser := …)` | table function | runs a plan of more than one SELECT when the statement executes and streams its rows; what `logica` generates for such a plan |
| `CALL logica_run(program, predicate, flags := …, import_root := …, parser := …)`, `logica_run_file(path, …)` | table function | runs the whole plan in the user's database: `@Ground` tables made and kept, `COPY` run; returns one row per stored relation and one for the goal, with their row counts |
| `TimelineUnion`, `TkpTop`, … (12) | scalar and aggregate functions | the functions of the reference's example extensions timeline, tkp and mergekv, ported to C# (F9, `docs/extensions.md`); `@Extension` of one of them loads nothing |

`flags` is a STRUCT (`{n: '5'}`) or a MAP (`MAP {'n': '5'}`); every flag must be declared by `@DefineFlag`.
`import_root` defaults to the file's directory for `logica_file`, to DuckDB's current directory otherwise. A program
must be a DuckDB program: one that says `@Engine("bigquery")` is refused. `parser := 'grammar'` reads the program with
the grammar parser (U3, `docs/grammar.md`): the same trees on what the reference accepts, the forms it rejects only
because it splits text (`a * -b`, `Q (x)`, `y in[1]`, …) accepted, errors with line and column; the default is the
faithful parser.

```sql
SELECT * FROM logica('E(1, 2); E(2, 3); @Recursive(P, 8); P(x, y) distinct :- E(x, y);
                      P(x, z) distinct :- P(x, y), E(y, z);', 'P');
SELECT * FROM logica_file('graph.l', 'Reach', flags := {start: 'a'});
CALL logica_run_file('etl.l', 'Report');
```

## How a call runs

`logica` and `logica_file` compile the program (cached by text, import root and flags; binds repeat, §2.3) for the
functions of the calling database, and plan the goal with **temporary materialisation** (`Materialization.Temporary` of rung 7): a `@Ground` relation is a
temporary table of the plan's connection, nothing is copied to a file, and a read of a table the program itself stores
(`@Ground(D, "logica_home.T")` after `@Ground(T)`) reads that temporary table. Then:

- **One SELECT** (a plan without loops, stored relations or setup): the call is that SELECT. DuckDB binds it in the
  calling statement and optimises across it: `EXPLAIN` shows no trace of Logica, filters push into the program
  (§5.1).
- **More than one statement, by default**: as one statement where the plan fits one (below), else at execution
  (decision of 2026-12-14).
- **More than one statement, `run := 'execute'`**: the call becomes
  `SELECT * FROM logica_execute('<program>', 'Pred', '<import root>', '<flags>')`. At bind, `logica_execute` finds the
  result's shape by running the plan's statements with nothing read (every table created `LIMIT 0`, a loop through
  one round of steps) on a connection of its own; at execution it runs the plan there and streams the result (§5.2).
  Nothing runs for an `EXPLAIN`. The program travels as text, so a view or a prepared statement holds everything.
- **More than one statement, `run := 'statement'`** (F2, report 12; the default where it fits): the plan as one
  SELECT, each loop a recursive CTE; at bind the adapter asks the host for its tables' column types (the statements
  run with nothing read on a connection of its own). DuckDB runs it in the calling statement, nothing streams through
  C#, `EXPLAIN` runs only the type probe. A plan with setup (a macro, the sequence of `UniqueNumber`) or whose loop
  types do not settle does not fit: by default it runs at execution, asked for explicitly it is refused with a hint
  to `'execute'`.
- **More than one statement, `run := 'bind'`**: the plan runs while the call is bound, on a connection of its own, and
  its result is handed to the calling statement with Fabricator's `publish()` (`fabricator_scan('<token>')`, §5.3).
  It runs for every bind, `EXPLAIN` included.

Host work happens on pinned host connections (`IHostQuery.OpenConnection`, inheriting the caller's settings and
search path) and is eager in `Execute`, as Fabricator requires of a plugin; a connection lives as long as its result
stream or publication (it is reference-counted). The plan runs through rung 7's `PlanRunner` with `ConnectionHost`,
an `ISqlHost` over the connection.

`logica_run` compiles with **persistent materialisation** and runs the plan on such a connection when the `CALL`
executes. What it writes is committed by the host connection and visible from the next statement.

**DuckDB's functions** (U2, `docs/duckdb-functions.md`): a program may call what the database has, its macros and its
loaded extensions' functions included. At bind the adapter reads `duckdb_functions()` on a host connection (about
20 ms) and compiles the program for those functions, every rule at once, keeping each question the compiler asked
(`DuckDbCatalog.Recording`). A later bind of the same program reads them again only where a question went beyond
DuckDB 2.0.1's own functions (a name DuckDB lacks, such as an external table's, or a macro's or an extension's), and
compiles again if an answer changed: a macro created after a call is seen by the next. A program that only uses
Logica's functions, its own predicates and DuckDB's built-ins binds again in a millisecond or two.

## Building and deploying

`src/Logicanet.Fabricator` targets `net10.0;net11.0`; the host's payload decides which loads (the `release-v2` build is
self-contained .NET 10; Fabricator's framework-dependent `net8.0` payload is not supported, decision of 2026-12-13).
It references `Fabricator.Abstractions.dll` from the host's managed payload (`FabricatorPayloadDir`, default
`../fabricator-extension/build/release-v2/extension/fabricator/fabricator/` beside this repository) and Apache.Arrow
23.0.0, the host's, neither copied (§1.2, §6). The build writes, per framework,
`bin/<configuration>/Logicanet.Fabricator.<framework>.plugin.zip`: the manifest `fabricator-plugin.json` and the
assemblies under `any/`, which `fabricator_install_plugin()` installs into a plugin root (the functions appear at the
next start). During development a plugin directory may point at the build output:

```
$env:FABRICATOR_MANAGED_DIR = "D:/repos/fabricator-extension/build/release-v2/extension/fabricator/fabricator"
$env:FABRICATOR_PLUGIN_DIR  = "D:/repos/logicanet/src/Logicanet.Fabricator/bin/Debug/net10.0"
D:/repos/fabricator-extension/build/release-v2/duckdb.exe
```

## How it is checked

`test/Logicanet.Fabricator.Tests` runs DuckDB 2.0.1 with Fabricator as its command line, one process per script,
with the adapter's build output as the plugin directory (skipped where there is no Fabricator build;
`FABRICATOR_BUILD` names another).

- **`CorpusTests`**: every goal the reference runs on DuckDB (the results oracle; volatile goals and those whose two
  runs differ left out), through `logica` with `run := 'execute'`, `run := 'bind'` and, where the plan fits one
  statement, `run := 'statement'`, against rung 7's plan run
  directly through DuckDB.NET: the same rows, as DuckDB's JSON of each row. Rung 7's rows are the reference's
  (`docs/sql.md`), so the adapter's are too. All 351 programs agree, about 3.5 minutes.
- **`AdapterTests`**: one SELECT replaces the call (`EXPLAIN`); a loop runs at execution and at bind with the same
  rows; `EXPLAIN` of a loop runs nothing; reading leaves no table or schema behind; `CALL logica_run` keeps the
  `@Ground` table and drops the loop state; flags as STRUCT and MAP and an undeclared one; a file with an import
  beside it; a view over a call; the database's macros and table macros, one created after a first call included,
  and a temporary macro that is not seen; `parser := 'grammar'` in every run mode (the generated `logica_execute` call
  carries it), in `logica_run`, its errors with line and column, an unknown parser; the plugin archive installs and works from the next start; errors name
  what is wrong without terminal colours. The install test is skipped where Windows refuses to load the freshly
  installed, unsigned assemblies from the temporary plugin root ("the file contains a virus or potentially unwanted
  software", 0x800700E1), an antivirus policy, not worked around; on 2026-12-14 it ran through on this machine, and
  its expectation of the install's detail was corrected (Fabricator notes that global functions appear at the next
  start).

- **`ExtensionTests`** (F9): the reference's three integration tests that need its example extensions,
  `duckdb_timeline_test.l`, `duckdb_tkp_test.l` and `duckdb_tkp_parity_test.l`, give their golden files' rows in every
  run mode; so do the reference's example programs without a golden file (two of timeline, the values their comments
  name; one of TKP, exact probabilities) and the examples of `docs/extensions.md`; a program that learns with
  `@NeuralTarget` is an error; the functions are there by the reference's names, NULL in gives NULL out.

The corpus run found one gap, fixed: a program reading its own stored table under another name in temporary mode.

```
dotnet test --project test/Logicanet.Fabricator.Tests/Logicanet.Fabricator.Tests.csproj
```

## Known limits

- Host connections read **committed** state: a `logica` call inside an open transaction does not see that
  transaction's uncommitted rows of the tables the program reads, when the plan is more than one SELECT (§3.2). A
  plan that is one SELECT is bound in the calling statement and sees them.
- `run := 'bind'` runs the plan on every bind (EXPLAIN, DESCRIBE, each use of a view); `run := 'execute'` runs the
  plan's statements once at bind without rows, to learn the result's shape.
- Rows of a plan of more than one SELECT cross the boundary twice (out of the host connection, into the calling
  statement) and the producer is read serially (§3.3, §5.2); there is no pushdown into it.
- `logica_run` is not part of the caller's transaction: what it writes stays even if the caller rolls back.
- Imports are read from the file system of the DuckDB process, not through DuckDB's file system (no `s3://`).
- A **temporary macro** (`CREATE TEMP MACRO`) lives in the caller's connection alone; the host connection that reads
  `duckdb_functions()` does not see it, so a program cannot call it.
- A program that reads a table of the database, or calls a macro, reads `duckdb_functions()` at every bind (about
  20 ms), since a macro created under that name would change its meaning.
- F1, F2, U2 and F9 (`docs/extensions.md`) are built; the adapter items of the review are done.
