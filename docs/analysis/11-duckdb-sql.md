# 11 — DuckDB SQL, the execution plan and results: towards rung 7

Source: `D:\repos\logica` at `dd47d3089332cceaec2168a5497b08e6386d307a`. Paths are relative to that root, line numbers
from that commit. Runs: Python 3.12.12 (`-X utf8 -B`) with duckdb 1.5.2 for the reference; the DuckDB 2.0.1 CLI
(`D:\repos\fabricator-extension\build\release-v2\duckdb.exe -no-agent`) for claims about DuckDB 2.0.1; two C# hosts
on DuckDB 2.0.1 (DuckDB.NET 2.0.1-preview.1; Teal, branch `v2.0-cyanoptera`, with the stock library
`.ref\libduckdb-2.0.1\duckdb.dll`). `logica.py` is not started; the probes import `parser_py.parse`,
`compiler.universe` and `common.concertina_lib` with `readline` stubbed. Nothing was written inside `D:\repos`
(`git status` of the reference and of the Teal repository show only a `.vscode/` folder dated 2026-12-13, before this
work). The probes are in `probes/sql/` (`out/`, `progs/`; the C# host prototypes, sources only, in `hosts/`;
the oracle's logs and summary in `out-oracle/`); the oracle is `tools/reference/dump_results.py` with
`tools/reference/resultlib.py`, which write `artifacts/reference/results/` and, with `--goals own`,
`artifacts/reference/results-own/` (generated, not committed); §10 lists the files. Paths like `probes/out/…` below are
relative to `probes/sql/`, `out/results/…` to `artifacts/reference/results/`.

Legend: **[V: file]** verified by running, the file holds the evidence; **[R]** read from the source only.
"1.5.2" is the Python client, "2.0.1" the CLI, unless a C# host is named.

Earlier reports are not repeated: the dialect table is in 02 §4–§5, Concertina in 03 §1 and 10 §4, the plan and the
loop's rule in 10 §4–§6. This report adds what rung 7 needs: which printings are semantics, what a statement and a
plan need, how a host runs them, how results are compared, and a design.

---

## 0. Findings that shape the port

1. **Number literals are printed as written, and DuckDB types them: that is semantics.** `1` is an INTEGER (32 bit,
   overflow is an error), `2.50` a DECIMAL(3,2), `1e3` a DOUBLE, `12345678901234567890` a HUGEINT. `0.1 + 0.2 = 0.3`
   is true, `7 / 2` is 3.5, `2147483647 + 1` fails. A list literal is cast (`[1, 2]::double[]`), so its elements are
   DOUBLE and print `1.0`; a record literal is not cast, unless it is an element of a list
   **[V: `probes/out/e1_literals.txt`, `probes/out/sem_numbers.txt`]**. Logicanet must print literals and these casts
   exactly so; every other choice changes rows or their types.
2. **The decoration of a combine is needed.** DuckDB binds an aggregate whose arguments are all outer columns to the
   outer query: `(SELECT SUM(t.a) FROM u)` is a Binder Error, the reference's
   `SUM(CASE WHEN x.unnested_pod = 0 THEN t.a ELSE NULL END)` over `unnest([0])` gives the sum per outer row, on 1.5.2
   and on 2.0.1 **[V: `probes/out/sem_statements.txt`]**. Report 10 §6.2 called it the identity; it is the identity on
   values and a pin on scope. Rung 7 prints it (or another pin) for every combine.
3. **Record type names are not observable.** A value cast to `logicarecord897399178` has the type
   `STRUCT(a DOUBLE, b VARCHAR)` in a result, in `typeof` and in DESCRIBE **[V: `probes/out/sem_values.txt`]**. With
   every named type replaced by its `STRUCT(…)` text and the type DDL removed, every runnable corpus plan gives the same
   rows on 2.0.1 **[V: `out/dump_results.log`, column `inline`]**. So rung 7 needs no `CREATE TYPE`: a statement is
   self-contained, which a `bind_replace` generator requires (05).
4. **The type of a loop's empty initial state is semantics.** The reference prints sample literals (`0 AS col0`) with
   `WHERE (1 = 0)`. With `CAST(NULL AS DOUBLE)` instead, the type rung 4 gives a `Num`, the transitive closure of
   integers comes back as `DOUBLE` (`1.0`) **[V: `probes/out/portal_type.txt`]**: the first step unites the state with
   its other rules and the union's type sticks.
5. **DuckDB 1.5.2 and 2.0.1 give the same rows for the corpus**, with one exception: `++=` prints a lambda with an
   arrow, which 2.0.1 rejects. Of 98 runnable `Test` goals and 22 DuckDB goldens, 2.0.1 returns the same rows for
   all whose two runs on 1.5.2 agree, except `duckdb_plusplus_agg_test` (twice: corpus and golden)
   **[V: `out/dump_results.log`]**. Outside the corpus three more differences were found: `x % 0` is NULL on 1.5.2 and
   an error on 2.0.1; `LN(0)` is an error on 1.5.2 and `-Infinity` on 2.0.1; `Unique` returns structs on 1.5.2 and
   values on 2.0.1 **[V: `probes/out/sem_numbers.txt`, `probes/out/functions.txt`]**.
6. **Ten built-ins are broken on DuckDB in the reference**: `Sort`, `Median`, `DateAddDay`, `DateDiffDay`,
   `SomeValue`, `RangeOf`, `TimestampAddDays`, `PrintToConsole`, `@CompileAsUdf`, and on 2.0.1 `++=`; `Unique` is
   wrong on 1.5.2. `Range(x)` fails for an `x` taken from a list literal (a DOUBLE). A record with positional fields
   prints `{0: …}`; field names and table aliases that are keywords are not quoted. 159 of the 259 "bulk" function
   names do not exist in DuckDB **[V: `probes/out/functions.txt`, `probes/out/bulk_functions.txt`]** (§7).
7. **A plan runs on any host with three calls**: execute a statement, ask one flag, read the goal's rows. A C# prototype of the loop's
   rule (10 §4.3) ran the reference's own SQL for all 120 goals on DuckDB 2.0.1 through DuckDB.NET and through Teal
   and got the oracle's rows for every deterministic goal but the lambda case and one host error (4,660 statements;
   17 s and 12 s) **[V: `hosts/run.txt`]**. The stop relation is read by a query; no file.
8. **The results oracle exists as a prototype** (`dump_results.py`, §5): header, DuckDB column types and rows as JSON,
   two runs, plus the reference's plan. `Test` goals: 178 programs, **98 run**, 15 fail in DuckDB, 13 need Clingo, 37
   are Python plans, 15 do not compile. Goldens: **22 of 22** DuckDB goldens reproduce byte for byte from the fetched
   rows. Second run: 88 identical, 6 in another order, 2 with another order inside lists, 2 different.
9. **Proposed rung 7** (§6): a small SQL tree (15 expression nodes, 4 query nodes, 9 statements), a printer that
   quotes names and parenthesises operands, record types inline, an `ExecutionPlan` of setup, statements and loops,
   and a three-method host interface. Result column names (`col0`, `logica_value`, `atom`, field names) and the
   tables of `@Ground` are the only names that must equal the reference's.

---

## 1. Expressions

`QL.ConvertToSql` (`compiler/expr_translate.py:555-760`) returns text. Its order: variable (`559-562`), literal
(`565-586`), call (`588-680`: analytic `591-592`, `SqlExpr` `593-594`, `TypeRepr` `595-596`, `Cast`/`TryCast`
`597-625`, `FlagValue` `627-642`, built-in functions `643-659`, UDFs `661-674`, infix operators `676-680`),
subscript (`682-701`), record (`703-726`), combine (`728-746`), implication (`749-751`). The function table is the
BigQuery base (`35-78`), the 269 bulk functions (`180-206`), then the dialect's overrides
(`compiler/dialects.py:468-492`); the operator table is `79-98` with the dialect's `497-502`.

Every example below is the reference's output, run on both engines **[V: `probes/out/functions.txt`,
`probes/out/e1_literals.txt`]** unless marked.

### 1.1 Literals

| Logica | printed | DuckDB type | source |
|---|---|---|---|
| `1`, `-3` | `1`, `-3` | INTEGER | `249-250` |
| `2147483648` | as written | BIGINT | |
| `12345678901234567890` | as written | HUGEINT | |
| `2.50`, `1.`, `.5` | as written | DECIMAL(3,2), DECIMAL(1,0), DECIMAL(1,1) | |
| `1e3` | as written | DOUBLE | |
| `"it's"`, `'x\ty'` | `E'it''s'`, `E'x\ty'` | VARCHAR | `252-259` |
| `true`, `false`, `null` | as written | BOOLEAN; NULL (INTEGER in a result) | `296-300` |
| `[1, 2]` | `[1, 2]::double[]` | DOUBLE[] | `270-294`; `infer.py:775-791` |
| `["a"]`, `[true]` | `[E'a']::text[]`, `[true]::bool[]` | VARCHAR[], BOOLEAN[] | |
| `[{a: 1, b: "x"}]` | `[{a: 1, b: E'x'}]::logicarecord897399178[]` | STRUCT(a DOUBLE, b VARCHAR)[] | |
| `{a: 1, b: {c: "x"}}` | `{a: 1, b: {c: E'x'}}` | STRUCT(a INTEGER, b STRUCT(c VARCHAR)) | `418-423` |
| a predicate `P` | `'predicate_name:P'` | VARCHAR | `dialects.py:51-52` |
| `[]` typed by `~` | `[]::double[]` | DOUBLE[] | |

- **Strings.** A double-quoted Logica string is raw: `"a\nb"` is four characters (backslash, n), printed
  `E'a\\nb'`; a single-quoted one is evaluated by Python, so `'a\nb'` holds a line feed, printed `E'a\nb'`
  (`LENGTH` 4 and 3) **[V: `probes/out/e1_literals.txt`]**. `E'…'` with every backslash doubled equals the plain
  literal `'…'` with the characters themselves **[V: `probes/out/sem_values.txt`, "E strings"]**: the form is text.
- **Numbers.** Arithmetic follows DuckDB's types: INTEGER overflow is an error (`100000 * 100000`), DECIMAL
  arithmetic is exact (`0.1 + 0.2` is `0.3`), a DECIMAL product can overflow DECIMAL(38), and a recursion that
  multiplies a DECIMAL each round ends in a cast error (`psql_game_test.l` forced to DuckDB: "Could not cast value 1
  to DECIMAL(38,38)") **[V: `probes/out/sem_numbers.txt`, `probes/out/psql_game_test.txt`]**. `SUM` of integers is a
  HUGEINT, of DOUBLEs a DOUBLE.
- **Lists.** The element type is mandatory ("Type is needed, but not determined", `285-288`) and comes from rung 4:
  `Num` is `double`, `Str` `text`, `Bool` `bool`, `Time` `timestamp`, a record its type name, a list `…[]`
  (`infer.py:775-791`). Lists of lists are a type error **[V: `probes/out/e1_list_of_lists.txt`]**.
- **Records.** Keys are printed bare: a positional field prints `{0: …}`, which DuckDB rejects (S12); a keyword
  (`from`) is a parse error (S13). A record is cast only by `Cast(r, {…})`: `(r::logicarecord519552277)`.

### 1.2 Operators

Every infix result is wrapped in parentheses (`678-679`); the arithmetic templates parenthesise their operands
again. Precedence is decided by the parser (01); the printer never relies on SQL precedence.

| Logica | printed | result |
|---|---|---|
| `1 + 2 * 3` | `((1) + (((2) * (3))))` | 7, INTEGER |
| `2 * 3 / 4` | `((2) * (((3) / (4))))` | 1.5: the parser's `a * (b / c)`; `/` is always DOUBLE |
| `7 / 2`, `6 / 3`, `1 / 0` | `((7) / (2))` … | 3.5, 2.0, Infinity (both versions) |
| `7 % 3`, `7.5 % 2` | `((7) % (3))` | 1; 1.5 DECIMAL. `x % 0`: NULL on 1.5.2, error on 2.0.1 |
| `-7 % 3` | `- ((7) % (3))` | −1 (the parser's reading) |
| `2 ^ 10`, `2 ^ 3 ^ 2` | `(POW(2, 10))`, `(POW((POW(2, 3)), 2))` | 1024.0, 64.0: always DOUBLE |
| `"a" ++ "b"`, `[1] ++ [2]` | `((E'a') \|\| (E'b'))` | `ab`; a NULL operand gives NULL |
| `==`, `!=`, `<`, `<=`, `>`, `>=` | `(a = b)` … | `null == null` is NULL |
| `a && b`, `a \|\| b`, `!a` | `(a AND b)`, `(a OR b)`, `NOT a` | three-valued |
| `-x` | `- x` | |
| `x in l` as a value | `(list_contains(l, x))` | false when absent, also with NULL elements; NULL for a NULL `x` or list |
| `x is null`, `x is not null`, `IsNull(x)` | `(x IS null)`, `(x IS NOT null)`, `(x IS NULL)` | |
| `a -> b` | `{arg: a, value: b}` (library) | STRUCT(arg, "value") |

### 1.3 `if`, subscripts, records

| Logica | printed | note |
|---|---|---|
| `if c then x else if d then y else z` | `CASE WHEN c THEN x WHEN d THEN y ELSE z END` | no parentheses (`451-460`) |
| `(if c then {p: 1, q: "y"} else {p: 2, q: "n"}).q` | `CASE WHEN c THEN E'y' ELSE E'n' END` | the field is taken inside the branches (`SubIfStruct`, `495-530`) |
| `{p: 1, q: 2}.q` | `2` | field of a record literal (`688-692`) |
| `r.q.z` with `r` eliminated to a literal | `{z: E'deep'}.z` | DuckDB accepts it |
| `t.f`, positional | `T.f`, `T.col0` | `dialects.py:504-505`; `expr_translate.py:244-247` |
| `l[i]`, `Element(l, i)` | `array_extract(l,  CAST(i+1 AS BIGINT))` | 0-based; past the end NULL; `l[-1]` is NULL, `l[-2]` the last element; works on strings **[V: `probes/out/sem_values.txt`]** |

A subscript of an `if` with a branch that is not a record literal prints `CASE … END.f` **[R]** (02 §5); the tree
printer of §6 parenthesises the record.

### 1.4 Built-in functions on DuckDB

Status on 1.5.2 / 2.0.1. "bulk" is `SNAKE_UPPER(args)` from the BigQuery catalogue.

| Logica | printed | status | source |
|---|---|---|---|
| `ToString(x)` | `CAST(x AS TEXT)` | ok: `1`, `1.5`, `0.5`, `[1.0, 2.0]`, `true` | `dialects.py:482` |
| `ToInt64(x)` | `CAST(x AS INT64)` | ok; rounds half away from zero: 1.5 → 2, 2.5 → 3 | `expr_translate.py:38` |
| `ToUInt64`, `ToFloat64` | `CAST(x AS UINT64)`, `CAST(x AS DOUBLE)` | ok | `39`; `483` |
| `Cast(x, "T")`, `TryCast` | `CAST(x AS T)`, `TRY_CAST(x AS T)` | ok; `T` is SQL text of the program | `597-625` |
| `Cast(x, {p: Num})` | `(x::logicarecord…)` | ok | `599-609` |
| `Format(f, …)` | `Printf(f, …)` | ok; `%s` with a number is an error in DuckDB | `479` |
| `Least`, `Greatest` | `LEAST(…)`, `GREATEST(…)` | ok; NULLs ignored | `480-481` |
| `Log(x)` | `LN(x)` | ok; `Log(0)`: error on 1.5.2, −Infinity on 2.0.1 | `489` |
| `Rand()` | `RANDOM()` | ok, volatile | `488` |
| `Size(l)` | `LEN(l)` | ok | `473` |
| `Range(n)` | `Range(n)` | ok for an INTEGER; **fails for a DOUBLE or DECIMAL** (S15) | `471` |
| `Join(l, s)` | `ARRAY_TO_STRING(l, s)` | ok; NULL elements skipped | `474` |
| `Concat(a, b)` | `ARRAY_CONCAT(a, b)` | lists only; a NULL list is ignored; fails for strings | `expr_translate.py:55` |
| `Like(a, p)` | `(a LIKE p)` | ok | `62` |
| `Sort(l)` | `SortList(l)` | **fails** (S1) | `477` |
| `Unique(l)` | `ARRAY(SELECT DISTINCT x FROM UNNEST(l) as x ORDER BY x)` | structs on 1.5.2, values on 2.0.1 (S7) | `69` |
| `RangeOf(l)` | `GENERATE_ARRAY(0, ARRAY_LENGTH(l) - 1)` | **fails** (S6) | `64` |
| `DateAddDay(d, n)` | `DATE(d, n \|\| ' days')` | **fails** (S3) | `484` |
| `DateDiffDay(a, b)` | `CAST(JULIANDAY(a) - JULIANDAY(b) AS INT64)` | **fails** (S4) | `485` |
| `TimestampAddDays(t, n)` | `TIMESTAMP_ADD(t, INTERVAL n DAY)` | **fails** (S8) | `68` |
| `CurrentTimestamp()` | `GET_CURRENT_TIMESTAMP()` | ok, volatile | `486` |
| `TimeAdd(t, s)` | `t + to_microseconds(cast(1000000 * s as int64))` | ok | `487` |
| bulk, working | `ABS LENGTH UPPER LOWER SUBSTR REPLACE TRIM STARTS_WITH ENDS_WITH REVERSE STRPOS SPLIT MD5 COALESCE IF IFNULL NULLIF SQRT EXP ROUND FLOOR CEIL SIGN COS SIN POW MOD REGEXP_EXTRACT REGEXP_REPLACE ERROR ARRAY_LENGTH ARRAY_TO_STRING ARRAY_CONCAT` | ok | `180-206` |
| bulk, failing | `DIV REGEXP_CONTAINS FARM_FINGERPRINT TO_JSON_STRING JSON_EXTRACT_SCALAR LOGICAL_OR PARSE_TIMESTAMP FORMAT_TIMESTAMP`; `DATE_TRUNC(t, 'day')` (argument order) | **fail** (S22) | |

Of the 259 bulk names that no built-in overrides, 98 name a function of DuckDB (both versions), 159 do not, 2 exist
only in 2.0.1 **[V: `probes/out/bulk_functions.txt`]**. The check is by name in `duckdb_functions()`: `COALESCE`,
`IFNULL` and `IF` are not listed there and work, so 159 is an upper bound; arity and argument order are not checked.

Library functions (`compiler/dialect_libraries/duckdb_library.py:17-145`), all `SqlExpr` templates or plain Logica:

| Logica | printed | status |
|---|---|---|
| `Fingerprint`, `NaturalHash` | `CAST(hash(cast(x as string)) // cast(2 as ubigint) AS INT64)` | ok; the same value on both versions |
| `UniformHash`, `NormalHash` | arithmetic over it | ok |
| `Chr(x)`, `Ord(x)` | `Chr(cast(x as integer))`, `Ord(x)` | ok |
| `ToTime(x)`, `Epoch(t)`, `TimeDiffSeconds` | `cast(x as timestamp)`, `((epoch_ns(t)) / (1000000000))`, over `a - b` | ok; DOUBLE seconds |
| `RecordAsJson(r)` | `ROW_TO_JSON(r)` | ok; JSON type, text `{"p":1,"q":[1.0,2.0]}` on both |
| `ReadFile(f)` | a scalar subquery over `read_text(f)` | ok; NULL for a missing file |
| `UniqueNumber()` | `nextval('eternal_logical_sequence')` | ok, volatile; needs the sequence |
| `MergeList` | `flatten(array_agg(e))` | ok |
| `PrintToConsole(m)` | `PrintToConsole(m)` | **fails**: no such function (S10) |
| `Clingo…`, `RunClingo…` | Python UDFs | out of scope |

### 1.5 Aggregations

An aggregated head field `f? Op= e` prints `Op`'s template over `e` in the select list of a `distinct` rule
(`rule_translate.py:67-84`). A combine `Op{e :- body}` or `x Op= (e :- body)` prints a scalar subquery
`(SELECT <agg> AS logica_value FROM … WHERE …)` (`expr_translate.py:728-746`).

| Logica | printed | result over `x in [3, 1, 2, 2]` | note |
|---|---|---|---|
| `+=`, `Sum=` | `SUM(x)` | 8.0 | HUGEINT over integers |
| `Count=`, `ExactCount=` | `COUNT(DISTINCT x)` | 3 | distinct values, not rows (`dialects.py:475`) |
| `Max=`, `Min=`, `Avg=` | `MAX`, `MIN`, `AVG` | | bulk |
| `List=` | `ARRAY_AGG(x)` | `[3.0, 1.0, 2.0, 2.0]` | **order unspecified** |
| `Set=` | `ARRAY_AGG(DISTINCT x ORDER BY x)` | `[1.0, 2.0, 3.0]` | `490` |
| `1=` | `MIN(x)` | 1.0 | "any value" is the minimum (`42`) |
| `AnyValue=` | `ANY_VALUE(x)` | 3.0 | first non-NULL |
| `ArgMin= a -> v`, `ArgMax=` | `argmin(a, v)`, `argmax(a, v)` | | **ties unspecified** (`duckdb_library.py:27-31`) |
| `ArgMaxK(a -> v, k)`, `ArgMinK` | `(array_agg(a order by v desc))[1:k]` | `[3.0, 2.0]` | ties unspecified (`33-39`) |
| `Array= a -> v` | `ARRAY_AGG(v order by a)` | | ties unspecified (`41-43`) |
| `StringAgg=` | `GROUP_CONCAT(x)` | `a,b` | **order unspecified** (`476`) |
| `++=` | `LIST_REDUCE(LIST(x), (a, b) -> a \|\| b)` | `ab` | **fails on 2.0.1** (S9) |
| `MergeList=` | `flatten(array_agg(e))` | | order unspecified |
| `Median=` | `APPROX_QUANTILES(x, 2)[OFFSET(1)]` | | **fails** (S2) |
| `SomeValue=` | `ARRAY_AGG(x IGNORE NULLS LIMIT 1)[OFFSET(0)]` | | **fails** (S5) |
| `Countif=`, `ApproxCountDistinct=` | bulk | | ok |
| `LogicalOr=`, `LogicalAnd=` | bulk | | **fail** (S22) |

- **Over nothing.** Without keys a `distinct` rule and a combine return one row: `SUM` and `ARRAY_AGG` are NULL,
  `COUNT(DISTINCT …)` is 0. With keys, no row.
- **The decoration** (`dialects.py:342-409`, `494-495`): every combine gets a variable `v in [0]` and its aggregate's
  argument becomes `MagicalEntangle(arg, v)`, printed `(CASE WHEN x_N.unnested_pod = 0 THEN arg ELSE NULL END)` with
  `(select unnest([0]::double[]) as unnested_pod) as x_N` in FROM. It is required (finding 2).
- **Negation** `~P(x)` is `((SELECT MIN((CASE WHEN x_N.unnested_pod = 0 THEN 1 ELSE NULL END)) AS logica_value FROM …
  WHERE <correlation>) IS NULL)` (`parse.py:1111-1153`). A NULL never matches: `T(null), ~U(x)` with `U(null)` keeps
  the row.
- **`GROUP BY`** repeats the select expressions' text (`rule_translate.py:565-579`); a literal key is printed
  `1 + 0` or `(E's' || '')` so that DuckDB does not read it as a position (`expr_translate.py:532-544`). Grouping by
  position gives the same rows **[V: `probes/out/sem_statements.txt`]**.

### 1.6 `SqlExpr`, `FlagValue`, functions, analytic functions

| construct | printed | note |
|---|---|---|
| `SqlExpr("lower({x}) \|\| {y}", {x: a, y: b})` | the template with the arguments' SQL in place (`426-449`) | Python `str.format`: `{{`, `}}` are braces: `SqlExpr("{{p: {x}}}", {x: 1})` is `{p: 1}` |
| `FlagValue("f")` | the flag's value as a string literal, escaped (`627-642`) | `E'v''1'` |
| `"${f}"` in a string | replaced in the finished SQL (`universe.py:1178-1195`) | a quote breaks the literal (R16; fixed at rung 6) |
| `F(x) = e` | injected at every call (rung 5) | `F(F(3))` is `((((((((3) * (2))) + (1))) * (2))) + (1))` |
| `@CompileAsUdf(F)` | `CREATE TEMP FUNCTION F(x ANY TYPE) AS (…);` before the query, calls `F(3)` (`universe.py:1055-1058`, `1142-1145`) | **fails**: BigQuery syntax (S11). `CREATE OR REPLACE TEMP MACRO F(x) AS (…)` works on both versions **[V: `probes/out/sem_more.txt`]** |
| `Aggr= CumulativeSum(x, [g], [o])` | `SUM(x) OVER (PARTITION BY g ORDER BY o ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW)` (`104-123`, `470-493`) | runs on both; the rule's keys are also grouped |
| `TypeRepr("P", "f")` | a sample literal of the type (`308-333`): `0`, `E'a'`, `true`, `CAST('2000-01-01' AS TIMESTAMP)`, `[…]`, `{…}`, `NULL` | the initial state of a loop (§2.7) |

### 1.7 What changes results, and what is text

| printing | results? | evidence |
|---|---|---|
| number literals as written | **yes**: INTEGER, DECIMAL, DOUBLE, HUGEINT; overflow; `0.1 + 0.2` | `sem_numbers` |
| `::double[]`, `::text[]`, `::<record>[]` on list literals; none on record literals | **yes**: `1.0` against `1` | `e1_literals` |
| `/` as DuckDB's `/` | **yes**: always DOUBLE; `1 / 0` is Infinity | `sem_numbers` |
| `%` | **yes**, and by version for a zero divisor | `sem_numbers` |
| `++` as `\|\|` | **yes**: NULL-propagating; `Concat` (ARRAY_CONCAT) ignores a NULL | `sem_values` |
| `in` as `list_contains` | **yes**: false, not NULL, when absent | `sem_values` |
| `l[i]` as `array_extract(l, i + 1)` | **yes**: negative and fractional indexes | `sem_values` |
| `Count` as `COUNT(DISTINCT …)`, `1=` as `MIN` | **yes** | `functions` |
| `List`, `StringAgg`, `MergeList` without an order; `ArgMin`, `Array`, `ArgMaxK` on ties | **unspecified**: 4 corpus programs differ between two runs of the reference | §5 |
| the decoration of a combine | needed to bind; identity on values | `sem_statements` |
| negation as `(…) IS NULL` | **yes** for NULL keys; equal to `NOT EXISTS` and `ANTI JOIN` (10 §6.2) | `functions` |
| sample literals of the initial state | **yes**: the result's type | `portal_type` |
| `E'…'` against `'…'` | text | `sem_values` |
| parentheses | text, while the tree is kept | |
| aliases (`x_N`, `t_N_P`), CTE names, `unnested_pod`, `UNUSED_TABLE_NAME`, `unused_singleton` | text | |
| `GROUP BY` by expression text, the literal tricks | text | `sem_statements` |
| record type names and `create type` | text | finding 3 |
| `FROM (SELECT 'singleton' as s) as unused_singleton` for a rule with constraints only | text: `SELECT … WHERE …` without FROM works | `sem_statements` |
| unnest as `(select unnest(l) as unnested_pod) as x` or `unnest(l) as x(unnested_pod)` | text: no rows for an empty or NULL list either way | `sem_statements` |
| `ORDER BY` | **yes**; NULLs last, ascending and descending | `sem_statements` |

---

## 2. Statements

### 2.1 A rule

`RuleStructure.AsSql` (`compiler/rule_translate.py:485-585`):

```
SELECT
  <expr> AS <column>, …                  -- '*' prints <alias>.*          (508-518)
FROM
  <table> AS <alias>, …, (select unnest(<list>) as unnested_pod) as x_N, …    (521-554)
WHERE
  <c1> AND
  <c2>                                    -- '~' constraints are left out  (555-564)
GROUP BY <key expression text>, …         -- only with keys                (565-583)
```

- FROM is printed only when the rule has tables, unnestings, constraints or is `distinct` (`519-520`); with none of
  the first two it is `(SELECT 'singleton' as s) as unused_singleton` (`549-550`).
- A table's text comes from `TranslateTable` (`universe.py:1480-1498`): a CTE's name, a stored table's name, a
  subquery in parentheses, or the external name; ` AS alias` unless both are equal (`537-540`).
- Unnestings come after the tables, sorted by dependency (`541-548`).
- No `SELECT DISTINCT`, no `JOIN`, no `HAVING`.

### 2.2 A predicate

`PredicateSql` (`universe.py:886-932`): one rule is the rule's SELECT; several are
`SELECT * FROM (\n r1 UNION ALL\n r2 \n) AS UNUSED_TABLE_NAME <order> <limit>` (`921-926`), columns by position
(R11). `OrderByClause` (`453-466`) prints the `@OrderBy` arguments as text, ` ORDER BY col0, col1 desc`;
`LimitClause` (`446-451`) ` LIMIT n`. A rule that reads `nil` is the marker
`/* nil */ SELECT NULL FROM (SELECT 42 AS MONAD) AS NIRVANA WHERE MONAD = 0` and is left out (`1314`, `913-915`).

DuckDB unifies the types of the branches (`1` and `2.5` give DECIMAL(11,1)) and sorts NULLs last in both
directions **[V: `probes/out/sem_statements.txt`]**.

### 2.3 WITH

`GenerateWithClauses` (`universe.py:1331-1344`): `WITH a AS (…),\nb AS (…)\n` before the statement's SELECT, in the
order the CTEs were finished (dependencies first, `1464-1470`). Never `WITH RECURSIVE`. A CTE's text may end in
`ORDER BY … LIMIT n` **[V: 10, `p6_orderlimit`]**.

### 2.4 Stored tables and COPY

`TranslateTableAttachedToFile` (`universe.py:1377-1443`):
`CREATE OR REPLACE TABLE <name> AS [WITH …] <select>;` (`CREATE TABLE` with `overwrite: false`, `1410-1415`), then
`COPY <name> TO '<file>';` with `copy_to_file` (`1419-1421`); both in one node. The name is `@Ground`'s, else
`<@Dataset>.<P>`, default `logica_home.P` (`397-418`). A table replaced from itself works, also as a temporary
table **[V: `probes/out/sem_statements.txt`, "state table"]**; every loop relies on it.

### 2.5 Setup

`Annotations.Preamble()` (`universe.py:182-222`), one multi-statement string, run before everything:

```
DETACH DATABASE IF EXISTS a; ATTACH DATABASE 'p' AS a [(TYPE SQLITE)];      -- @AttachDatabase (283-292)
create schema if not exists logica_home;                                    -- unless logica_home is attached (196-199)
drop type if exists logicarecord893574736 cascade; create type logicarecord893574736 as struct(nirvana numeric);
create sequence if not exists eternal_logical_sequence;                     -- not with motherduck: (206-210)
set threads to N;                                                           -- @Engine("duckdb", threads: N) (211-213)
LOAD '<file>.duckdb_extension';                                             -- extensions:, @Extension (214-221, 224-234)
```

then the typing preamble (`universe.py:1086-1088`, `infer.py:838-850`): for every record type of the program, the
library's included, `drop type if exists <name> cascade; create type <name> as struct(<field> <type>, …);`, shorter
definitions first (`infer.py:802-836`). The library alone contributes four to every program
**[V: `probes/out/e1_literals.txt`]**.

- The whole setup is printed for every goal, whatever the goal uses.
- `drop type … cascade` does not drop a table that has a column of the type **[V: `probes/out/sem_statements.txt`,
  "is the stored table still there?"]** (the open point of 10 §10).
- Field names in `create type` are bare except `cast` (`infer.py:803-805`): a record with a field `from` gives a
  parse error **[V: `dialects/clickhouse/shipping_funfacts_test.l` forced to DuckDB]** (S13).

### 2.6 Record types are not observable

`RecordTypeName` is `logicarecord<md5(rendered type) mod 10⁹>` (`infer.py:697-701`). The name appears in list
literal casts, in `Cast(x, {…})` and in the definitions. DuckDB resolves a `CREATE TYPE … AS STRUCT` name when it
binds: the result's type is the STRUCT, in the Python client's `types`, in DESCRIBE and in `typeof`
**[V: `probes/out/sem_values.txt`, "named type in result"]**. `resultlib.InlineTypes` rewrites a plan: every
`logicarecord<n>` becomes `STRUCT(<fields>)`, nested names expanded, and the type DDL is cut from the preamble. On
2.0.1 the rewritten plans give: 88 same, 5 other order, 2 other list order, 2 different (the four kinds as for the
unchanged plans, §5), 1 lambda error; goldens 21 same, 1 lambda error **[V: `out/dump_results.log`]**. So the names
are internal, and rung 7 can print the STRUCT type in place.

### 2.7 The initial state of a loop

The portal's rule `X_portal(f: TypeRepr("X", "f"), …) :- 1 = 0` (10 §5.1) prints

```sql
CREATE OR REPLACE TABLE logica_home.TC_portal AS SELECT
  0 AS col0,
  0 AS col1
FROM
  (SELECT 'singleton' as s) as unused_singleton
WHERE
  (1 = 0);
```

**[V: `out/results/golden/duckdb_diamond_fixpoint_tc_test.json`, `plan`]**. The sample literal of each column is
`SqlLiteralForType` (`expr_translate.py:308-327`): `Num` `0`, `Str` `E'a'`, `Bool` `true`, `Time`
`CAST('2000-01-01' AS TIMESTAMP)`, a list `[<element>]` (no cast), a record `{f: <sample>, …}` with fields sorted,
anything else `NULL`. The table has no rows, but its column types reach the first step through the union with the
member's other rules, and from there the result: with `CAST(NULL AS DOUBLE)` the goal's first column is DOUBLE, with
`CAST(NULL AS BIGINT)` BIGINT, with the reference's `0` or a bare `NULL` INTEGER
**[V: `probes/out/portal_type.txt`]**. Rung 7 prints the reference's sample literals.

### 2.8 The result: column names, and how the golden tests print values

Column names (`rule_translate.py:60-64`, `67-84`) **[V: `probes/out/s1_header.txt`]**:

| head | columns |
|---|---|
| `P(x, y: 2, zed: "z")` | `col0`, `y`, `zed` |
| `P()` | `atom`, value `yes` |
| `F(x) = e` | `col0`, `logica_value` |
| `P(k: x, n? += 1) distinct` | `k`, `n` |
| `P(order: 1, select: 2, MyCol: 3)` | `order`, `select`, `MyCol`: keywords work as aliases, case is kept |

Over the 120 goals that run: 134 positional columns, 80 named, 26 `logica_value`
**[V: `out/results`, tally in §5]**.

The golden tests print `ArtisticTable(header, rows)` (`common/sqlite3_logica.py:172-213`): a box of `+-…-+` lines,
every cell `str(value)` padded to its column's width, a row with a multi-line cell drawn between `/˙…˙\` and
`\.…./`. `str` is Python's: `None`, `True`, `1`, `1.0`, `2.50` (a `Decimal`), `[1.0, 2.0]`, `['a', 'b']`,
`{'a': 1, 'b': 'x'}`, `2020-01-02 03:04:05`. A test with `use_concertina` gets its rows from `fetchall`
(`tools/run_in_terminal.py:114-121`); the others go through pandas (`common/logica_lib.py:120-125`,
`common/logica_test.py:166-172`). For all 22 DuckDB goldens `ArtisticTable` over the fetched rows equals the golden
file, the pandas ones included **[V: `out/dump_results.log`: "as_test 22, artistic 22"]**.

Column types of the 120 results: VARCHAR 111, INTEGER 78, STRUCT 53, DOUBLE 52, BIGINT 29, BOOLEAN 10, HUGEINT 5,
DECIMAL 2 (counted inside lists and structs too); lists of DOUBLE, VARCHAR, BIGINT, INTEGER, BOOLEAN and of structs;
6 goals have a NULL, 2 a multi-line string.

---

## 3. The execution plan (7b)

### 3.1 The host loop

A plan is: setup; statements with `requires`; loops; the goal (10 §4, §6.4–§6.5). What a host does:

```
for s in setup: execute(s)
for unit in an order that respects requires (a loop is one unit; rung 6's Plan.Statements is such an order):
    a stored table:  execute(CREATE [OR REPLACE] TABLE t AS …) [; COPY …]
    a loop:          for m in members: state(m) := the typed empty relation       (§2.7)
                     Fixpoint.Run(step => { execute(step's statement);
                                            return step.WritesStop && flag(stop query) })
    the goal:        rows(SELECT …)
```

`Fixpoint.Run` of rung 6 is the rule (10 §4.3). The stop relation is read with
`SELECT count(*) > 0 FROM <stop table>` after each run of a step that writes it; the `COPY … TO '<stop file>'` is not
printed. This is what `resultlib.ModelRun` (Python) and `hosts/shared/PlanRunner.cs` (C#) do with the reference's
SQL, the COPY cut out:

| executor | host | goals | same rows as Concertina |
|---|---|---|---|
| `ModelRun` | Python client, 1.5.2 | 98 + 22 | all: 89 + 22 same, 5 other order, 2 other list order, 2 different, as the reference's own second run **[V: `out/dump_results.log`, column `model`]** |
| `ModelRun` | CLI, 2.0.1 | 98 + 22 | the same, less the lambda case (twice) **[V: column `cli`]** |
| `PlanRunner.cs` | DuckDB.NET, 2.0.1 | 120 | 113 as the oracle (107 identical, 6 in another order, none with `@OrderBy`), 4 unspecified (§5.2), 2 lambda, 1 host error (a list with a NULL) **[V: `hosts/run.txt`]** |
| `PlanRunner.cs` | Teal, 2.0.1 | 120 | 114 as the oracle (107 identical, 7 in another order), 4 unspecified, 2 lambda **[V: `hosts/run.txt`]** |

Which unordered goals come back in another order changes from run to run (5 to 7 here).

33 of the 120 goals have loops (23 + 10); the largest run is `sqlite_deep_recursion_test.l` with 2,065 node
executions. The host needs three calls: statements without rows, one BOOLEAN, rows. It needs no file system, no
temporary names from the clock and no parsing of results.

What the loop costs is in 03 §7.2: members × rounds statements, each rewriting a table. On the 120 goals: 4,660
statements in 12 s (Teal) to 17 s (DuckDB.NET), in-process, one fresh database per goal.

**Fixpoint detection.** The reference compares `ARRAY_AGG(row ORDER BY row)` of `X_before` and of the state
(§2.7's example plan); NULL for an empty relation (R4). With the rung-6 decision (every member, empty equals empty)
the comparison is, per member,
`NOT EXISTS ((SELECT * FROM before EXCEPT ALL SELECT * FROM state) UNION ALL (SELECT * FROM state EXCEPT ALL SELECT * FROM before))`:
true for equal bags with NULLs and lists, false for one duplicate less, true for two empty tables
**[V: `probes/out/sem_more.txt`]**. It can be the step's stop query; no `X_fixpoint` table is needed.

### 3.2 The Concertina JSON

The saved plan (03 §6) needs, per node, a name, `type` (`data`, `intermediate`, `final`), `requires`, and an action
with `launcher` and `sql`; `preambles`; per iteration `predicates` in round order, `repetitions`, `stop_signal`,
`stop_cadence`, `mode`; `final_predicates`. Two things in it are not in Logicanet's plan:

- **A stop file.** Concertina tests a file (`concertina_lib.py:238-254`), so an exported plan must print
  `COPY <stop table> TO '<file>'` in the stop writer's node and name the file in `stop_signal`. An export is then one
  printing of the plan with a file name chosen by the exporter (and deleted by whoever runs it, 03 §1.5).
- **Names.** Nodes are named by predicate; Logicanet's keys (`Step(X)`, `Level(X,2)`) serve, the reference's
  runtime only needs them unique.

The other direction is verified: `PlanRunner.cs` reads the reference's plan (as `dump_results.py --plans` writes it:
nodes, preambles, iterations) and runs it on a C# host (§3.1). So "Logicanet's executor runs the reference's plans"
(synthesis §7) holds for the 120 goals; the export is deferred until a test needs it.

### 3.3 One statement

What a single statement needs, and what was checked now:

| need | state |
|---|---|
| no `CREATE TYPE` | met with inline STRUCT types (§2.6) |
| no setup | a plan without stored tables, `UniqueNumber`, `LOAD`, `ATTACH` needs none: the schema and the sequence exist only for those |
| no stored table | a plan whose statements are the goal alone: 932 of 1,727 corpus plans (10 §7.1) |
| a loop as one recursive CTE | 03 §3.2's hand-written statements for `duckdb_diamond_stop_order_test` still give the oracle's 60 rows on 2.0.1, both forms **[V: `probes/out/single_stop_order.v201.csv`, `single_stop_order_key.v201.csv`]** |

A loop cannot be lowered to one statement **without changing results** in general, for a reason beyond 03 §3.4:
**the state's column types.** In the host loop every round replaces the table and DuckDB types it anew (INTEGER,
then HUGEINT after a `SUM`). A recursive CTE fixes the column types in its anchor. Logicanet knows `Num`, not
INTEGER or DOUBLE, so the anchor's types must be asked from DuckDB (DESCRIBE of the step over the typed empty state,
repeated until the types stop changing), which a `bind_replace` generator can do through a host query but the pure
compiler cannot. With a wrong anchor the rows are equal as numbers and differ in type and print (`1.0`), as §2.7
shows, or a value does not fit.

So: the default lowering is the host loop, for every loop. One statement is the lowering for plans without loops and
stored tables (the goal's SELECT, as today), and an opt-in for loops when the host supplies column types; the rule
of 10 §4.3 with cadence and two stop writers as one statement is not written (10 §10). Symmetry (the same rows from
every lowering) is the test.

---

## 4. Hosts for the tests

Logicanet's core references no host. The tests need one that executes statements, answers a flag and returns rows
with DuckDB 2.0.1. Three candidates were run on the same 120 goals with the same C# runner (`hosts/shared/PlanRunner.cs`;
the CLI through `resultlib.CliConnection`, Python).

### 4.1 DuckDB.NET

| | |
|---|---|
| what | `DuckDB.NET.Data.Full` 2.0.1-preview.1 (ADO.NET) with `DuckDB.NET.Bindings.Full`, both in the local NuGet cache, source nuget.org **[V: `.nupkg.metadata`]** |
| DuckDB | bundles the native library, `select version()` is `v2.0.1` **[V: `hosts/run.txt`]**; `runtimes/` for win-x64, win-arm64, linux-x64, linux-arm64, osx. The cache also holds 1.4.3 |
| frameworks | `lib/net8.0`, `lib/net10.0`; a test project `net10.0;net11.0` builds and runs on both **[V]** |
| licence | MIT; DuckDB's MIT licence included |
| AOT | the release notes name Native AOT for typed reads; the AOT analyzer is silent on the calls the host makes **[V: build]**; not published as AOT here |
| values | `GetValue`: `int`, `long`, `double`, `decimal`, `string`, `bool`, `Int128` for HUGEINT, `DateTime`, `List<T>` for a list, `Dictionary<string, object>` for a struct. **A list with a NULL element throws** `InvalidCastException: The list contains null value` from `GetValue` (`sqlite_is_test.l`); it must be read with a nullable element type **[V: the error; the cure is not run]** |
| result | 113 of 120 as the oracle, 4 unspecified, 2 lambda, 1 the NULL list; 17 to 18 s on `net10.0` and on `net11.0` |
| cost | a package reference in the test project (the bindings package is 136 MB, native libraries for five platforms); a preview version; a host class of 45 lines |

### 4.2 The DuckDB 2.0.1 CLI as a process

| | |
|---|---|
| what | `duckdb.exe -no-agent -batch -jsonlines -unsigned`, statements on stdin, `.print <marker>` after each, rows as JSON lines; types by `DESCRIBE <query>` |
| DuckDB | whatever the executable is: the Fabricator build of 2.0.1 on this machine. A path of this machine; nothing to restore |
| frameworks | any |
| values | JSON: numbers; HUGEINT and DECIMAL as strings (`".5"` for 0.5 of DECIMAL(1,1)); lists and structs nested; `NaN` and `Infinity` bare; a JSON-typed column is rendered again (`{"p": 1}` for `{"p":1}`); timestamps as text **[V: `probes/out/functions.txt`, `probes/out/cli_json.txt`]** |
| result | 109 of 120 same, 5 other order, 2 list order, 2 different, 2 lambda; 20.8 s: 70 ms to start a process per goal (8.4 s) and 12.4 s of statements **[V: `probes/cli_time.py`]** |
| cost | a protocol to write and keep: a marker, error text mixed into the output, **a statement with an unbalanced quote swallows the marker and the run hangs** (seen with the reference's flag defect; a watchdog is needed), no parameters, a JSON reader per type |

### 4.3 Teal

Read on branch `v2.0-cyanoptera` (head `50807f4`, 2026-12-10) with `git show` and `git archive`; the repository was
not checked out, built or written. The claims of the brief hold **[V unless marked]**:

| | |
|---|---|
| branches | `v2.0-cyanoptera` is the binding for DuckDB 2.0.x (spec snapshot `v2.0.1`, fixes only); `main` follows DuckDB main, another ABI. The working tree is on `main` (`CLAUDE.md` of the branch, "This branch") **[R]** |
| DuckDB | not bundled: `DuckLibrary.Load(path)` or `duckdb.dll` beside the application. The stock library is `.ref\libduckdb-2.0.1\duckdb.dll`, untracked, fetched by `tools/fetch-libduckdb.sh`; `select version()` is `v2.0.1` |
| frameworks | `src/Teal` is `net11.0` only (C# 15: unions, closed hierarchies); `src/Teal.Native` `net10.0;net11.0`. The copied sources build with SDK 11.0.101 without a warning |
| opt-in | `[assembly: Experimental("TEAL_V2_UNSTABLE")]`; a consumer sets `<NoWarn>$(NoWarn);TEAL_V2_UNSTABLE</NoWarn>` |
| API used | `Database.Open()`, `database.Connect()`, `connection.Execute(sql)` (several statements run in order), `connection.Query(sql)` → `Result` with `Schema` and chunks, `connection.QueryString` |
| values | `chunk[c].GetValue(row)` is a `DuckValue`: `Type` (`SqlNull` for NULL), `TryGetValue` to `bool`, `long`, `Int128`, `BigInteger`, `double`, `Decimal38`, `string`, temporal structs, and `DuckValue[]` for LIST and STRUCT with the field names in `FullType`; integers keep their width; `ToString` is DuckDB's own text. A list with NULLs reads as it is |
| result | 114 of 120 as the oracle, 4 unspecified, 2 lambda, no host error; **12 to 13 s**, the fastest of the three |
| maturity | local repository, no remote; every member experimental; "none of [the C API v2] is stable"; one build per DuckDB version. The branch reports 1,389 engine cases against the stock 2.0.1 library and takes fixes only **[R]**. The API still moves by decisions taken in its own project |

How a Logicanet test project could reference it:

| way | state | cost |
|---|---|---|
| the local packages `Teal.0.1.0-duckdb.2.0.1.nupkg`, `Teal.Native…` in `artifacts\packages\v2.0.1` as a NuGet source (`nuget.config`) | they exist, **dated 2026-11-29**, older than eleven days of fixes on the branch; untracked, "never published" | repack on the branch after each fix (`dotnet pack src/Teal -c Release`); a restore copies a version into the global cache that a later pack replaces under the same version (Teal's own `tests/package-tests.sh` restores into a folder of its own for this reason) |
| a project reference to `D:\repos\duckdb-capi2-dotnet\src\Teal\Teal.csproj` | reads whatever branch is checked out there: today `main`, the wrong ABI | a second working tree of `v2.0-cyanoptera` (the user's decision; not done here), and a path outside this repository in a `.csproj` |
| a copy of the sources (what `hosts/teal-src` is) | works: 0 warnings | goes stale; not for the repository |

In every way the test also needs the native `duckdb.dll` of 2.0.1 from outside the package (an environment variable
or a known path), and the Teal host compiles for `net11.0` only, so results would be checked on one of the two test
frameworks.

### 4.4 Which DuckDB version results are compared on

The goldens and the oracle are made by the reference on the Python client, 1.5.2: the reference cannot be driven
with another DuckDB here. Logicanet's target is 2.0.1. The two agree on the corpus (finding 5): of the 118 goals
that run on both (97 + 21), none differs beyond what two runs on 1.5.2 differ; column types are equal on all of them
(a NULL-typed column is `"NULL"` in DESCRIBE and INTEGER in a result: one goal). So: **run Logicanet's SQL on 2.0.1 and compare
with the 1.5.2 oracle.** `dump_results.py --cli` re-checks the agreement whenever the oracle is regenerated; a goal
where the versions differ would get its 2.0.1 rows (the CLI's, `their_rows`) as the expectation. Today that set is
empty: the lambda case is a defect that Logicanet fixes (S9), after which the 1.5.2 rows are right for 2.0.1 too.

### 4.5 Recommendation

**DuckDB.NET as the host of the tests, behind a three-method interface; Teal as a second implementation of the same
interface on `net11.0` once the user decides how it is referenced; the CLI not as a host.**

- DuckDB.NET costs one package reference in the test project and nothing on a fresh machine: it brings DuckDB 2.0.1
  for both test frameworks. Its API is the stable one (ADO.NET). Its one defect seen (lists with NULLs) is the host
  class's to work around.
- Teal read every value right and was faster, and it is the binding Logicanet's later adapter targets, so running
  the same tests through it finds integration problems early. But it cannot be the only host today: one framework
  of two, no package the repository can restore, a native library from outside, an API marked unstable. Behind the
  interface it is 60 lines (`hosts/tealhost/Program.cs`), and "both hosts give the same rows" is a test of its own.
- The CLI needs no package but has the worst cost: a text protocol, JSON re-rendered values and a hang on malformed
  SQL. It stays useful as what it is: a plan printed as a `.sql` script can be pasted into it to reproduce a failure.

The core gets no reference: the interface lives in the core (it is also what the Fabricator and Teal adapters
implement, §6.5), the DuckDB.NET class in the test project.

---

## 5. The results oracle

### 5.1 The driver

`dump_results.py` (with `resultlib.py`), in the manner of `run_patched.py` and of report 10's `golden_check.py`:

- **Cases.** *Corpus*: every program of the two manifests of `dump_parse.py` that parses and has the goal asked for
  (`--goals Test`, a list, or `own`: every predicate of the text and every `@Make`'d name), with every `@Engine`
  rewritten to `"duckdb"`. *Golden*: every `RunTest` call of `integration_tests/run_tests.py` whose program is a
  DuckDB program as written (or by `duckify_psql`), with its predicate, flags and import root.
- **Run.** The reference's own `FormattedPredicateSql` and `concertina_lib.ExecuteLogicaProgram`; a fresh in-memory
  connection per run; **two runs**, each from a fresh `LogicaProgram`; the stop files redirected to `<out>/tmp` and
  deleted before every run; the working directory is `<out>/cwd`, so a relative file of a program lands there; a
  time budget per run (the runner checks it between statements, a timer interrupts a long one).
- **Written per goal**: `outcome`, `header`, `types` (the DuckDB type of every column as the client prints it),
  `rows` (run 1), `text` (`ArtisticTable`), `order_by`, `limit`, `ordered`, `statements`, `tables`, `loops`, `runs`,
  `volatile` (the SQL calls `RANDOM`, `nextval`, `GET_CURRENT_TIMESTAMP`), `second` (run 2 against run 1) and `rows2`
  when they differ; for a golden the test's arguments and whether the text equals the golden file; with `--plans`
  the reference's plan; with `--model`, `--cli`, `--inline` the cross-checks of §3.1 and §2.6.
- **Not run**: programs that need Clingo, loops with a Python plan (neural, socratic).

### 5.2 Counts

`Test` goals and goldens, with all cross-checks, 165 s **[V: `out/dump_results.log`, `out/results/summary.txt`,
`out/results/manifest.json`]**:

| | corpus (`Test`) | goldens |
|---|---|---|
| cases | 178 | 165 calls: 104 for another engine, 61 DuckDB |
| **run** | **98** | **22** (10 with loops) |
| fail in DuckDB | 15 | 3 (extensions `timeline`, `tkp` not installed) |
| need Clingo | 13 | 11 |
| Python plans | 37 | 25 |
| compile errors, type errors | 10, 5 | – |
| with loops / with stored tables / with `@OrderBy` / volatile | 23 / 35 / 39 / 1 | 10 / 11 / 13 / 1 |
| second run: same / other order / other list order / different | 88 / 6 / 2 / 2 | 22 / 0 / 0 / 0 |
| text equals the golden file | – | 22 of 22 |
| 2.0.1 (CLI): same or as the second run / error | 97 / 1 (lambda) | 21 / 1 (lambda) |

These agree with 10 §7.2 (98 run; 22 goldens; 28 = 15 + 13 fail or need Clingo).

- The 15 failures: functions of another engine (`generate_array`, `sortlist`, `datetime`, `CREATE TEMP FUNCTION`,
  `WriteFile`), external tables and schemas that do not exist, two extensions, and defects of the DuckDB printing:
  `{0: …}` (`psql_win_move_test.l`, `sqlite_records_test.l`), a field named `from`
  (`dialects/clickhouse/shipping_funfacts_test.l`), a DECIMAL that outgrows its scale (`psql_game_test.l`).
- The two runs differ in order for goals without `@OrderBy` (6), in the order inside lists built by `List=`
  (`psql_purchase2_test.l`, `psql_purchase3_test.l`), in `StringAgg` (`psql_test.l`: `G,B,F` against `F,G,B`) and
  in `ArgMin` ties (`sqlite_shortest_path_test.l`). No goal with `@OrderBy` came back in another order; no pair of
  runs differed only in floating point.

Every own predicate as a goal (`--goals own`, no cross-checks) **[V: `out/dump_results_own.log`,
`out/results-own/summary.txt`]**:

| | count |
|---|---|
| goals | 2,219 in 349 programs |
| **run** | **655** in 164 programs (111 with loops, 163 with stored tables, 88 with `@OrderBy`, 1 volatile) |
| fail in DuckDB | 525: 403 catalog errors (external tables, functions of another engine), 82 parser errors, 35 I/O (extensions, files), 5 others |
| compile errors, type errors | 455, 27 (function-like predicates as goals above all, 10 §7.1) |
| Python plans, Clingo | 443, 109 |
| crashes of the reference | 5 (three quirk programs: `KeyError`) |
| second run: same / other order / other list order / different | 564 / 77 / 6 / 7; 1 goal with `@OrderBy` in another order (`examples/scripts/team_contracts_demo.l:Q`: ties in the ordered column) |
| size, time | 57 MiB (116,370 rows), 632 s |

The parser errors are the defects of §7 again: `CREATE TEMP FUNCTION` (21), keyword fields `from` and `end` in
`create type` (24), an empty record printed `{}` (1), and SQL of other engines inside `SqlExpr`. The 7 goals that
differ are `List=`, `StringAgg=` and `ArgMin` again, and predicates below the goals already named.

### 5.3 Values as JSON

`resultlib.Encode`, by the Python value the client returns; a reader decodes by the column's type in `types`:

| DuckDB type | JSON |
|---|---|
| NULL | `null` |
| BOOLEAN | `true`, `false` |
| TINYINT … BIGINT, HUGEINT, unsigned | a number (HUGEINT too: digits, any size) |
| DOUBLE, FLOAT | a number in Python's shortest form (`1.0`, `0.30000000000000004`, `1e+20`); `"NaN"`, `"Infinity"`, `"-Infinity"` as strings |
| DECIMAL(p, s) | a string with its scale: `"2.50"` |
| VARCHAR | a string |
| TIMESTAMP, DATE, TIME, INTERVAL, UUID | Python's `str`: `"2020-01-02 03:04:05"`, fraction only when not zero |
| BLOB | hex |
| `T[]` | an array |
| STRUCT | an object, fields in the type's order |
| MAP | an array of `[key, value]` |

### 5.4 How rows are compared

The rule the probes use (`resultlib.CompareRows`, `Oracle.Canon` in C#) and the tests should:

| part | rule |
|---|---|
| header | equal, in order |
| column types | equal as DESCRIBE prints them (`"NULL"` is INTEGER). They are DuckDB's types of the reference's SQL, so this checks literal typing and casts |
| rows, goal with `@OrderBy` | the sequences are equal. If not, the test may accept equal bags when the sequences of the ordered columns agree (ties); the corpus never needs it |
| rows, goal without | equal as bags |
| NULL | equals NULL |
| DOUBLE | relative tolerance 10⁻⁹, `NaN` equals `NaN`; the corpus needs none, a parallel `SUM` can |
| DECIMAL | by value: `2.50` is `2.5` |
| integers | exact |
| lists | by position, since `Set`, `Array`, `ArgMaxK` and literals order them. A goal whose `second` is `lists` (a `List=` without order) is compared with every list sorted |
| records | by field name |
| goals whose `second` is `differs` (2), volatile goals (1) | not compared on rows: header and types only (decision of 2026-12-14 on volatile functions) |

The manifest carries `second` and `volatile` per goal, so the test needs no analysis of its own. A fixed defect that
changes a result (S1–S9: a goal that failed now runs) has no reference rows: its expectation is written by hand or
taken from the engine whose function the fix imitates, and listed (§7).

`ArtisticTable` need not be ported for correctness: the oracle's `text` is made from the same rows as `rows`, and
its equality with the golden files is checked on the Python side (22 of 22). A port is a feature of a later command
line, with Python's `str` of values as its hard part (§2.8).

---

## 6. Design for rung 7

### 6.1 Shape

Rung 7a is a function from rung 6 (a `Plan`, its `Statement`s, `RelationNode`s and operators, rung 5's `QueryTerm`s,
rung 4's types) to a tree of SQL, and a printer from the tree to text. Rung 7b turns a plan into an
`ExecutionPlan`: setup, units in order, each with its SQL. Nothing in either reads a database. Namespace
`Logicanet.Compiler.Sql` in `src/Logicanet.Compiler`; the host interface and the runner beside it.

### 6.2 The SQL tree: only what DuckDB needs

```csharp
namespace Logicanet.Compiler.Sql;

// ---- expressions (15)
public abstract record SqlExpression;
public sealed record SqlNumber(string Text) : SqlExpression;              // as written: DuckDB types it (§1.1)
public sealed record SqlString(string Value) : SqlExpression;             // the characters; the printer escapes
public sealed record SqlBoolean(bool Value) : SqlExpression;
public sealed record SqlNull : SqlExpression;
public sealed record SqlColumn(string Alias, string? Column) : SqlExpression;        // t.c; Column null: the row t
public sealed record SqlField(SqlExpression Record, string Name) : SqlExpression;    // r.f
public sealed record SqlCall(string Function, ImmutableArray<SqlExpression> Arguments) : SqlExpression;
public sealed record SqlOperator(string Symbol, ImmutableArray<SqlExpression> Operands) : SqlExpression;  // + - * / % || = != < AND OR NOT, IS NULL
public sealed record SqlCase(ImmutableArray<(SqlExpression When, SqlExpression Then)> Branches, SqlExpression Else) : SqlExpression;
public sealed record SqlCast(SqlExpression Operand, SqlType Type, bool Try) : SqlExpression;
public sealed record SqlList(ImmutableArray<SqlExpression> Elements, SqlType? Element) : SqlExpression;  // [a, b]::T[]
public sealed record SqlStruct(ImmutableArray<(string Name, SqlExpression Value)> Fields) : SqlExpression;
public sealed record SqlAggregate(string Function, ImmutableArray<SqlExpression> Arguments, bool Distinct,
    ImmutableArray<SqlOrder> OrderBy, (SqlExpression From, SqlExpression To)? Slice) : SqlExpression;
public sealed record SqlLambda(ImmutableArray<string> Parameters, SqlExpression Body) : SqlExpression;   // lambda a, b: …
public sealed record SqlScalarQuery(SqlQuery Query) : SqlExpression;      // a combine; negation is IS NULL of it
public sealed record SqlText(ImmutableArray<SqlTextPart> Parts) : SqlExpression;      // SqlExpr: text and holes

// ---- types
public abstract record SqlType;
public sealed record SqlAtomType(string Name) : SqlType;                  // double, text, bool, timestamp; Cast's text
public sealed record SqlListType(SqlType Element) : SqlType;
public sealed record SqlStructType(ImmutableArray<(string Name, SqlType Type)> Fields) : SqlType;

// ---- queries (4)
public abstract record SqlQuery;
public sealed record SqlSelect(ImmutableArray<SqlSelectItem> Items, ImmutableArray<SqlSource> From,
    ImmutableArray<SqlExpression> Where, ImmutableArray<int> GroupBy) : SqlQuery;     // GroupBy: positions of Items
public sealed record SqlUnionAll(ImmutableArray<SqlQuery> Branches) : SqlQuery;
public sealed record SqlOrdered(SqlQuery Input, ImmutableArray<string> OrderBy, long? Limit) : SqlQuery;  // @OrderBy text
public sealed record SqlWith(ImmutableArray<(string Name, SqlQuery Query)> Tables, SqlQuery Body) : SqlQuery;

public abstract record SqlSelectItem;
public sealed record SqlItem(SqlExpression Value, string Name) : SqlSelectItem;       // e AS "name"
public sealed record SqlStar(string Alias) : SqlSelectItem;                           // t.*

public abstract record SqlSource(string Alias);
public sealed record SqlTable(SqlTableName Table, string Alias) : SqlSource(Alias);   // a CTE, a stored or external table
public sealed record SqlDerived(SqlQuery Query, string Alias) : SqlSource(Alias);     // (query): @NoWith
public sealed record SqlUnnest(SqlExpression List, string Alias) : SqlSource(Alias);  // the element is Alias.unnested_pod

// ---- statements (9)
public abstract record SqlStatement;
public sealed record SqlQueryStatement(SqlQuery Query) : SqlStatement;
public sealed record SqlCreateTableAs(SqlTableName Table, SqlQuery Query, bool Replace, bool Temporary) : SqlStatement;
public sealed record SqlCopyTo(SqlTableName Table, string File) : SqlStatement;
public sealed record SqlDropTable(SqlTableName Table) : SqlStatement;
public sealed record SqlCreateSchema(string Name) : SqlStatement;
public sealed record SqlCreateSequence(string Name) : SqlStatement;
public sealed record SqlSet(string Name, string Value) : SqlStatement;
public sealed record SqlLoad(string File) : SqlStatement;
public sealed record SqlAttach(string Path, string Alias, string? Type) : SqlStatement;   // prints DETACH IF EXISTS first
```

Not in the tree: `JOIN`, `DISTINCT`, `HAVING`, `EXISTS`, set operations other than `UNION ALL`, `CREATE TYPE`,
windows (deferred), `WITH RECURSIVE` (the opt-in lowering adds it when it is built).

### 6.3 The printer

One class, `SqlPrinter`, text into a `StringBuilder` (or an `IBufferWriter<char>`): no intermediate strings, no
re-indenting of printed text.

| rule | reason |
|---|---|
| A name (alias, column, field, table part) is quoted `"…"` when it is not `[A-Za-z_][A-Za-z0-9_]*` or is a keyword of DuckDB; `"` doubled. The list of keywords is a table in the source (DuckDB's `duckdb_keywords()`), checked by a test against the engine | S13, S14, R18; a quoted alias gives the same header **[V: `sem_statements`]** |
| An operand of `SqlOperator` that is itself an operator, a CASE or a scalar query is parenthesised; so is the record of `SqlField` unless it is a column or a call | never relies on SQL precedence; fixes `CASE … END.f` |
| `SqlNumber` prints its text | §1.1 |
| `SqlString` prints `'…'` with `'` doubled, the characters as they are (or `E'…'` as the reference: equal) | §1.1 |
| `SqlList` prints `[…]::<type>[]`; an element type that is a record prints `STRUCT(f t, …)` with quoted field names | §2.6 |
| `SqlSelect` with keys prints `GROUP BY` positions | §1.5; no literal tricks |
| `SqlUnnest` prints `(select unnest(<list>) as unnested_pod) as <alias>` | the reference's form, verified on both versions |
| `SqlLambda` prints `lambda a, b: …` | S9 |
| Layout: one item per line, as the reference, so a statement can be read and diffed | |

### 6.4 From rung 6 to the tree

| rung 6 | SQL |
|---|---|
| `Unit` | no FROM (a filter over it: `SELECT … WHERE …`) |
| `EmptyRelation(columns)` | `SELECT <sample literal by the column's type> AS c, … WHERE false` (§2.7: `0`, `'a'`, `true`, `CAST('2000-01-01' AS TIMESTAMP)`, `[…]`, `{…}`, `NULL`) |
| `Read(relation)` | a `SqlSource` by the relation's placement, below |
| `Join` | the sources, comma-separated, in order |
| `Unnest` | `SqlUnnest` after the tables, in rung 6's order |
| `Filter` | `Where` |
| `Project` | `Items` |
| `GroupBy` | `Items` and the positions of the keys; no keys: no GROUP BY |
| `UnionAll` | `SqlUnionAll`; each branch's items in the first branch's column order (rung 6 unites by name) |
| `OrderLimit` | `SqlOrdered` around the query; the `@OrderBy` arguments as text |
| `SubqueryValue` | `SqlScalarQuery`; its aggregate's argument pinned (finding 2): the reference's `unnest([0])` source and `CASE WHEN pin.unnested_pod = 0 THEN arg ELSE NULL END`; negation: `IS NULL` of it |

| placement | as a source | as a statement |
|---|---|---|
| `Shared` | `SqlTable(<CTE name>)`; the CTE is in the statement's `SqlWith`, in `Statement.Ctes` order | – |
| `Expanded` | `SqlDerived(<its query>)` at every reference | – |
| `Stored` | `SqlTable(<table>)` | `SqlCreateTableAs(table, WITH … query, Replace: Overwrite)`, then `SqlCopyTo` for `CopyTo` |
| `External` | `SqlTable(<name as written>)`; a back-quoted name becomes a quoted one; `` `(select …)` `` a `SqlDerived` of `SqlText` | none |
| `LoopState` | `SqlTable(<state table of the buffer the step reads>)` | `SqlCreateTableAs(<table the step writes>, …, Replace: true)` |
| the goal | – | `SqlQueryStatement(WITH … query)`; a stored goal: its `SqlCreateTableAs`, then `SELECT * FROM table` with the goal's `ORDER BY` again |

Scalars: each `QueryTerm` maps to one node. `QueryLiteral` → `SqlNumber`, `SqlString`, `SqlBoolean`, `SqlNull`, or
`SqlString("predicate_name:P")`; `QueryList` → `SqlList` with the element type of its rung-4 type; `QueryRecord` →
`SqlStruct` with `col<N>` for positional fields; `QueryColumn(up, table, field)` → `SqlColumn` of the alias the
printer's scope gave that table at that level; `QueryUnnest` → `SqlColumn(alias, "unnested_pod")`; `QueryField` →
`SqlField`, with the reference's two shortcuts (a record literal's field, an `if` of record literals) as rewrites
before printing; `QueryIf` → `SqlCase`; `QueryCall` → the function table.

**The function table** is one static table from Logica name to a builder of a node: the DuckDB rows of §1.2, §1.4
and §1.5, with the fixes of §7, and `SqlExpr` as `SqlText`. A name that is neither there nor a bulk name that exists
in DuckDB is a compile error (decision D7). It replaces three dictionaries and two template mechanisms of the
reference.

### 6.5 The plan and the host

```csharp
public sealed record ExecutionPlan(
    string Goal,
    ImmutableArray<FieldKey> Columns,                // the result's header, from the goal's relation
    ImmutableArray<SqlStatement> Setup,              // only what the units need (below)
    ImmutableArray<PlanUnit> Units,                  // in an order that runs them (rung 6's)
    SqlQuery Result,                                 // the goal's rows
    ImmutableArray<SqlStatement> Cleanup);           // drops the loops' state

public abstract record PlanUnit(string Key);
public sealed record TableUnit(string Key, ImmutableArray<SqlStatement> Statements) : PlanUnit(Key);
public sealed record LoopUnit(string Key, Fixpoint Loop, ImmutableArray<SqlStatement> Initial,
    ImmutableDictionary<LoopStep, StepSql> Steps) : PlanUnit(Key);
public sealed record StepSql(SqlStatement? Statement, SqlQuery? Stop);    // Stop: one row, one BOOLEAN

/// <summary>What runs a plan: an adapter per host (Fabricator, Teal), a class of the tests.</summary>
public interface ISqlHost
{
    void Execute(string sql);        // one statement, no rows
    bool Flag(string sql);           // one row, one BOOLEAN
}

public static class PlanRunner
{
    /// Runs setup, the units and the loops' rule (Fixpoint.Run); the caller then reads plan.Result with its own API.
    public static void Run(ExecutionPlan plan, ISqlHost host, SqlPrinter printer);
}
```

- The runner is the pseudocode of §3.1: 30 lines, the loop being `Fixpoint.Run` of rung 6 unchanged. Rows are read
  by the host in its own way (Fabricator returns the SELECT to DuckDB, a test reads them), so the interface has no
  row type and the core no value model. The tests' host adds the third call, rows of a query, as the prototype's
  `ISqlHost.Query` does (`hosts/shared/PlanRunner.cs`).
- `StepSql.Stop` is `SELECT count(*) > 0 FROM <table>` for a step that writes the stop relation and the `EXCEPT ALL`
  comparison for fixpoint detection, which then has no statement (§3.1).
- `Setup` holds `SqlCreateSchema` when a unit stores a table in it, `SqlCreateSequence` when `nextval` is printed,
  `SqlSet`, `SqlLoad`, `SqlAttach` from the annotations; nothing else, no types.
- A plan with no units and no setup is the goal's one SELECT: what `bind_replace` returns. `ExecutionPlan` says so
  (`IsSingleStatement`), the adapter decides what to do otherwise (05 §5).
- The Concertina JSON is another printing of `ExecutionPlan` (§3.2); deferred.

### 6.6 Names

| name | must equal the reference's? | proposal |
|---|---|---|
| result columns: `col<N>`, `logica_value`, `atom`, named fields | **yes** (the header) | from `FieldKey`, as the reference |
| record fields in values: named, `col<N>`, `arg`, `value` | **yes** (STRUCT types of a result) | the same mapping; fixes `{0: …}` |
| a stored table: `@Ground`'s name, `<@Dataset>.<P>` | **yes** (it stays in the database) | as rung 6's `StoredTable.Name` |
| the sequence `eternal_logical_sequence`, the schema `logica_home` | yes when printed (a later run continues the sequence) | as the reference |
| the nullary value `'yes'` | yes | |
| loop state tables (`X_portal`, `X_ifr<i>`, `X_before`, `X_fixpoint`) | no | temporary tables `logicanet_<loop>_<member>[_<slot>]`, dropped by `Cleanup` (decision D3) |
| CTE names (`t_1_Edge`) | no | the predicate's name, with a suffix for a phase or a clash, per statement |
| table aliases (`Edge`, `t_3_Edge`), unnest aliases (`x_N`) | no | `<predicate>` and `<predicate>_<k>`, `u<k>`, per query, in order of appearance: no global counter |
| `unnested_pod` | no | kept: it never reaches a result |
| `UNUSED_TABLE_NAME`, `unused_singleton`, `MONAD`, `NIRVANA` | no | not printed |
| record type names `logicarecord<n>` | no (§2.6) | not printed: `STRUCT(…)` in place |

### 6.7 How correspondence is checked

- **Results**: for every goal of the oracle with outcome `ok`, compile with Logicanet, run on DuckDB 2.0.1 through
  the test host, compare by §5.4. Known divergences are named in the test, as at the earlier rungs: the fixed
  defects (goals of the reference that fail and now run), the opt-in items.
- **Errors**: a goal the reference fails to compile fails with the same message at rung 6 already; a goal that
  fails in DuckDB in the reference is either a fixed defect or fails in DuckDB here too (the same class of error).
- **The printer by itself**: every statement of every plan of both corpora parses on 2.0.1 without running
  (`DESCRIBE` or `EXPLAIN` of the statement over typed empty tables), so printing is covered for the 1,727 plans,
  not only for the goals that run.
- **Symmetry**: the DuckDB.NET host and, where it is built, the Teal host give the same rows; later every lowering
  of a loop.
- **Sensitivity**: printing `1.0` for `1`, dropping a list cast, the pin of a combine, or swapping two union
  branches' columns must each fail a test.

### 6.8 Deferred

Window functions (one corpus program, a type error as DuckDB); `@CompileAsUdf` beyond the decision D8; the
Concertina JSON export; a loop as one statement and the native lowerings of the opt-in fixpoint; vertical and
horizontal recursion as printed chains (rung 6 builds them; no corpus program); `table_aliases`; `..rest` with
exclusions; `@DifferentiallyPrivate`, TVF signatures, MotherDuck; Clingo; `ArtisticTable`; a user-written
`@Iteration`.

---

## 7. Defects in these parts

"Fix" and "keep" follow "keep quirks, fix bugs". All verified by running unless marked; the defect's evidence is
in `probes/out/functions.txt` unless another file is named. Every replacement of S1–S9 and S15 was run as SQL on
1.5.2 and 2.0.1 with the same result on both **[V: `probes/out/sem_fixes.txt`]**: `median` of 1, 2, 3, 10 is 2.5,
`quantile_disc` 2.0; `++=` over nothing is NULL.

| # | what | where | recommendation |
|---|---|---|---|
| S1 | `Sort(l)` prints SQLite's `SortList` | `dialects.py:477` | fix: `list_sort(l)` |
| S2 | `Median=` prints BigQuery's `APPROX_QUANTILES(x, 2)[OFFSET(1)]` | `expr_translate.py:50` | fix: `median(x)` (decision D6: or `quantile_disc(x, 0.5)`, a value of the data, as BigQuery's is) |
| S3 | `DateAddDay(d, n)` prints SQLite's `DATE(d, n \|\| ' days')` | `dialects.py:484` | fix: `CAST(d AS DATE) + CAST(n AS INTEGER)`, a DATE (decision D6: SQLite returns text; a cast to VARCHAR gives `2020-01-05`) |
| S4 | `DateDiffDay(a, b)` prints `JULIANDAY` | `dialects.py:485` | fix: `date_diff('day', CAST(b AS DATE), CAST(a AS DATE))` |
| S5 | `SomeValue=` prints BigQuery's `ARRAY_AGG(x IGNORE NULLS LIMIT 1)[OFFSET(0)]` | `expr_translate.py:51` | fix: `any_value(x)` (first non-NULL **[V: `sem_statements`]**) |
| S6 | `RangeOf(l)` prints `GENERATE_ARRAY` | `expr_translate.py:64` | fix: `range(len(l))` |
| S7 | `Unique(l)` returns a list of structs on 1.5.2, the values on 2.0.1 | `expr_translate.py:69` | fix: `list_sort(list_distinct(l))` |
| S8 | `TimestampAddDays(t, n)` prints `TIMESTAMP_ADD` | `expr_translate.py:68` | fix: `t + to_days(CAST(n AS INTEGER))` |
| S9 | `++=` prints a lambda with an arrow; DuckDB 2.0.1 rejects it. The golden `duckdb_plusplus_agg_test` fails on 2.0.1 | `dialects.py:491` | fix: `list_reduce(list(x), lambda a, b: a \|\| b)` (both versions **[V: `sem_statements`]**) |
| S10 | `PrintToConsole` calls a function that DuckDB does not have | `duckdb_library.py:25` | a compile error now; a host function later (decision D9) |
| S11 | `@CompileAsUdf` prints `CREATE TEMP FUNCTION F(x ANY TYPE) AS (…)` | `universe.py:1055-1058` | decision D8: inline as any function (recommended), or a temporary macro |
| S12 | A record with positional fields prints `{0: x}` (`psql_win_move_test.l`, `sqlite_records_test.l`, a `..r` of an injected predicate) | `expr_translate.py:418-423` | fix: `col0` |
| S13 | Field names that are keywords are not quoted, in records and in `create type` (`from`) | `expr_translate.py:420`, `infer.py:803-805` | fix: the printer quotes |
| S14 | A table alias that is a keyword (`inner`); a back-quoted table name (R18) | `rule_translate.py:147-166`, `universe.py:1498` **[V: `probes/out/s2_names.txt`]** | fix: the printer quotes |
| S15 | `Range(x)` fails when `x` is a DOUBLE or DECIMAL: every `x in [1, 2]` is one, since list literals are `double[]` | `dialects.py:471` | fix: `range(CAST(x AS BIGINT))`; no working call changes |
| S16 | `Format("%s", 1.5)`: DuckDB's `printf` refuses `%s` for a number | `dialects.py:479` | keep (the engine's rule); document |
| S17 | `Concat` is `ARRAY_CONCAT`: lists only | `expr_translate.py:55` | keep; `++` is the string operator |
| S18 | Number literals are DECIMAL when written with a point: exact sums, and a product per round that outgrows DECIMAL(38) (`psql_game_test.l`) | `expr_translate.py:249-250` | keep (decision D1) |
| S19 | The setup is printed for every goal, used or not: schema, sequence, the empty record type, every record type of the library | `universe.py:182-222`, `infer.py:802-836` | fix: only what the plan needs; no types (decision D2, D10) |
| S20 | `{…}.*` for a `..r` over a record literal is not DuckDB | `rule_translate.py:509-514` | fix with rung 5's `..rest` item: expand the fields |
| S21 | A loop's typed empty state for a column of unknown type is `NULL` (an INTEGER column): a first step that needs another type can fail to bind | `expr_translate.py:327` **[R]** | keep; the sample literals are results (§2.7) |
| S22 | Bulk functions print BigQuery's names: 159 of 259 do not exist in DuckDB (`Div`, `SafeDivide`, `LogicalOr`, `RegexpContains`, `ParseTimestamp`, `ToJsonString`, …); others exist with another argument order (`DateTrunc`) | `expr_translate.py:180-206` **[V: `bulk_functions.txt`]** | decision D7: a short mapped list, a compile error for the rest |
| S23 | `List=`, `StringAgg=`, `MergeList=` have no order; `ArgMin`, `Array`, `ArgMaxK` leave ties open: 4 corpus programs differ between runs | §1.5 | keep; the tests compare accordingly (§5.4) |
| S24 | `ToInt64(2.5)` is 3: a cast, rounding half away from zero | `expr_translate.py:38` | keep |
| S25 | The script path formats values through pandas | `logica_lib.py:120-125` | not ported; the 22 goldens do not depend on it |
| S26 | An empty record prints `{}`, a parse error in DuckDB; the preamble's empty record type has a field `nirvana` that no literal has | `expr_translate.py:418-423`, `universe.py:204` **[V: `out/dump_results_own.log`]** | a compile error ("an empty record has no DuckDB value"); the type is not printed |

Engine differences between 1.5.2 and 2.0.1, not defects of the reference: `x % 0` (NULL, then an error), `LN(0)`
(an error, then −Infinity), `UNNEST(l) AS x` in `Unique`. Logicanet follows 2.0.1.

---

## 8. Decisions for the user

1. **D1, number literals (S18).** Printed as written, so DuckDB makes `2.5` a DECIMAL (exact; `2.50` prints `2.50`) and
   `1` an INTEGER, while a list literal is `double[]`. *Recommended:* keep, it is what every golden shows. The
   alternative, every `Num` literal a DOUBLE, changes printed results and removes S15 and the growth of S18.
2. **D2, record types.** *Recommended:* print `STRUCT(…)` in place and no `CREATE TYPE`: same rows on the corpus,
   no DDL, a statement stands alone. The alternative is the reference's named types and their preamble.
3. **D3, where a loop's state lives.** *Recommended:* temporary tables of the plan's connection, dropped when the
   plan ends. The reference leaves `logica_home.X_portal` and the like in the user's database. `@Ground` tables are
   not affected. A host that cannot keep one connection for a plan (05 §3) would need real tables; its adapter can
   ask for them.
4. **D4, the test host.** *Recommended:* DuckDB.NET 2.0.1-preview.1 in the test project, both frameworks; Teal as a
   second host on `net11.0` when you say how it is referenced: (a) a local package feed from
   `artifacts\packages\v2.0.1`, repacked on `v2.0-cyanoptera`; (b) a second working tree of that branch and a
   project reference; and where the tests find `duckdb.dll` 2.0.1.
5. **D5, the engine for results.** *Recommended:* run on 2.0.1, compare with the oracle made on 1.5.2 (§4.4);
   regenerate with `--cli` as the check.
6. **D6, the library fixes S1–S9, S15.** Confirm the replacements, in particular `Median` (interpolating `median`
   or `quantile_disc`) and the result type of `DateAddDay` (DATE or text).
7. **D7, functions DuckDB does not have (S22).** *Recommended:* map a short list (`LogicalOr` → `bool_or`,
   `LogicalAnd` → `bool_and`, `RegexpContains` → `regexp_matches`, `Div` → `//`, `ToJsonString` →
   `CAST(to_json(x) AS VARCHAR)`, `JsonExtractScalar` → `json_extract_string`, `ParseTimestamp(f, s)` →
   `strptime(s, f)`, `FormatTimestamp(f, t)` → `strftime(t, f)`, `DateTrunc(t, p)` → `date_trunc(p, t)`), and make
   every other name that DuckDB lacks a compile error. The alternative is the reference's pass-through and an error
   from DuckDB at run time. The mappings run on both versions **[V: `probes/out/sem_fixes.txt`]**.
8. **D8, `@CompileAsUdf` (S11).** *Recommended:* ignore the annotation and inject the function like any other: the
   reference requires such a function to be a plain expression (`universe.py:1012-1025`), so the rows are the same
   and no DDL is needed. The alternative is `CREATE OR REPLACE TEMP MACRO`.
9. **D9, `PrintToConsole` (S10).** *Recommended:* a compile error until a host offers it.
10. **D10, the scope of the oracle.** `Test` goals and goldens (120 that run), or every own predicate
    (655 that run, 57 MiB of rows). *Recommended:* the larger set as the default of the test, since rung 6 already compiles all of
    them.

---

## 9. What is not verified

- **The proposed fixes** S1–S9, S15, the mappings of D7 and the macro of S11 were run as SQL on both versions, not
  through a compiler; what `DateAddDay` and `DateDiffDay` should accept (text, DATE, TIMESTAMP) was tried for text
  only.
- **Teal** was run from a copy of the branch's sources, not from its package; its own tests were not run.
  `GetValue` was used for every cell; the typed column views were not tried.
- **DuckDB.NET under Native AOT**, and the cure for a list with NULLs, were not run.
- **A loop as one statement** was re-run only for 03's two hand-written statements; no lowering was written. The
  claim that the anchor's types must come from DuckDB rests on §2.7's probe.
- **`set threads`, `LOAD`, `ATTACH`, `copy_to_file` of a user's `@Ground`**: read only.
- **Temporary state tables** were tried as SQL (`CREATE OR REPLACE TEMP TABLE` from itself), not for a whole plan.
- **The keyword rule of the printer** (which names need quotes) is a proposal; only `order`, `select`, `group`,
  `inner`, `from`, `to` were tried.
- **Bulk functions** were checked by name only.
- **Vertical and horizontal recursion, window functions, `@Limit` on goals** have no runnable corpus goal; report
  10's probes are the evidence for the first.
- **The quirk corpus** contributes no `Test` goal; with `--goals own` its programs are in the larger run.
- The whole analysis is for the DuckDB dialect, on Windows.

---

## 10. Files

All under `probes/sql/` and `tools/reference/` (see the note at the top). Python: `python -X utf8 -B`.

| file | what |
|---|---|
| `11-duckdb-sql.md` | this report |
| `resultlib.py` | loads the reference; `Redirect` (stop files); `PlanOf`; `Encode`, `Canon`, `CompareRows`; `InlineTypes`; `ModelRun` (the loop's rule); `PythonConnection`; `CliConnection` (the 2.0.1 CLI as a process) |
| `dump_results.py [--goals Test\|own] [--kinds corpus,golden] [--only RE] [--plans] [--model] [--cli] [--inline]` | the oracle (§5). `out/results/` (`Test` and goldens, with plans and cross-checks), `out/results-own/` (every own predicate), each with `manifest.json`, `summary.txt`; logs `out/dump_results.log`, `out/dump_results_own.log` |
| `probes/show.py <file.l> <Pred> [--cli]` | the reference's SQL of a goal and its rows on both versions |
| `probes/both.py <file.sql>` | each labelled statement on 1.5.2 and 2.0.1, `DIFF` where they differ |
| `probes/sem_numbers.sql`, `sem_values.sql`, `sem_statements.sql`, `sem_more.sql` → `probes/out/*.txt` | literals and arithmetic; strings, lists, structs, NULLs, named types; the combine pin, names, unnest, union, grouping, state tables, `drop type cascade`, lambdas; keywords, bag equality, macros |
| `probes/sem_fixes.sql` → `probes/out/sem_fixes.txt` | the replacements of §7 and the mappings of D7 on both versions |
| `probes/functions.py` → `probes/out/functions.txt` | 104 small programs: every operator, built-in, aggregate and construct of §1, the SQL and the rows on both versions |
| `probes/bulk_functions.py` → `probes/out/bulk_functions.txt` | which bulk names exist in DuckDB |
| `probes/portal_type.py` → `probes/out/portal_type.txt` | §2.7 |
| `probes/cli_time.py` | the CLI as a host over the 120 goals |
| `probes/progs/e1_literals.l`, `e1_list_of_lists.l`, `s1_header.l`, `s2_names.l` → `probes/out/*.txt` | literals; column names; names that need quotes |
| `probes/out/psql_game_test.txt`, `single_stop_order*.v201.csv` | the DECIMAL failure; 03's one-statement loops on 2.0.1 |
| `hosts/shared/PlanRunner.cs` | the C# prototype: `ISqlHost`, the loop's rule over the reference's plans, the comparison of §5.4 |
| `hosts/ducknet/` | the DuckDB.NET host (`net10.0;net11.0`) |
| `hosts/tealhost/`, `hosts/teal-src/` | the Teal host (`net11.0`) and the copy of `src/Teal`, `src/Teal.Native` of `v2.0-cyanoptera` it references |
| `hosts/run.txt` | the output of both hosts over `out/results` (`hosts/*/bin`, `obj` are build output) |
