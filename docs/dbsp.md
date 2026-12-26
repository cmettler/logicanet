# Logica on DbspNet: `Logicanet.Compiler.Dbsp`

Step 5 of report 13 (`docs/analysis/13-dbspnet.md` §5; decision of 2026-12-17 in `CLAUDE.md`): a goal of a Logica
program as a DbspNet program, so that DbspNet (extended for Logica on the branch `recursion-correctness` of the fork
[cmettler/dbsp-net](https://github.com/cmettler/dbsp-net), the submodule `external/dbsp-net`) maintains the goal's rows incrementally while the tables it
reads change. This page covers 5b, the plans without recursion and how they are checked, 5b2 and 5b3, what DbspNet
was given for them, 5c, the loops without a stop condition, and 5d, the loops with one and those of the iterative
style.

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
| `INT64`, `INT32`, `STRING`, `FLOAT8`, … (DuckDB's names of types) | not known (`STRING`, and since `525eaff` `FLOAT4`, `FLOAT8` and `FLOAT(p)`, are; `FLOAT` is a REAL under the DuckDB dialect, as in DuckDB) | `BIGINT`, `INTEGER`, `VARCHAR`, `DOUBLE`, … (`INT8` is `BIGINT`, as in DuckDB) |
| `pow` | `power` (and `pow` since 5b2) | `POWER` |
| `ORDER BY k DESC`: NULLs last (DuckDB's default) | the same under the DuckDB dialect since `1e2dec6`; before, NULLs first under DESC (PostgreSQL's) | `NULLS LAST` spelled out for `@OrderBy` (no longer needed; kept, as it says the same) |
| `true = NOT x` | `NOT` binds below `=`, as in PostgreSQL: a parse error | `(NOT x)` |
| a table's name as a value: its row, a STRUCT of its columns (`T`; `struct_pack(*COLUMNS(T.* EXCLUDE (…)))` for the row after other fields) | "unknown column 'T'"; no `*COLUMNS` | `struct_pack(a := T.a, …)`, the fields in the order rung 7 types a record (rung 4's type of the row, the excepted fields left out; a row whose type is open is an error) |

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
binding cannot declare: INTEGER here, its values NULL either way.) A DECIMAL whose width still grows after the first
round, its scale kept (`S(x + 0.5)`: DbspNet types a literal by its digits, as DuckDB, since `04e6cdc`), is declared
DECIMAL(38, scale) at once: DuckDB's state widens by a digit a round, never overflowing before 38 digits and
overflowing at the same values there, so the rows are DuckDB's and only the column's type is wider. Refused by name
besides: a DECIMAL whose scale changes from round to round (DuckDB's grows with every product, its types never
settling, until it overflows; DbspNet caps the scale, its types settle, and its values would be rounded, silently), two
members whose names differ only in case (one table on DuckDB), and an error of a relation the loop reads (named as that
relation's, not the loop's). `mode: null` (unrolled) and `mode: "fixpoint"` (one recursive CTE) are no loops of the
plan and print as any other view.

**A loop with a stop condition** (`stop:`, `stop_cadence:`) **or of the iterative style** (`mode: "iterative"`, two
tables per member taking turns) (5d) is the same block, with the rule of `Fixpoint.Run` written as data (decision of
2026-12-17). The block cannot leave a binding alone, so each binding says when it changes:

- control bindings of one row, `logicanet_control_<Main>_<j>`, one before each step and one after the last: the round
  `t` (0 while the states take their initial values, then 1, 2, …), whether the stop is latched, whether the stop
  relation has a row as its last writer left it (`stop_rows`), and for each step whether it has left the loop (`d<j>`);
- the first starts a round from the last: round 0 the first time, then the next round, unless every step has left;
- each step's binding is its initial value in round 0 (the prelude's, cast to the binding's types, or empty), its
  query while it is in the loop, its own previous value once it has left, chosen by a gate binding before it,
  `logicanet_gate_<Main>_<j>`: three flags of the control row (at the start, running, kept), which change at most three
  times. Joined with the control row itself, which changes every round, a step cost DbspNet's nested circuit in each
  round the rounds so far until its join read the other side as it stands (DbspNet `becfcef`, below): quadratic in
  the rounds, 16.5 s for a counter of 2,000 rounds where the gate took 0.17 s. Since then the control row costs a
  join one row a round, and the gate saves a constant; for the same reason the stop is read as `COUNT(*) > 0`, a
  value that changes when the answer does, not with the stop relation's size;
- the control binding after a step applies the rule to its run: after its t-th run the step leaves if t reaches the
  loop's rounds, or if t is a multiple of the cadence and the stop is latched or the stop relation has a row (which
  latches it). A negative cadence is its absolute value, as `Fixpoint.Run`'s remainder makes it; 0 is an error (it
  divides by it). Once every step has left no binding changes and the block ends there; its `RETURN AT RECURSION
  LIMIT` (the loop's rounds, at most 10^9, plus three: round 0 and the rounds that change nothing) is a guard only.
  The rounds are the depth for the diamond style; for the iterative style fewer, two levels a round after the
  prelude's.

The iterative style computes its first levels before the loop, as tables the loop then writes: on DbspNet those are
views named `logicanet_initial_<table>`, which the steps' round 0 reads; the round is the two levels' steps. The
states' types are the initial values' where there are any, the others typed by their steps as above.

An error, with the reason: a loop whose round runs a member twice (a `stop:` that names the main predicate: the
reference's round is then [main, stop], and rung 7's plan has one statement for the member), a setup DbspNet has no counterpart of
(`ATTACH`/`DETACH`, `LOAD`, the sequence of `UniqueNumber`, a macro of `@CompileAsUdf`), a table of the database
without column types; and what a program that gives the same rows for the same input cannot have: `Rand`,
`CurrentTimestamp`, `UniqueNumber`, `ReadFile` (DuckDB's `read_text` reads a file, no input of the program).
`Fingerprint` and the functions built on it (`NaturalHash`, `UniformHash`, `NormalHash`) were refused too until
DbspNet computed DuckDB's hash (below).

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
- **`IncrementalTests`**: each predicate made only of facts (clauses without a body that read no predicate of the
  program: `B() = A() + 1` stays a rule) becomes a table of the database: its facts leave the
  program, its columns get DbspNet's types of the facts, rung 4 gets the signature the facts had as the table's
  types (`docs/types.md`, tables with given types: without them the columns are unknown, as in the reference, and a
  rule that needs them, `[a, b]` of two columns, does not compile), and random steps insert and delete them (at most
  as many copies as the program had). For a goal with a loop the later steps also insert and delete rows the program
  never had, each column a value the column has (new edges between known nodes lengthen paths and close cycles), so that
  the data can grow past the loop's bound (a loop of depth 20 or 50 over a few nodes it does not reach); not for the
  others, where such rows make ties SQL leaves open (an ArgMin's, a phone of two) that DuckDB and DbspNet break
  otherwise. After every step of five, DbspNet's view of each goal against
  rung 7's rows of the same changed program over the tables as they stand. Both lowerings read one program, so they
  must give one result. No corpus program with `stop:` has facts, so five programs of its own (`AStopMovesWithTheFacts`)
  have stops that come sooner, later or not at all as edges come and go over ten steps: a transitive closure that stops
  at four paths (cadence 1 and 3, and the iterative style), distances, and the latch with its threshold a table.
- **`DbspCompilerTests`**: one construct each, loops included (a depth that cuts paths, `-1` over a cycle, a round's
  order, an aggregate in a loop, three members); checked by hand that they fail with the limit one more, the bindings
  in reverse order, `-1` given a limit or a member's tag wrong. The loops of 5d: a stop (at `-1` and at a depth it
  comes before), a cadence, a stop that never comes, the latch (a member before the stop sees its row and leaves, the
  stop, empty again, leaves with it), a negative cadence, the iterative style with three members and with a stop;
  checked by hand that they fail with the cadence ignored, the latch ignored, the stop relation's rows never looked
  at, the initial values ignored, the depth one more, or a step's value lost once it has left (and the incremental
  ones with the cadence, the latch, the stop relation's rows or the stop ignored, or a step's value lost).
- Each goal's outcome is checked against a committed ledger, `test/Logicanet.Dbsp.Tests/Expected/goals.tsv` and
  `incremental.tsv` (`LOGICANET_WRITE_DBSP=1` rewrites them): a goal that starts or stops working on DbspNet shows
  in the diff. `LOGICANET_DBSP_DUMP=<folder>` writes the program of each goal that is not "ok".
- Outcomes besides "ok": "ok, -0.0 as 0.0" (DbspNet does not tell them apart, as Feldera does not: row equality makes
  them one value; SQL's `=` does not either), "ok, lists in another order" (a list aggregated without an order: SQL
  leaves the order open, DuckDB keeps the input's, DbspNet's `LIST` sorts by value), "ok, doubles equal to 12 digits"
  (DuckDB sums a DOUBLE in the order it reads the rows, DbspNet exactly), "logicanet: …", "dbspnet <exception>: …",
  "rows: …", "skipped: …" (incremental: the changed program or its plan does not compile).

## Where it stands

After step 5d (the loops with a stop condition or of the iterative style, on DbspNet's branch `recursion-correctness`
as 5b3 left it: 5c and 5d needed nothing new of DbspNet; the same since the branch's nested join reads the other side
as it stands and the branch is rebased onto upstream `efce715`), and since DbspNet computes DuckDB's hash (`964d651`,
below) and multiplies DECIMALs with DuckDB's scale (`55fc1c3`), of the **641** goals the oracle runs reproducibly (`Expected/goals.tsv`):

| outcome | goals |
|---|---|
| the rows of rung 7 | 618, and 9 more with a list in another order, 4 with doubles equal to 12 digits (`sqlite_pagerank`'s sums, `neural_hash_functions`' means and variance: DuckDB sums a DOUBLE in the order it reads the rows), 1 with -0.0 as 0.0 |
| the rows of rung 7 but a text concatenated in another order (below) | 2 |
| refused by Logicanet: `ReadFile` (3), `ATTACH`/`DETACH` in the setup (3), a table of the database without types (1) | 7 |

Every goal with a loop gives rung 7's rows, but two of `ticket.l`, refused for its setup (`DETACH`): the 79 of the
diamond style without a stop condition (of depths 2 to 1000 and `-1`, one to six members, aggregates, negation and
combines in the steps), the 4 with a stop condition and the 17 of the iterative style.

Known limits of the loops on DbspNet, found by the inversion reviews of 5c and 5d and not fixed here:

- A member with `@OrderBy` and `@Limit` (in a loop of the iterative style its levels inherit them): DbspNet refuses an
  `ORDER BY … LIMIT` that reads the recursion, an error, not a wrong value.

The review of 5c also found a loop of thousands of rounds quadratic in its rounds on DbspNet: `C() Max= C() + 1 :- C()
< n; C() Max= C();` took 0.5 s for 500 rounds, 6 s for 2,000 and 164 s for 10,000. `C() < n` joins the state with
itself, a row replaced in every round, and DbspNet's nested join read, for each change, every update its key had in
the step. Fixed in DbspNet (`becfcef`, decided with the user 2026-12-19): the join reads the other side as it stands,
a part that retracts rows summed, and meets an earlier step's updates once. Through Logicanet the same loop now takes
130 ms for 500 rounds, 164 ms for 2,000 and 383 ms for 10,000 (compile included), and the closure of 200 nodes with a
stop 2.5 s, where it took 4.6 s; the closures of DbspNet's own cost table are unchanged.

It also found a `SUM` of integers in a loop overflowing on DbspNet where DuckDB answers: DuckDB sums an INTEGER or a
BIGINT into a HUGEINT (128 bits), DbspNet summed into a BIGINT, and a loop easily passes 2^63 (counting paths). DbspNet
now has DuckDB's HUGEINT (`416820a`, decided with the user 2026-12-19; DbspNet's `docs/design-hugeint.md`): under its DuckDB
dialect a SUM of integers and an integer literal past BIGINT are HUGEINTs, as in DuckDB, and the loops' binding types
asked of DbspNet say HUGEINT. `DbspCompilerTests` checks a loop whose sum reaches 2^72 − 1; no corpus goal passes 2^63,
so the ledgers are unchanged.

DbspNet also has DuckDB's lambdas now (`4639d9f`, decided with the user 2026-12-19; DbspNet's `docs/design-lambdas.md`):
`list_transform`, `list_filter`, `list_reduce` and `invoke` under all their names, list comprehensions, and closures over
the row's columns and outer parameters. So `++=` is DuckDB's own fold on DbspNet too, `list_reduce(list(x), lambda a,
b: a || b)`, whatever its argument's type, and `duckdb_plusplus_agg_test` passes incrementally (287). With them DbspNet's
`AND` and `OR` read their right operand only where the left does not decide, on every path, so a guard such as
`len(l) > 0 AND …` works as in DuckDB.

DbspNet has DuckDB's other list functions too (`c36932a`, decided with the user 2026-12-19; DbspNet's
`docs/design-list-functions.md`): the list aggregates (`list_aggregate` and the `list_<agg>` macros) and the structural
ones (`list_zip`, `list_select`, `list_where`, `list_grade_up`, `list_resize`, `list_intersect`, `list_unique`,
`list_has_all`, `repeat`, the scalar `generate_series`, …). With them DbspNet's DECIMAL to DOUBLE casts are correctly
rounded, and under its DuckDB dialect TIME, INTERVAL and REAL are written as DuckDB writes them. No corpus goal's outcome
changed.

Under its DuckDB dialect DbspNet now also sums a DECIMAL(p,s) into a DECIMAL(38,s) and averages a DECIMAL into a DOUBLE
with DuckDB's digits (`2108bc1`), and divides as DuckDB (`a6c4eb4`): `/` is a floating-point quotient also of integers
(`1/4` is 0.25), `//` the integer one. So Logicanet no longer prints `x / y` as `CAST(x AS DOUBLE) / y` for DbspNet; the
template is DuckDB's. No corpus goal's outcome changed.

DbspNet computes DuckDB's `hash` bit for bit under its DuckDB dialect (`964d651`, with a package of fixes; DbspNet's
`docs/design-hugeint.md`), its UBIGINT a HUGEINT holding the unsigned value. So Logicanet no longer
refuses `Fingerprint`, `NaturalHash`, `UniformHash`, `NormalHash` and DuckDB's `hash` by name on DbspNet: 9 goals more
give rung 7's rows (two of them once DbspNet kept a DECIMAL product's scale as DuckDB, `55fc1c3`: it cut
`NormalHash`'s `2.0 * 3.141592653589793` to six places), among them `duckdb_diamond_tc_test`'s, whose stop compares a list of the closure's rows with the
round before. A table's row read as a value (DuckDB's `T`, a STRUCT of its columns) is spelled out for DbspNet (the
table above): it was never reached before, the goals that use it being refused for their hashes. The review of that
package brought more of DuckDB's types and values to DbspNet's DuckDB dialect (`d16a480`: `DATE - DATE` a BIGINT of
days, `DATE ± INTEGER` a DATE, `DECIMAL` without precision DECIMAL(18,3), the integer types of `length` and
`list_position`, ROUND/FLOOR/CEIL of a DECIMAL, the common type of two DECIMALs without losing digits, range checks
inside LIST and STRUCT casts, LIST and STRUCT as text); no corpus goal's outcome changed. Nor did one with `04e6cdc`
(DuckDB's AVG decision through casts and correlated subqueries, DuckDB's common type of DECIMALs in COALESCE, CASE and
UNION, a literal typed by its digits there), which made a loop's DECIMAL widen by a digit a round as on DuckDB: declared
DECIMAL(38, scale) since (above). Nor with `de325f2`, after which a struct's field keeps the case of its name as on
DuckDB, so a row with a capitalised column (`T(Ab: 1, ..)`) has DuckDB's text and `Fingerprint` on DbspNet too. Nor
with `6b40754` (the review of `de325f2`: plan sharing of structs whose names differ in case, DuckDB's common DECIMAL
type of every set operation's branch, DuckDB's column order of `JOIN … USING`). Nor with `7d4086d` (upstream's `main`
merged in, AND and OR guarding their right operand only where it may raise, the test-time work that keeps DbspNet's CI
within upstream's limit). Nor with `525eaff` (DuckDB's defaults under the DuckDB dialect: NULLs last in both directions,
text beside a number in an equality, an `IN` list or beside a string literal cast to the number's type, `FLOAT` a REAL).
Nor with `748edfb` (upstream's `main` up to `8902a295`, trampolines and Flummi, errors of an expression counted by the weight
of its row).

The review also found, and 5c fixed: a member's columns named as DbspNet's keywords (`first`, `key`, `date`) unquoted
in the block; `-1` failing after 10,000 rounds; the DECIMAL rounding above; an error of an earlier relation blamed on
the loop; members differing in case; the incremental tests' random steps changing from run to run (the facts' order
was a hash set's).

The inversion review of 5d (an independent agent, 182 probes against rung 7 over depths, cadences, thresholds,
members and styles, and seven programs incrementally over eight to ten steps each) found no wrong rows; it found, and
5d fixed: every gated loop quadratic in its rounds (the gate above; a counter of 2,000 rounds from 16.5 s to 0.17 s, a
closure of 200 nodes and rounds from 22.5 s to 4.6 s, as without a stop), `stop:` naming the main predicate an
exception rather than an error, a negative cadence taken as 1 and 0 as 1 (rung 7 divides by it), no incremental test
of a stop that moves with the data. It also found in rung 6 and 7, outside 5d and left for them: a round [main, stop]
whose second step rung 7 takes for a level of the prelude (it runs the member once a round, the reference twice, and
forgets the stop's rows), two loops whose main predicates differ only in case (a duplicate CTE on DuckDB), and
`ignition: 3` failing in rung 6.

Incrementally (`Expected/incremental.tsv`): **321** goals keep rung 7's rows through five random steps of their
facts, the data growing for the goals with a loop (among them `psql_graph_coloring_test`'s iterative loop, and
`duckdb_diamond_tc_test`'s closure of a graph made by `NaturalHash`, its stop a comparison of the closure with the
round before); the others are skipped, for a function Logicanet refuses (3: `ReadFile`) or a setup DbspNet has no counterpart of (3, `ticket.l`'s `DETACH`). 5c counted 295: it took bodiless rules for facts
(`B() = A() + 1`, `A() Max= C() + 1`), so that some programs without facts were checked with a rule made a table;
they are no longer listed, and a program without goals or facts is checked to have no lines. Until rung 4 took the
column types of tables (2026-12-20, `docs/types.md`), 25 goals of 11 programs were skipped for types that rung 4 found
only in the facts: a table's columns are unknown to it, as to the reference, so a list of them could not be printed
("Type is needed, but not determined for [a, b]", also `[target]`, `[phone]`, `[Edge(a, b)]`, `[{z:}]`). Given the
signatures the facts had, all 25 give rung 7's rows on DbspNet through the five steps (the win-move games, among them
`duckdb_smoothed_winmove_test` with its loop, the reachability and path explanation programs, the outer joins,
`psql_flow_test`, the record combines); nothing in the lowering or in DbspNet needed a change for them.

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

and Logicanet printed `++=` without a lambda (by its argument's type, `string_agg` or `flatten(list(…))`, refused when
the type was not known; since DbspNet has DuckDB's lambdas, below, it prints DuckDB's fold) and refuses `ReadFile`,
`UniqueNumber`, `Rand` and `CurrentTimestamp` by name, and DuckDB's volatile functions and its clock called by name (U2:
`now()` would be DbspNet's logical clock, another value); `Fingerprint` and DuckDB's `hash` by name too, until DbspNet
computed DuckDB's hash.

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

`test/Logicanet.Dbsp.Tests` references `DbspNet.Sql` from `DbspNetRoot`, by default the submodule `external/dbsp-net`
(`git submodule update --init`), pinned to the commit the ledgers in `Expected/` were made with; `DbspNetRoot` set in
the environment or in a git-ignored `Directory.Build.local.props` points the tests at another checkout, such as one
under development. DbspNet targets `net10.0`, and the tests run on both runtimes. The compiler itself references no
DbspNet.
