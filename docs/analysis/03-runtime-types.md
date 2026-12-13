# 03 — Logica runtime, execution planner (Concertina) and type inference

Groundwork for the C# 14 / .NET 10 port ("Logicanet", DuckDB only, running inside DuckDB).
Source analysed: `D:\repos\logica` at `dd47d30`. Nothing was written inside `D:\repos`.

How things were checked:

- The Logica reference ran on Python 3.12 + duckdb 1.5.2, through an instrumented driver that logs every `sql_runner` call and every stop-file read (`03-artifacts/tools/trace_run.py`). Stop files were redirected from `/tmp` to the scratchpad by monkey-patching at run time.
- Single-statement feasibility (section 3) was tested on the **DuckDB 2.0.1 CLI** (`D:\repos\fabricator-extension\build\release-v2\duckdb.exe`), as instructed.
- `logica.py` itself does not start on this Windows machine: `tools/proposition_repl.py:20` imports `readline`. I called `tools/run_in_terminal.py` directly instead (`compile_plan.py`, `exec_plan.py`).
- "Verified" below means I ran it. Anything not run is marked **unverified** or **derived**.

Artifacts: `<scratchpad>\analysis\03-artifacts\` with subfolders `traces`, `plans`, `sql`, `tools`.

---

## 0. Headline findings

1. **On DuckDB, every recursive program is executed by a Python host loop.** `UnfoldRecursion` switches the default to `mode = 'diamond'`, depth 32, when the engine is DuckDB (`compiler/universe.py:751-757`). Recursion is then compiled to an `@Iteration` over `CREATE OR REPLACE TABLE` statements, which Concertina repeats.
2. **Loop termination is data-dependent only through a file.** DuckDB writes the stop table with `COPY … TO '/tmp/logical_stop_<time>_<pred>.json'`; Python stops when that file is non-empty (`common/concertina_lib.py:238-254`). Otherwise loops end on a static repetition count.
3. **Fixpoint detection is done in SQL**, as bag equality of two sorted `ARRAY_AGG`s over the whole table before and after the sweep (`compiler/dialect_libraries/recursion_library.py:258-267`), surfaced through the same stop file.
4. **Each sweep recomputes the whole relation** (`T := F(T)`, naive iteration). It is not semi-naive.
5. **Every loop shape Logica emits for DuckDB can be written as one DuckDB 2.0.1 statement.** A recursive CTE carrying a control row reproduced `duckdb_diamond_stop_order_test` row for row (60 rows), including a scheduling quirk. What cannot be collapsed is side effects, not recursion.
6. **The production type checker is `type_inference/research/infer.py`.** The non-"research" graph/intersection code is legacy and only reached from its own tests. Type inference is effectively mandatory for DuckDB. There is no schema retriever for DuckDB.
7. **The saved-plan JSON** (`logica compile` / `execute`, commit `dd47d30`) is a good differential-testing boundary. It has a verified bug: re-executing a plan that has a stop signal returns wrong results, because the stale stop file is never deleted.

---

## 1. Execution model

### 1.1 Two host paths

| Path | Entry | What goes to DuckDB |
|---|---|---|
| Script (`use_concertina=False`) | `logica_lib.RunPredicate` → `RunQuery` (`common/logica_lib.py:137-152`, `120-125`) | One multi-statement string (preamble + `CREATE OR REPLACE TABLE` per `@Ground` + final `SELECT`) in a single `connection.sql(sql).df()` call |
| Concertina (`use_concertina=True`) | `run_in_terminal.Run` (`tools/run_in_terminal.py:133-177`); CLI `run` / `run_to_csv` (`logica.py:252-285`); Colab (`colab_logica.py:481-484`) | A plan: one call per preamble, one call per node execution, loops driven by Python |

The test harness picks the path in `common/logica_test.py:166-172`. With `use_concertina=True`, `user_flags` are not passed through.

The script path is **wrong for any program with iterations**: each loop body appears once in the script.

- Verified: `tc_default.l` (transitive closure, default DuckDB recursion) returns 8 rows through `logica_lib.RunPredicate` and 12 rows through Concertina.
- The CLI guards only part of this. `print` prepends `SELECT Error("This program requires iteration via Concertina engine.")` (`logica.py:389-393`) and `run_raw_sql` refuses (`logica.py:397-403`). `logica_lib.RunPredicate` has no guard.

So "one statement" holds only for non-recursive programs without `@Ground`, plus a preamble call.

### 1.2 What the compiler hands the runtime

`LogicaProgram.FormattedPredicateSql(pred)` fills `program.execution`, a `Logica` object (`compiler/universe.py:64-101`, `1114-1176`):

- `preamble`: a multi-statement setup script (`universe.py:182-222`), plus the typing preamble (`universe.py:1086-1088`).
- `table_to_export_map`: node name → SQL. Materialised (`@Ground`) predicates get `CREATE OR REPLACE TABLE <ground> AS <select>;` with an optional `COPY <ground> TO '<file>';` appended (`universe.py:1377-1443`, keyword at `1410-1421`). The main predicate gets its bare `SELECT`.
- `dependency_edges` (materialised node → consumer) and `data_dependency_edges` (external table → consumer) (`universe.py:1381-1383`, `1494-1496`).
- `iterations`, from `@Iteration` annotations: `{predicates, repetitions, stop_signal, stop_cadence, mode}` (`universe.py:313-331`), plus an optional `plan` object for neural/socratic modes (`universe.py:1082-1084`).
- Iteration closure: if one member of an iteration is needed, all members are compiled (`universe.py:1090-1107`).

Predicates that are not `@Ground`ed never become nodes. They are inlined as subqueries or `WITH` CTEs (`universe.py:1480-1497`, `1445-1470`).

### 1.3 Concertina: graph, node kinds, scheduling

`BuildConcertina` (`concertina_lib.py:566-633`) turns executions into data:

- **Node** = `{name, type, requires[], action}` (`concertina_lib.py:568-600`).
  - `type: "data"`: an external table. `action.launcher = "none"`, a no-op.
  - `type: "intermediate"`: `launcher: "query"`, SQL is `CREATE OR REPLACE TABLE …`.
  - `type: "final"`: `launcher: "query"`, SQL is a `SELECT` whose rows are fetched.
- When several final predicates are requested and one is also an intermediate of another, its materialising node is renamed `⤓P` (`concertina_lib.py:613-618`). Verified with `multi.py`: `Two` is then computed twice, once as `⤓Two` (table) and once as `Two` (final select from scratch).
- A grounded predicate requested as the main predicate is not materialised; only its `SELECT` runs (verified, `ground_final.l`).

Execution (`ExecuteConcertina`, `concertina_lib.py:644-670`):

1. Run every distinct preamble string, non-final (`:662-664`).
2. `UnderstandIterations` (`:145-198`). Members of an iteration are split into an upper and lower half; diamond mode puts everything in the upper half (`:171-180`). Each member's `requires` is widened by the union of its half's external requirements (`:189-198`), so everything a loop needs is ready before its first member runs.
3. `SortActions` (`:86-143`): a deterministic topological order. Non-loop nodes and the first member of each loop are schedulable; when a loop's first member becomes eligible, all its members are appended in `@Iteration` order. Ties break lexicographically.
4. `Run` (`:333-336`) pops the head of the queue and executes it strictly sequentially, one `sql_runner` call per node execution (`:275-292`, `:37-53`).
5. After a loop member runs, `UpdateStateForIterativeAction` (`:256-273`) does:
   - `count += 1`;
   - if `count >= repetitions`, the member is complete;
   - else if the stop signal fires, the member is complete and marked stopped;
   - else the member is re-inserted after the contiguous run of same-loop actions at the queue head, i.e. at the end of the current sweep.
6. A third node kind exists: if `iterations[i]['plan']` is set, the whole loop is handed to a Python object, `plan.Run(sql_runner, progress)` (`:281-283`, `:294-331`, `:55-66`). That is the neural (JAX) and socratic (C++ subprocess) path; see section 4.

### 1.4 How iterations end

- **Static count.** `repetitions` comes from `@Recursive(P, N)`. "∞" (`-1`) becomes 1,000,000,000 (`compiler/functors.py:821-822`). Flat-iterative mode stores `(depth + 1 - ignition) // 2 + 1` (`recursion_library.py:361`), which is 499,999,999 for ∞.
- **Stop signal** (`concertina_lib.py:238-254`):
  - `stop_signal` is a file path. After each member execution the host checks `os.path.isfile` and reads the file; non-empty means stop.
  - It is checked only when `count % stop_cadence == 0`.
  - Once seen, the signal is latched in `wrench_in_gears`.
  - The host never parses the file and never compares tables or row counts.
- **Scheduling quirk (verified in traces).** The check happens per member, after it runs. When the stop member fires in sweep *k*, members after it finish sweep *k*, and members before it run once more (*k*+1 times). Example: in `duckdb_diamond_stop_order_test`, `N_diamond` runs 10 times while `Stop_diamond` and `PN_diamond` run 9. A faithful port must reproduce this.

### 1.5 The stop-file mechanism in detail

- The path is generated at compile time: `'/tmp/logical_stop_%s_%s.json' % (str(time.time()).replace('.', ''), stop)` (`recursion_library.py:203-206` for diamond, `322-326` for flat).
- It is wired in twice:
  - `@Ground(<stop>_diamond, <stop>_portal, copy_to_file: "<path>")` (`recursion_library.py:210-217`), which appends `COPY <table> TO '<path>'` to the stop member's statement (`universe.py:1419-1421`). `copy_to_file` is DuckDB-only (`universe.py:412-416`).
  - `@Iteration(…, stop_signal: "<path>")` (`recursion_library.py:271-281`).
- DuckDB infers JSON from the extension. An empty table gives a 0-byte file; otherwise NDJSON such as `{"atom":"yes"}` (seen in traces).
- **Verified bug.** `plan_exec.Exec` run twice on the same saved plan gave `[14]` then `[4]` for `duckdb_stop_test`, and 45 then 17 rows for `duckdb_diamond_fixpoint_tc_test`. The file from run 1 stops run 2 immediately. A fresh compile gets a fresh timestamped name, which hides the bug in the normal path. Differential tests must delete the stop file before each execution.
- On Windows `/tmp/...` resolves to the current drive root (`D:\tmp` here, which exists). Behaviour without that directory is unverified.

---

## 2. Recursion at run time

### 2.1 Which style is chosen

`RecursiveAnalysis` (`compiler/functors.py:780-841`) picks one style per recursive component:

| Style | Chosen when | Result |
|---|---|---|
| `diamond` | `mode` is `diamond`, `neural` or `socratic`. This is the default on DuckDB (`universe.py:751-757`, `functors.py:827-830`) | Host loop, in-place tables |
| `iterative_horizontal` | `mode: "iterative"`, or depth > 20 on other engines (`functors.py:831-835`) | Host loop, ping-pong tables |
| `vertical` / `horizontal` | Otherwise; default on other engines, depth 8 (`functors.py:836-839`) | Pure unrolling, no loop |

On DuckDB, unrolling is reachable only by writing `@Recursive(P, N, mode: null, iterative: false)` (verified, `tc_vertical.l`).

### 2.2 Unrolled recursion (no host loop)

- `P_r0 … P_rN` functor copies (`recursion_library.py:19-34`, `64-101`) are inlined as a chain of CTEs in one `SELECT`.
- Verified: `tc_vertical.l` at depth 4 makes 2 runner calls (preamble + one 3,594-char `SELECT`).
- Depth 32 gives a 27 KB statement, compiled in 0.8 s and run in 0.4 s on 2.0.1.
- At depth 100 the Python compiler dies with a recursion-limit error; the reference suggests `sys.setrecursionlimit` (`universe.py:1516-1520`).

### 2.3 Diamond (DuckDB default)

Generated program (`recursion_library.py:150-282`), for component members `p` in `DiamondOrder` (main first, then stop, then greedy; `:103-126`):

- `p_portal`: an empty, correctly typed table seeded from `TypeRepr` literals (`:129-147`). SQL is `CREATE OR REPLACE TABLE logica_home.p_portal AS SELECT 0 AS col0 … WHERE (1 = 0)`.
- `p_diamond`: the rules of `p` reading `*_portal`, grounded **to the same table** as `p_portal` (`:215-217`). Each execution is `CREATE OR REPLACE TABLE logica_home.p_portal AS <F_p(portals)>`, an in-place Gauss–Seidel update.
- `@Iteration(main_diamond_iter, predicates: [...], repetitions: N, mode: "diamond"[, stop_signal])` (`:279-281`).
- Final pass: `p := p_ROne(...)` reading the iterated tables (`:232-253`). It is normally inlined into the consumer's `SELECT`.
- With `-1`/∞ and no user stop, fixpoint scaffolding is added (`:198-200`, `:258-267`):
  - `main_before` copies the portal;
  - `main_fixpoint() :- Array{r -> r :- main_before(..r)} == Array{r -> r :- main_diamond(..r)}` is the stop predicate.

Python runs the sweep loop; each member execution is one statement.

**Trace: `duckdb_diamond_fixpoint_test`** (41 calls; `traces/trace_duckdb_diamond_fixpoint_test.txt`)

```
#1  preamble (schema, struct types, sequence)
#2  CREATE OR REPLACE TABLE logica_home.N_portal AS SELECT 0 AS col0 FROM … WHERE (1 = 0);
-- sweep, repeated:
#3  CREATE OR REPLACE TABLE logica_home.N_before AS SELECT N_portal.* FROM logica_home.N_portal AS N_portal;
#4  CREATE OR REPLACE TABLE logica_home.N_portal AS SELECT * FROM (
      SELECT ((N_portal.col0) + (1)) AS col0 FROM logica_home.N_portal AS N_portal WHERE (N_portal.col0 < 10)
      UNION ALL SELECT 0 AS col0) AS UNUSED_TABLE_NAME;
#5  CREATE OR REPLACE TABLE logica_home.N_fixpoint AS SELECT E'yes' AS atom FROM (SELECT 'singleton' as s) …
      WHERE ((SELECT ARRAY_AGG(… N_before … order by …) FROM logica_home.N_before …)
           = (SELECT ARRAY_AGG(… N_diamond … order by …) FROM logica_home.N_portal AS N_diamond …));
    COPY logica_home.N_fixpoint TO '…/logical_stop_…_N_fixpoint.json';
    [host] read stop file -> '' => continue
…   sweeps 2..12 identical; after #38 the file is '{"atom":"yes"}\n' => stop
#39 N_before (13th run)   #40 N_diamond (13th run)      <- the scheduling quirk
#41 final: WITH t_0_N AS (<F_N over logica_home.N_portal>) SELECT N.col0 AS col0 FROM t_0_N AS N ORDER BY col0
```

Other verified call counts:

- `duckdb_diamond_fixpoint_tc_test`: 35 calls (10 sweeps × 3 + 2 extra).
- `duckdb_diamond_abc_test`: 35 calls (3 portals + 10 × 3). Result 30.
- `tc_default.l` (no annotation): 35 calls (portal + 32 identical sweeps + final).

Two consequences of the fixpoint rule:

- The comparison is **bag** equality. Non-`distinct` recursive rules over cyclic data never converge and run to the 1e9 cap (derived, not run).
- `ARRAY_AGG` over an empty table is `NULL`, and `NULL = NULL` is `NULL` (verified on 2.0.1). A recursion whose fixpoint is the empty relation therefore never raises the stop signal (derived).

**Trace: `duckdb_diamond_stop_order_test`** (user stop; 32 calls)

Loop order is `[N_diamond, Stop_diamond, PN_diamond]`.

```
#2 N_portal seed   #3 PN_portal seed
-- sweep:
#4 CREATE OR REPLACE TABLE logica_home.N_portal AS <F_N(N_portal)>
#5 CREATE OR REPLACE TABLE logica_home.Stop_portal AS SELECT E'yes' AS atom … WHERE (SELECT MAX(…) FROM N_portal) = (SELECT MAX(…) FROM PN_portal);
   COPY logica_home.Stop_portal TO '…Stop.json';
#6 CREATE OR REPLACE TABLE logica_home.PN_portal AS SELECT N_portal.logica_value … FROM logica_home.N_portal
…  stop seen after Stop_diamond in sweep 9; PN_diamond finishes sweep 9; N_diamond runs a 10th time
#32 final SELECT (F_N over N_portal, ORDER BY logica_value, col0) -> 60 rows
```

### 2.4 Flat iterative (`mode: "iterative"`)

Generated program (`recursion_library.py:285-365`):

- `p_ifr0 … p_ifr{k-1}` ignition steps, each `@Ground`ed. `k = |component| + 3`, adjusted for parity (`functors.py:670-693`).
- Step `k-2` is grounded onto the table of step `k-4`, so two tables alternate.
- The loop covers `[p_ifr{k-3}…, p_ifr{k-2}…]` (upper then lower half).

**Trace: `duckdb_stop_test`** (30 calls)

```
#1 preamble   #2 CREATE OR REPLACE TABLE logica_home.N_ifr0 …   #3 … N_ifr1 …
-- sweep (4 members):
#4 N_ifr2:  CREATE OR REPLACE TABLE logica_home.N_ifr2 AS <F_N(logica_home.N_ifr1)>
#5 S_ifr2:  CREATE OR REPLACE TABLE logica_home.S_ifr2 AS SELECT E'yes' … FROM logica_home.N_ifr1 WHERE (… > 10); COPY logica_home.S_ifr2 TO '…_S.json';
#6 N_ifr3:  CREATE OR REPLACE TABLE logica_home.N_ifr1 AS <F_N(logica_home.N_ifr2)>     <- writes N_ifr1's table
#7 S_ifr3:  CREATE OR REPLACE TABLE logica_home.S_ifr1 AS … FROM logica_home.N_ifr2 …; COPY … same file
…  stop seen after S_ifr2 in sweep 6; N_ifr3 and S_ifr3 finish sweep 6; N_ifr2 runs a 7th time
#29 CREATE OR REPLACE TABLE logica_home.N AS <F_N(logica_home.N_ifr1)>
#30 final SELECT -> (True, True, [14])
```

`duckdb_iteration_closure_test`: 96 calls, 14 repetitions × 6 members; result 30.

### 2.5 Where the bytes are

- All relation data stays in DuckDB, as ordinary (non-TEMP) tables in schema `logica_home` of the connection's default catalog.
- Tables are replaced on every member execution and are **never dropped** at the end.
- The host holds only the final predicate's rows (`fetchall`) and the stop-file text.

---

## 3. Can a plan be a single DuckDB statement?

Tested on DuckDB 2.0.1 CLI (`03-artifacts/sql/`).

### 3.1 What DuckDB 2.0.1 accepts

| Test | Result |
|---|---|
| Linear TC, `WITH RECURSIVE … UNION` (`t01`) | Correct |
| Non-linear TC, two references to the CTE, plain `UNION` (`t02`) | **Silently wrong**: 21 pairs instead of 36. The recursive reference sees only the last iteration's rows |
| Non-linear TC with `USING KEY` + `recurring.tc` (`t02c`) | Correct: 36 |
| Aggregation in the recursive step (`t03`) | Accepted, correct |
| `NOT EXISTS` over the CTE in the step (`t04`) | Accepted |
| Mutually recursive CTEs (`t05`) | **Not supported**: catalog error |
| Mutual recursion as one tagged CTE (`t05b`) | Works |
| Nested `WITH` in the step, several references, scalar subqueries, counter (`t06`) | Works: 32 sweeps |
| Fixpoint test inside the step (`t07`) | Works: stops by data |
| User stop condition inside the step (`t07b`) | Works |
| `USING KEY` keeps only the latest row per key (`t08`) | Works |
| Gauss–Seidel A→B→C with `Max=` (`t09`) | A = 27 after 10 rounds, matching the comment in `duckdb_diamond_abc_test.l` |
| Recursive CTE inside a joined subquery (bind_replace shape) | Works |
| Logica-generated SQL (`typed3`, `tc_default`, unrolled depth 32) | Runs unchanged on 2.0.1 |

### 3.2 The lowering that matches Logica

Logica's loop is `state := F(state)` for a fixed tuple of tables. That maps onto a recursive CTE whose working table is the complete previous state:

- **State**: tagged rows `(tag, it, …columns)` for every loop member, plus one control row `('#', it, stopped)`.
- **Step**: a nested `WITH` rebuilds each `*_portal` view from the state, evaluates members in loop order (later members read the fresh CTEs, which gives Gauss–Seidel), and evaluates the stop predicate.
- **Control row**: re-emitted only while `it + 1 < repetitions` and not stopped. It also keeps the recursion alive when a relation is legitimately empty, since a recursive CTE ends on an empty step.
- **Result**: rows of the last `it`, followed by Logica's final pass.

Verified:

- `sql/single_stop_order.sql` reproduces `duckdb_diamond_stop_order_test` exactly (60 rows, diff-identical), including the extra partial sweep.
- `sql/single_stop_order_key.sql`, the `USING KEY (tag)` variant with each relation stored as one `LIST<STRUCT>` and unchanged relations read from `recurring.st`, is also identical and keeps only the latest state.

Non-linear rules, aggregation and negation in the body are not obstacles here, because the step never relies on delta semantics. Rewriting to native semi-naive `UNION` is valid only for linear, monotone, set-semantics components, and only if Logica's depth cap is preserved. The default cap of 32 silently truncates deeper closures, and a faithful port must truncate too.

### 3.3 Cost (chain of 200 edges, TC to fixpoint, 20,100 result rows, 2.0.1)

| Variant | Wall time | Rows held |
|---|---|---|
| Native semi-naive `UNION` (not Logica semantics in general) | 0.24 s | 20,100 |
| Single statement, `UNION ALL` state | 2.4 s | 2,686,701 accumulated (every sweep kept) |
| Single statement, `USING KEY` + list state | 1.2 s | latest state only |
| Host loop emulation, 201 sweeps × 3 statements in one CLI script | 3.1 s | latest tables |

These are single runs including process start; treat them as rough.

### 3.4 Classification

**Single-statement expressible**

- Non-recursive programs. Named struct types from the preamble can be replaced by inline `STRUCT(...)` types (unverified).
- `@Ground` used only as a materialisation barrier: a materialized CTE (unverified).
- Unrolled recursion, bounded by statement size.
- Diamond with static count (the DuckDB default).
- Diamond with fixpoint (∞).
- User `stop:` predicates, including `stop_cadence` (derived, not tested).
- Flat-iterative ping-pong with ignition prefix (derived, not tested; same lowering with Jacobi reads).
- Multi-member components via tagged state.

**Needs a host statement or loop**

- Persisted `@Ground` outputs, `overwrite: false`, and `copy_to_file` (`COPY`).
- `@AttachDatabase`, `LOAD` extension, `set threads` (preamble DDL).
- `UniqueNumber()`, which uses `nextval('eternal_logical_sequence')` and needs the sequence created first. Its values also differ between an inlined CTE and a materialised table.
- Several output predicates sharing materialised intermediates: one statement per output otherwise recomputes them.
- Clingo UDFs and neural/socratic plans (Python/C++ computation).
- Progress display.
- Any member column whose type is unknown at compile time: the tagged state needs concrete types, so the catalog must be consulted at bind.

---

## 4. Runtime hooks: everything the host does besides sending SQL

| Hook | What happens | Where |
|---|---|---|
| Connection | `duckdb.connect(config={'allow_unsigned_extensions': 'true'})`, in-memory, new per run | `common/duckdb_logica.py:42-47` |
| Preamble | `create schema if not exists logica_home`; `drop type if exists … cascade; create type … as struct(...)` for the empty record and every inferred record type; `create sequence if not exists eternal_logical_sequence` (skipped for MotherDuck); `set threads`; `LOAD '<ext>'` | `universe.py:182-222`, `225-234`; `infer.py:793-836` |
| Attached databases | `DETACH DATABASE IF EXISTS k; ATTACH DATABASE 'v' AS k [(TYPE SQLITE)]` from `@AttachDatabase` | `universe.py:269-292` |
| Python UDFs | Only with `@Engine("duckdb", clingo: …)`: `RunClingo`, `RunClingoFile`, `RunClingoTemplate`, `RunClingoFileTemplate`, `CompileClingo`, `Clingo` via `connection.create_function`. These compute on data in Python | `duckdb_logica.py:48-59`, `63-218` |
| `PrintToConsole` | Compiles to `SqlExpr("PrintToConsole({message})")` but nothing registers it for DuckDB. Verified: `Catalog Error: Scalar Function with name printtoconsole does not exist` | `duckdb_library.py:25` |
| `@CompileAsUdf` | Emits BigQuery-style `CREATE TEMP FUNCTION … ANY TYPE`; the DuckDB test is commented out ("There are not UDFs in DuckDB") | `universe.py:1055`; `integration_tests/run_tests.py:311-314` |
| File reads | `ReadFile` is DuckDB's `read_text` in SQL; stop files are read by Python | `duckdb_library.py:46`; `concertina_lib.py:247-254` |
| File writes | `COPY table TO file` for `copy_to_file` and stop signals | `universe.py:1419-1421` |
| Flags | `${flag}` text substitution at compile time, looped to a fixed point (max 100) | `universe.py:236-255`, `1178-1196` |
| Result fetching | Concertina: `cur = connection.sql(sql); cur.columns, cur.fetchall()` then Python `ArtisticTable`/`Csv`. Script path: `.df()` (pandas) then `DataframeAsArtisticTable` | `run_in_terminal.py:114-121`; `logica_lib.py:124-125` |
| Colab | `.df()`, then float64 columns holding only integral values are cast to int in Python; `DB_CONNECTION.register(name, dataframe)` exposes pandas frames as tables; results pushed into the IPython namespace | `colab_logica.py:195-205`, `291-293`, `494-495` |
| Neural / socratic loops | Whole loop runs outside SQL. Socrates exports inputs as CSV, runs a C++ engine, writes results back to the portal tables. Neural runs JAX tensors. Optional features, not needed for a faithful SQL core | `compiler/socratic_logica.py:17-29`; `socrates/socratic_run.py`; `compiler/neural_logica.py:17-58` |
| Progress display | Terminal/graphviz/HTML rendering | `concertina_lib.py:338-539` |

Contrast with other engines:

- SQLite registers about 30 Python functions and aggregates, including `PrintToConsole`, `ReadFile`, `WriteFile`, `ArgMin` (`common/sqlite3_logica.py:277-310`).
- PostgreSQL registers composite types per connection and post-processes rows with `DigestPsqlType` (`common/psql_logica.py:29-72`).
- DuckDB needs neither.

---

## 5. Type inference

### 5.1 Production versus research

- **Production**: `type_inference/research/infer.py`, `reference_algebra.py`, `types_of_builtins.py`.
  - Imported by `compiler/universe.py:40`, `logica.py:53`, `common/logica_lib.py:33`, `tools/run_in_terminal.py:34`, `colab_logica.py:35`.
  - Last touched 2026.
- **Legacy, not on the compile path**: `type_inference_service.py`, `types_graph_builder.py`, `types/`, `intersection.py`, `built_in_functions_types.py`, `inspectors/`.
  - Imported only by `type_inference/tests/*`; last touched 2023.
  - Algorithm: a per-predicate graph of expressions with edges (`Equality`, `EqualityOfElement`, `FieldBelonging`, `PredicateArgument`), iterated to a fixed point with `Intersect` (`type_inference_service.py:66-117`; `intersection.py:42-80`). External tables are typed through SQLAlchemy inspectors for Postgres and SQLite.
- **Schema retrieval for the `build_schema` command only**: `type_retrieval_service_discovery.py` plus the psql and BigQuery retrievers.
  - They query `information_schema.columns` / `pg_type` and write a `<file>_schema.l` with `~ {col: Type}` hints (`type_retrieval_service_base.py:63-80`; `psql_type_retrieval_service.py:38-47`).
  - **No DuckDB retriever exists**; other engines raise `UnsupportedEngineException` (`type_retrieval_service_discovery.py:56-57`).

### 5.2 What the production checker does

- **Input**: the parsed rule AST (JSON dicts), after recursion unfolding, `@Make` expansion and library rules (`universe.py:805-820`). It runs a second time per compiled rule on the `RuleStructure` after predicate injection (`TypeInferenceForStructure`, `universe.py:1292-1302`; `infer.py:531-611`).
- **Algorithm**: destructive unification over `TypeReference` cells, not a constraint graph.
  - Every expression node gets a fresh `Any`; variables share one cell per rule, with scoping for combine expressions (`infer.py:283-292`, `665-695`).
  - Walks then unify: literals, built-in and already-typed predicate signatures (copied per call site, so polymorphic), `=` unifications, field access (open records), record literals (closed records), list literals, `in`, combines, `if/then/else`, and `TypeRepr` (`infer.py:297-509`).
  - `Unify` orders types by rank: `Any < Singular < Sequential < Num < Str < Bool < Time < list < OpenRecord < ClosedRecord`. A mismatch stores `BadType` in both cells (`reference_algebra.py:196-334`).
  - Predicates are processed in order of dependency "complexity", one pass, each head unified into the predicate's signature (`infer.py:152-219`, `235-261`). There is no fixpoint; recursion has already been unfolded.
- **Output**:
  - `node['type']` on every expression: `the_type`, `rendered_type`, `type_name` (records: `logicarecord<md5 % 1e9>`), `element_type_name` (lists) (`infer.py:743-763`, `697-701`).
  - `predicate_signature` per predicate.
  - `typing_preamble` with the `create type` statements.
- **External tables**: predicates without rules are left untyped; their columns stay `Any`. Nothing is read from the database at compile time. Users add `~` hints.
- **Errors**: `TypeErrorChecker` finds the first `BadType`, preferring a variable over a literal (`infer.py:623-662`, `47-59`), and raises `TypeErrorCaughtException`. Verified message for `T(1); T("a")`: "Type analysis: … Expression "a" is implied to be Str and simultaneously Num, which is impossible."

### 5.3 Does DuckDB compilation need it?

Yes, in practice. It is on by default for psql, duckdb and clickhouse (`universe.py:369-386`) and can be turned off with `@Engine("duckdb", type_checking: false)`.

- **List literals** are emitted as `[…]::<elem>[]`. Without an element type, compilation fails with "Type is needed, but not determined…" (`compiler/expr_translate.py:270-292`). Verified with type checking off, and with `[x]` where `x` comes from an untyped external table.
- **Empty lists**: `[]::logicarecord574638620[]` (verified).
- **Nested record lists**: `[{c: E's'}]::logicarecord980817472[]`; these named types need the preamble's `create type`.
- **`Cast(x, {record})`**: `::<type_name>` (`expr_translate.py:597-609`).
- **`TypeRepr`**: typed dummy literals that seed diamond portal tables (`expr_translate.py:308-333`). Diamond recursion therefore cannot compile without inferred signatures.
- **`@OrderBy` column check** uses signatures (`universe.py:861-884`).
- **Not needed for**: record literals (`{a: …}`, `expr_translate.py:418-423`) and `null` (emitted as bare `null`, verified).

Because the preamble drops and recreates types on every run, a port that renders types structurally can drop the preamble for most programs.

---

## 6. The saved-plan JSON (commit `dd47d30`)

Written by `run_in_terminal.Compile` (`tools/run_in_terminal.py:180-220`); executed by `tools/plan_exec.py:61-83` without the compiler. CLI: `logica <file.l> compile <Pred> <out.json>` and `logica <plan.json> execute` (`logica.py:228-249`).

Real plans are in `03-artifacts/plans/` (`duckdb_stop_test`, `duckdb_diamond_fixpoint_tc_test`, `duckdb_diamond_abc_test`). All three executed correctly through `plan_exec` on the first run.

```jsonc
{
  "engine": "duckdb",                  // plan_exec accepts "duckdb" | "sqlite"
  "predicate": "Test",                 // whose (header, rows) is returned
  "config": [                          // nodes
    { "name": "TC_portal",             // predicate name; "⤓P" or "__drop__T" variants exist
      "type": "intermediate",          // "data" | "intermediate" | "final"
      "requires": [],                  // node names; emitted from a Python set
      "action": { "predicate": "TC_portal", "launcher": "query",   // "query" | "none"
                  "engine": "duckdb",
                  "sql": "CREATE OR REPLACE TABLE logica_home.TC_portal AS SELECT …;" } },
    { "name": "TC_fixpoint", "type": "intermediate", "requires": ["TC_before", "TC_diamond"],
      "action": { …, "sql": "CREATE OR REPLACE TABLE …;COPY logica_home.TC_fixpoint TO '/tmp/logical_stop_…json';" } },
    { "name": "Test", "type": "final", "requires": ["TC_diamond"], "action": { …, "sql": "WITH … SELECT …" } }
  ],
  "preambles": ["-- Initializing DuckDB environment.\ncreate schema …"],   // sorted; each is a multi-statement script
  "iterations": {
    "TC_diamond_iter": {
      "predicates": ["TC_before", "TC_diamond", "TC_fixpoint"],   // ordered: the sweep order
      "repetitions": 1000000000,       // static cap; 1e9 means ∞ (499999999 for flat mode)
      "stop_signal": "/tmp/logical_stop_17971710312076106_TC_fixpoint.json",   // or null
      "stop_cadence": null,            // int or null (treated as 1)
      "mode": "diamond"                // "diamond" | null (flat: halves)
      // "plan": {...}                 // only for socratic iterations: SocraticPlan.Data()
    }
  },
  "final_predicates": ["Test"]
}
```

Notes for differential testing:

- A node's `sql` may hold several `;`-separated statements, prefixed by per-predicate UDF definitions (`concertina_lib.py:620-621`).
- `data` nodes have `action = {predicate, launcher: "none"}` and no `sql`.
- `requires` holds raw dependency edges only. Loop-closure requirements are added by the executor (`concertina_lib.py:186-198`).
- The file is not byte-stable. `requires` and `data` node order come from set iteration (derived from the code, not tested), and the stop path embeds `time.time()`. Normalise before comparing.
- Table names are baked into the SQL text.
- The stale stop-file bug applies (section 1.5).
- Whether a neural plan implements `.Data()` is unverified.

---

## 7. Recommendation for the C# design

### 7.1 Plan representation

Keep two layers.

**Layer A: a typed logical plan (the real IR).**

- `Relation` nodes, each a query tree or at least `SqlTemplate + RelationRef[]`, with table references kept symbolic instead of baked-in names.
- `Materialize(rel)` with a storage policy: `TempTable`, `Cte`, or `Persist(name, overwrite, copyTo)`.
- `Loop { Members[] ordered, MaxRepetitions, Stop: None | NonEmpty(member) | BagEqual(before, after), Cadence, Style: Diamond | PingPong, FinalPass }`.
- `Setup` steps: schema, types, sequence, attach, load.
- `Outputs[]`.
- Column types from type inference attached to every relation.

**Layer B: lowerings from A.**

1. **Host-loop executor.** Reproduces Concertina exactly: same sort, same per-member stop check, same "one more run" quirk. Replace the stop file with `SELECT EXISTS(SELECT 1 FROM <stop table>)` on the host connection, which removes the file and the stale-file bug. Run inside a table function on a second connection to the same database instance. Whether statements can be issued from bind/init on the caller's connection, and whether temp tables are visible across connections, is **unverified**; the extensions agent should confirm.
2. **Single-statement lowering for bind_replace.** Non-loop materialisations become materialized CTEs; loops become the control-row recursive CTE of section 3.2. Prefer the `USING KEY` form when many sweeps are expected. Fall back to (1) whenever the plan contains side effects, sequences, unknown column types, or more than one output.
3. **Concertina-JSON exporter.** Emit exactly the format of section 6 so `tools/plan_exec.py` can run C#-compiled plans and C# can run Python-compiled plans. This is the cheapest differential test.
4. **Incremental engine (later).** Consumes layer A. It needs rule-level algebra and stratification that opaque SQL strings cannot give.

The JSON alone is not enough as the internal IR: SQL is opaque, names are bound, and loop semantics live in the executor.

### 7.2 Worst case and where bytes live

| Mode | Statements | Where data lives | Main risk |
|---|---|---|---|
| Host loop | `members × sweeps` (up to 1e9 cap), each a `CREATE OR REPLACE TABLE` | `logica_home.*` tables in the user's catalog. In a file-backed database every sweep rewrites tables in the database file and they persist afterwards. Host memory: final rows only | Catalog and file churn; cross-run name collisions in `logica_home` |
| Single statement, `UNION ALL` | 1 | DuckDB working and result tables for the recursive CTE; all sweeps retained until the query ends (2.69M rows for a 20K result at 200 sweeps) | `sweeps × state` growth |
| Single statement, `USING KEY` + list state | 1 | One `LIST<STRUCT>` value per relation, latest only | Large single values; out-of-core behaviour unverified |
| Fixpoint check (all modes) | — | Two full-table sorted lists per sweep, inside DuckDB | `O(state)` memory and a sort per sweep |
| Unrolled | 1 | CTE pipeline | Statement size grows linearly with depth × rules |

For the port, use TEMP or uniquely named tables in host-loop mode and drop them at the end.
