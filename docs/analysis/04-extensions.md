# 04 — Logica extensions and side components (groundwork for Logicanet, C# 14 / .NET 10, DuckDB only)

Source: `D:\repos\logica` at `dd47d30` (2026-12-07). All citations are `file:line` relative to that root.
Everything below was established by reading the code; nothing was executed. Items I could not confirm from
the code are marked **[unverified]**.

---

## 0. Executive summary

| Component | What it really is | Hook into core | Recommendation |
|---|---|---|---|
| `compiler/neural_logica.py` (tensor part) | Compiles a recursive component / learning cone to JAX (or numpy) tensor programs; gradient descent over predicates | `@Recursive(P, mode: "neural")`, `@NeuralTarget(Loss, learn: [W])` | Out of scope. Leave the plan seam. |
| `compiler/neural_logica.py` (non-tensor helpers) | **Core** rule rewriting that happens to live in this file: `CompleteFunctorIslands`, `ParsePhase`/name protocol, `PlainFileRead`, `ExtractStructure` | Called unconditionally by `universe.py` | **Port `CompleteFunctorIslands` + naming helpers now.** |
| `compiler/socratic_logica.py` + `socrates/` | Native semi-naive Datalog evaluator (C++ **interpreter**, subprocess) for one recursive component; replaces the SQL iteration loop only | `@Recursive(P, mode: "socratic")` | Defer the engine, **design the seam now** (highest relevance for an in-DuckDB C# runtime). |
| `logica.py compile / execute`, `tools/plan_exec.py` (commit dd47d30) | Serialises the compiled execution plan (SQL stages + iterations + Socratic plan) to JSON; executes it without the compiler | CLI commands | **Port now** (small; gives an interop/differential-testing format). |
| `@Extension` + `tools/build_extension.py`, `make_aggregation.py`, `tranc.py` | Typed-**Python** → C++ transpiler → DuckDB C-API extension (scalar + aggregate functions) + generated `.l` header of `SqlExpr` wrappers. *Not* Logica → C++. | `@Extension("name")` → `LOAD` in the preamble | Port `@Extension` now (trivial). Never port the transpiler; in C# the functions are written in C#. |
| `compiler/tkp_logica.py`, `examples/extensions/tkp.*` | Top-k-proofs: probabilistic DNF values. SQL path = 3 extension functions + a user aggregation. `tkp_logica.py` is only the *learning* side used by `NeuralTargetPlan` | Name protocol (`TkpMakeFact` …), imported by `neural_logica` | SQL path: free once `@Extension` + custom aggregation work (needs the 3 functions as C# UDFs — defer). Learning path: out of scope. |
| `common/logix.py` | numpy-only tensor engine with reverse-mode autodiff, drop-in for `jax`/`jax.numpy` (for Pyodide) | `@Engine(..., tensor_engine: "numpy")` | Out of scope. |
| `common/clingo_logica.py`, `callclingo.py` | Renders Logica rules as ASP text ("Klingon"), runs clingo, exposes it as DuckDB Python UDFs | `@Engine("duckdb", clingo: {...})`, `couldbe/cantbe/shouldbe` rule denotations | Out of scope; seam documented in §8. |
| `common/platonic.py` | JSON-schema-like checker for Python dicts | only `type_inference/research/meta_types.py:19` | Never. |
| `common/intelligence.py` | LLM call (OpenAI / Gemini / llama.cpp) as a **SQLite** UDF | `sqlite3_logica.py:306`, `sqlite_library.py:52` | Never (not on DuckDB). |
| `common/graph.py`, `common/image.py` | Notebook visualisation (vis.js, matplotlib) | none | Never. |
| `tools/proposition_repl.py` | REPL that evaluates a proposition as a table | `logica.py … propositional_playground` | Defer (nice-to-have). |

Direction of the project (from `git log`, 40 commits back): DuckDB extensions (May 2026) → neural recursion / inference /
learning (Jul–Aug) → logix for the browser (Aug 8) → TKP (Aug 9 →) → Socrates native engine (Oct 14 →) → speed-ups (Nov) →
stand-alone compilation (Dec 7). The centre of gravity has moved from "Logica = SQL generator" to
"Logica = SQL generator **plus pluggable non-SQL executors for recursive components**, orchestrated by Concertina".
The C# core must therefore treat "an iteration executed by something other than SQL" as a first-class concept.

---

## 1. The one generic coupling point: iteration plans in Concertina

Everything non-SQL (neural recursion, neural learning, Socrates) uses the same mechanism:

1. **Unfolding** (`compiler/functors.py:801`): valid `@Recursive` modes are `{None, 'diamond', 'iterative', 'neural', 'socratic'}`.
   `neural` and `socratic` are unfolded exactly like `diamond` (`functors.py:826-829`), default to "until stabilisation"
   (`functors.py:819-824`, depth `-1` → `1000000000`), and pass the flags `neural=` / `socratic=` to the diamond functor
   generator (`functors.py:665-672`).
2. **Generated `@Iteration`** (`compiler/dialect_libraries/recursion_library.py:274-281`): the textual annotation gets
   `, neural: true` and/or `, socratic: true` appended. With these flags no SQL fix-point scaffolding (`X_before`,
   `X_fixpoint`) is generated (`recursion_library.py:198-200`), and for socratic the final predicate `P` is a plain copy
   of `P_diamond` instead of a last Gauss–Seidel pass (`recursion_library.py:233-246`).
3. **Plan compilation** (`compiler/universe.py:680-681`): after type inference
   `self.neural_plans = neural_logica.CompilePlans(self); self.neural_plans.update(socratic_logica.CompilePlans(self))`.
   A plan is "a pure function of the program" (`neural_logica.py:1163-1180`).
4. **Attachment** (`universe.py:1084`, `neural_logica.py:1183-1193`): each execution's `iterations[name]['plan'] = plan`.
5. **Execution** (`common/concertina_lib.py:281-283`): when Concertina reaches any action of an iteration that has a
   `plan`, it calls `RunIterationAsPlan` (`concertina_lib.py:294-330`) → `engine.RunPlan` → `plan.Run(sql_runner, progress=…)`
   (`concertina_lib.py:55-66`). The plan returns `stats` (`stats['iterations']` is displayed), exposes
   `plan.written_tables` (predicate → table); for members that are *final* predicates Concertina then runs
   `SELECT * FROM <written table>` instead of the member's SQL (`concertina_lib.py:319-326`).

So the contract of a plan is tiny:

```
plan.Run(sql_runner, progress=None) -> stats dict ({'iterations': n, ...})
plan.written_tables : {member_name -> physical table}
plan.Data()         : JSON-serialisable (only SocraticPlan has it — socratic_logica.py:751)
optional: plan.steps (display), plan.target / plan.learned / plan.input_tables (extra dependency edges,
          neural_logica.py:1196-1221), plan.observer (training watcher, neural_logica.py:2618-2672)
```

`sql_runner(sql, engine, is_final)` returns either `(header, rows)` or a DataFrame (`socratic_run.py:134-139`,
`neural_logica.py:1956-1968`). **All data exchange between a plan and the database goes through this one callable.**

**C# seam #1 (must exist from day one):**

```csharp
public interface IIterationPlan {
    string Name { get; }
    IterationStats Run(ISqlRunner runner, Action<int>? progress, CancellationToken ct);
    IReadOnlyDictionary<string,string> WrittenTables { get; }   // member -> table
    JsonNode? ToData();                                          // null = not serialisable
}
public interface IIterationPlanCompiler {                        // registered per @Recursive mode / @Iteration flag
    IIterationPlan? TryCompile(LogicaProgram program, string iterationName, IterationInfo iteration);
}
```

and the scheduler must (a) run the whole iteration through the plan when one is attached, (b) retire all member actions,
(c) re-read final members from `WrittenTables`.

---

## 2. `compiler/neural_logica.py` (4499 lines)

### 2.1 What it is
Module docstring `neural_logica.py:17-58`: "Neural execution of Logica: tensor recursion and learning."

* `@Recursive(P, mode: "neural")` — iterates the recursive cover of P "as a jitted tensor computation instead of a SQL loop".
* `@NeuralTarget(Loss, learn: [W], steps:, learning_rate:, epsilon:, optimizer: "gd"|"adam", precision:, sparse:, optimize: Min|Max)`
  (`neural_logica.py:2221-2255`) — trains predicates `W` by gradient descent of a scalar `Loss`; the rules of `W` are the
  initialisation; afterwards every reader of `W` sees the learned table.

Translation model (`neural_logica.py:26-34`): keys are indexed into dense axes (one axis per *column class* =
join-equivalence class of columns, `ColumnClasses` `neural_logica.py:218-253`), every relation is a pair of arrays
(support mask, values), a rule is broadcast + elementwise ops + a reduction in the semiring of its aggregation
(`+=`/`Min=`/`Max=`, `AGGREGATIONS` `neural_logica.py:93-97`); sum-of-product bodies compile to `einsum`
(`TryEinsumContraction` `neural_logica.py:3959`), with a sparse row form as an alternative (`SparseSupport`
`neural_logica.py:2789`, `SelectSparse` `:3565`). SQL NULL semantics are reproduced with validity masks (`:50-54`).

### 2.2 Hooks into the core — **the core depends on this module even when nothing neural is used**

`compiler/universe.py:36-37` imports `neural_logica` and `socratic_logica` unconditionally. `neural_logica.py:70-72`
imports `common.logix` and `compiler.tkp_logica` unconditionally, and `common/logix.py:47` does `import numpy as onp`
at module level. **⇒ numpy is an import-time dependency of the Python compiler today**, for every program.
(No `setup.py`/`requirements.txt` exists in this checkout, so the declared packaging dependencies are **[unverified]**.)

Calls made on every compile, in pipeline order:

| Stage | Call | Behaviour when program is not neural/socratic |
|---|---|---|
| before recursion unfolding | `RewriteNeuralTargets(rules)` — `universe.py:738`, def `neural_logica.py:622` | returns `rules` unchanged (`:632`) |
| before unfolding, on `functors.Functors(rules)` | `ExtractNeuralComponents(f)` — `universe.py:745`, def `:508` | `{}` |
| after `@Make` + dialect library appended | **`CompleteFunctorIslands(extended_rules)`** — `universe.py:647`, def `:959-1128` | **does real work for every diamond iteration** — see 2.3 |
| same place | `AppendAutoGrounds(extended_rules, self.functors)` — `universe.py:652`, def `:821` | early return (`:839`) |
| same place | `ExtractColumnClasses(extended_rules)` — `universe.py:657`, def `:320` | empty structure (`:331`) |
| after annotations rebuilt | `CheckNeuralPredicatesIterate(self.annotations)` — `universe.py:667`, def `:1131` | early return (`:1137`) |
| after type inference | `CompilePlans(self)` — `universe.py:680` | `{}` |
| per execution | `AttachPlans(...)` — `universe.py:1084` | no-op |
| after iteration closure | `AddLearningLoopDependencies(execution, translator)` — `universe.py:1112`, def `:1196` | no-op |

Annotation registration: `'@NeuralTarget'` and `'@Extension'` are in `Annotations.ANNOTATING_PREDICATES`
(`universe.py:155-163`). CLI: `logica.py … tensor_diagnostics` sets `LOGICA_TENSOR_DIAGNOSTICS` and runs (`logica.py:217-225`).
Env switches: `LOGICA_NEURAL_TRACE` (`neural_logica.py:56-57`), `LOGICA_TENSOR_ENGINE` (`:2702-2707`).

### 2.3 The part that is actually core: `CompleteFunctorIslands`

`neural_logica.py:959-1128`. Its own docstring and the comment at `universe.py:644-646` say it serves *any* diamond
recursion ("Diamond -> its @Iteration rule (SQL, neural, or Socrates)", `:980`; the selection condition at `:985-988`
accepts `mode == 'diamond'`). Since `diamond` is the **default recursion mode on DuckDB** (`universe.py:752-757`,
`default_mode = 'diamond'`, `default_depth = 32`), this function is on the plain DuckDB SQL path whenever a functor
(`@Make` / `:=`) copies a recursive predicate. It:

* finds copied diamonds by name (`X_diamond_fN`, `ParsePhase` `:278-290`);
* clones non-diamond iteration members (`X_before`, `X_fixpoint`) (`:1017-1029`);
* reroutes portal reads of the family onto `X_portal_fN` (`:1033-1036`);
* clones/renames `@Ground` rules, including renaming the stop-signal file (`:1041-1058`);
* clones island-internal auxiliaries that read state but were not copied by the functor (`:1059-1106`);
* clones the typed portal seed rule and its `@Ground` (`:1107-1114`);
* clones the `@Iteration` with the family's names (`:1115-1122`).

It was moved from "neural recursion" to "diamond recursion" in commit b776e6f (comment change in `universe.py`), with a
dedicated test `integration_tests/diamond_functor_test.py`. **The agents covering the core should confirm they have this
function in scope; it is easy to miss because of the file it lives in.**

Related *name protocol* which the code declares "a stable output format" (`neural_logica.py:281-284`):
`_diamond`, `_portal`, `_fN` family suffix (`PHASE_PATTERN` `:274-275`), `_MultBodyAggAux` (`:129`), `_ROne`/`_RZero`
(`:264-267`), `_init`, `_before`, `_fixpoint` (`MACHINERY_SUFFIXES` `:256-257`). All extensions pattern-match on these
names. **The C# unfolder must reproduce them byte-for-byte.**

### 2.4 External dependencies
`jax` (lazy import, `neural_logica.py:2714-2721`, error if missing), `numpy` (lazy inside methods *and* hard via logix),
optionally nothing else. `integration_tests/run_tests.py:48-54` skips neural tests if JAX is absent.

### 2.5 Relation to SQL
Runs **alongside** SQL and replaces only the iteration loop:
* inputs are forced to be tables by auto-generated `@Ground` rules (`AppendAutoGrounds`, `:821-934`) and read with
  `SELECT * FROM <table>` (`LoadInputs` `:1956-1968`);
* results are written back into the *same portal tables* the SQL loop would have written, by
  `CREATE OR REPLACE TABLE … AS SELECT * FROM (VALUES …)` (`WriteBack` `:2101-2154`) or via CSV + `read_csv_auto`
  above 100 000 rows on DuckDB (`BulkWriteBack` `:2156-2177`, `BULK_ROWS` `:2098`);
* for `@NeuralTarget` the program is rewritten to `W_init` (SQL-computed) + `W` (stored copy overwritten by training) +
  a synthetic one-repetition `@Iteration(<target>_neural_target, …, neural_target: <target>)` (`RewriteNeuralTargets`
  `:622-680`).
It does not consume generated SQL; it consumes the **RuleStructure IR** (see §9). No DuckDB UDFs or extensions are produced.

### 2.6 Recommendation
* Tensor compiler/runtime (`neural_logica.py:1224-4499`): **out of scope**. A .NET port would need an autodiff tensor
  library (TorchSharp or own) and ~3300 lines of delicate semantics pinned by golden files. Not needed for a DuckDB
  SQL target.
* `CompleteFunctorIslands`, `ParsePhase`, `FamilyOrigin`, `OriginPredicate`, `RenamePredicates`,
  `AnnotationSubjectName`, `LiteralValue`: **port now**, into the C# recursion/functor module.
* `ExtractStructure` (`:685-691`), `PlainFileRead` (`:790-818`), `AppendAutoGrounds`, `UnionFind`: port together with
  Socrates (defer).
* Reject `mode: "neural"` and `@NeuralTarget` with a clear "not supported in Logicanet" compile error rather than
  silently falling back.

---

## 3. Socrates: `compiler/socratic_logica.py` (804) + `socrates/` (`socrates.cpp` 3409, `functions.h` 146, `values.h` 238, `socratic_run.py` 359)

### 3.1 What it is
A **native evaluator for one recursive component**. It is an *interpreter* driven by a JSON spec, not a code generator
and not an evaluator of whole Logica programs.

* `socratic_logica.py:17-30`: "A component whose predicates are marked `@Recursive(P, mode: "socratic")` is not
  iterated through SQL. Its diamond rules are handed, as conjunctive rules over integer relations, to the Socrates
  engine: semi-naive evaluation, body atoms joined left to right through indexes on the bound columns, Min=/Max= deltas
  being the keys whose value improved. Input relations are exported from the SQL engine as CSV, the stabilized
  relations are written back into the portal tables, and the rest of the program runs as usual."
* `socrates/socrates.cpp:15-33`: change-driven evaluation with a FIFO queue of changed facts and generation markers
  (a "round" drains one generation; `@Recursive(P, N)` = N rounds). Head absorption depends on the aggregates:
  semilattice columns (Min, Max, ArgMin, ArgMax, set) push the new contribution; otherwise (`+=`, `=`, mixtures) the
  affected keys are recomputed from all contributions.
* Data model: a row is a vector of `double` (`values.h:38`, `typedef double num`), NULL = NaN (`values.h:39`,
  `functions.h:17-19`), strings are dictionary ids shared with SQL (`values.h:46-63`), arrays/records are interned ids in
  an arena so that a composite can be a key (`values.h:15-23`, `:65-`). Integers are exact up to 2^53 (`socrates.cpp:69`).
* Storage tiers per state relation: dense array, dense 2-D bitmap, packed (two int32 → one uint64 open-addressing
  map), generic hash (`socrates.cpp:465-590`, trace line at `:3097`); OpenMP parallel joins (`#pragma omp` throughout).
* Scalar functions: one table `FUNCTIONS[]` in `functions.h:64-127` (arithmetic, comparison, 3-valued logic,
  `IsNull`, `Coalesce`, `If`, `MakeArray`, `MakeRecord`, `Field`, `Size`, `Element`, `++`, `ArrayConcat`, `Range`,
  `StrConcat`, `Length`, `ToString`, `Upper`, `Lower`, `Substr`, `Least`, `Greatest`). The Python compiler **parses
  this header with a regex** to learn what it may compile (`socratic_logica.py:118-122`, `functions.h:21-22`).
* Aggregations supported in heads: `Min, Max, Agg+/Sum, List, Set, Count`, plus `ArgMin/ArgMax` and `Array=` recognised
  from their `SqlExpr` text (`socratic_logica.py:59-60`, `:93-115`).

Declared restrictions (compile errors): no record spreading `..r` in heads (`:316-317`); recursive predicates must be
`distinct` or aggregating because Socrates keeps sets, not bags (`:361-368`); functional predicate with aggregated
fields unsupported (`:333-336`); file reads only `column0, column1, …` (`:561-566`); `in` needs a variable on the left
(`:577-579`); an aggregating expression may not depend on another one (`:642-644`). The test list
(`integration_tests/socratic/run_tests.py:26-57`) documents semantic differences against SQL iteration (bag duplicates,
pass counting).

### 3.2 Hook into the core
* Activated only by `@Recursive(P, mode: "socratic")` → `socratic: true` on the generated `@Iteration`
  (`recursion_library.py:275-276`) → `socratic_logica.CompilePlans` (`socratic_logica.py:150-158`, called at
  `universe.py:681`). Optional `stop: S`, `epsilon:` on `@Recursive` (`socratic_logica.py:229-234`, `:272-276`);
  thread count from `@Engine("duckdb", threads: N)` (`:753-754`).
* The module is imported unconditionally by `universe.py:37` (cheap: `socratic_run.py` is stdlib-only), and it imports
  `neural_logica` for helpers (`socratic_logica.py:42`, `:55-57`, `ExtractStructure`, `UnionFind`, `PlainFileRead`,
  `FieldValues`, `ExpressionText`).
* `AppendAutoGrounds` treats socratic iterations like neural ones for grounding inputs (`neural_logica.py:833-835`,
  `:862-898`).

### 3.3 External dependencies
A C++17 toolchain at **run time**: `c++ -O3 -std=c++17 [-fopenmp] -o <cache>/socrates socrates.cpp`
(`socratic_run.py:91-120`, command at `:113`), cached under `~/.cache/logica/socrates/<hash>` (`:67-73`), rebuilt when
the source is newer (`:108-110`). **POSIX only**: `socrates.cpp:47-49` includes `<sys/mman.h>`, `<sys/stat.h>`,
`<unistd.h>`; `socratic_run.py:83` calls `os.uname()` (does not exist on Windows). The engine is run as a
**subprocess** on purpose: "an error (or a crash) of the engine is an exception here, not the end of the notebook
kernel" (`socratic_run.py:92-95`).

### 3.4 Relation to SQL — **alongside, replacing only the iteration; data crosses as CSV files**
`DataPlan.Run` (`socratic_run.py:155-359`):
1. builds a string dictionary table `socrates_dict_<iteration>` in DuckDB from every VARCHAR input column and every
   string literal of the rules (`:173-193`);
2. `COPY (SELECT … ) TO '<tmp>/<relation>.csv' (HEADER false)` for every input, strings replaced by dictionary ids,
   composite values by `to_json(...)` (`:210-239`); plain file reads are passed by path so the engine mmaps the file
   itself (`:240-250`, `socratic_logica.py:377-388`);
3. writes `spec.json` = `{threads, max_rounds, dictionary, epsilon, order, relations, rules}` (`:261-272`);
4. runs `socrates spec.json`, reading `pass N` progress lines and a final JSON stats line from stdout (`:277-299`,
   `socrates.cpp:3395-3409`, throttled at `:3380-3390` (`ReportPass` `:3383`));
5. imports results: `CREATE OR REPLACE TABLE <member table> AS SELECT … FROM read_csv('<out>', header=false, columns={…})`
   with dictionary decoding and BIGINT/DOUBLE chosen from the engine's "integral" report (`:307-347`).
The SQL used (`COPY … TO`, `read_csv`, `DESCRIBE`, `CREATE OR REPLACE TABLE`, `STRUCT(...)`, `to_json`) is DuckDB SQL;
all tests in `integration_tests/socratic/` use `@Engine("duckdb")` regardless of their file-name prefix. The rest of
the program (inputs before, readers after) is ordinary generated SQL. No DuckDB extension or UDF is produced.

The rule IR handed to the engine (output of `CompileRule`/`PlaceColumns`, `socratic_logica.py:450-730`):

```
rule  = {head, keys:[expr], values:[expr], atoms:[atom], conds:[expr], lets:[{var, expr}]}
atom  = {rel, args:[expr|null], has_value, width, left?:true, unnest?:true}
expr  = {var} | {const} | {str} (→ dictionary id at run time) | {null:true} | {op, args:[expr]}
```

Aggregating sub-expressions (`combine`) in bodies are hoisted into internal `aux<n>_…` members read through a *left*
atom, with a `dem<n>_…` demand member when the keys are not bound by the sub-expression itself (`CompileCombine`
`:399-448`).

### 3.5 Relevance for a C# design that runs inside DuckDB
This is the component with the most architectural relevance:
* It demonstrates the project's answer to "DuckDB iteration via repeated `CREATE OR REPLACE TABLE` is slow for deep
  recursion": hand the *recursive component only* to an in-memory semi-naive engine, keep everything else in SQL.
* The compile side is engine-neutral: `SocraticPlan.Data()` (`socratic_logica.py:751-792`) is plain JSON
  (`rules`, `members`, `inputs`, `input_fields`, `file_inputs`, `strings`, `field_types`, `string_fields`, `epsilon`,
  `threads`, `max_rounds`). A C# implementation can:
  1. *stop-gap*: emit the same JSON and shell out to the `socrates` binary (Linux/macOS only);
  2. *native*: implement the evaluator in C# as an `IIterationPlan`, exchanging data with DuckDB **in-process** through
     the Appender / Arrow / chunk API instead of CSV + dictionary tables — this removes steps 1, 2 and 5 above, which
     exist only because the Python engine is out of process;
  3. *inside DuckDB*: expose the evaluator as a table function of a C# (NativeAOT) extension —
     `SELECT * FROM logica_fixpoint('<plan json>')` — so that even the saved plan (§4) is pure SQL. **[design idea, not
     in the Python code]**
* `functions.h` shows the set of scalar functions a native evaluator must mirror with SQL-identical NULL semantics
  (`functions.h:17-19`); in C# this table should be a single registry shared by the SQL expression translator's
  built-in list and the native evaluator, instead of a regex over a header.

### 3.6 Recommendation
**Defer the engine, build the seam now.** Needed in the C# core from the start:
`IIterationPlan`/`IIterationPlanCompiler` (§1); `@Recursive` mode validation as an open registry; the
socratic variant of the diamond functor (`recursion_library.py:233-246`) can be added later without restructuring if
`GetDiamondRecursionFunctor` keeps its `neural`/`socratic` parameters; public RuleStructure IR (§9);
`Annotations.Ground(name).table_name`; inferred `predicate_signatures` + `VeryConcreteType` (`socratic_logica.py:278-293`).
Until then reject `mode: "socratic"` with a clear error (or, optionally, downgrade to `diamond` with a warning — the
semantics differ for bags and pass counting, see `integration_tests/socratic/run_tests.py:26-57`, so an error is safer).

---

## 4. "Enable stand-alone Logica compilation" (commit dd47d30, 2026-12-07)

`git show --stat dd47d30`:

```
 common/concertina_lib.py                           |  26 +-
 common/graph.py                                    |   6 +-
 compiler/socratic_logica.py                        | 309 ++++--------------
 integration_tests/socratic/*.l (7 files)           |  small edits
 logica.py                                          |  29 ++
 socrates/socrates.cpp                              | 102 +++++-
 socrates/socratic_run.py                           | 359 +++++++++++++++++++++
 tools/plan_exec.py                                 |  83 +++++
 tools/run_in_terminal.py                           |  53 +++
 15 files changed, 712 insertions(+), 277 deletions(-)
```

What it enables: **compile once, execute many times without the compiler.**

* New CLI commands (`logica.py:141-144`, `:228-249`):
  `logica <file.l> compile <Predicate> <out.json> [flags]` and `logica <plan.json> execute`.
* `concertina_lib.ExecuteLogicaProgram` was split into `BuildConcertina(logica_executions, sql_engine)` →
  `(config, preambles, iterations, final_predicates)` as **data** (`concertina_lib.py:566-632`) and
  `ExecuteConcertina(config, preambles, iterations, final_predicates, sql_runner, sql_engine, …)` (`:644-668`).
* `run_in_terminal.Compile` (`tools/run_in_terminal.py:180-220`) builds the program, calls
  `program.FormattedPredicateSql(predicate)` only to populate `program.execution`, builds the concertina, replaces each
  iteration's `plan` object by `plan.Data()` and dumps

  ```json
  { "engine": "duckdb", "predicate": "...",
    "config": [ {"name","type":"data|intermediate|final","requires":[...],
                 "action":{"predicate","launcher":"none|query","engine","sql"}} ],
    "preambles": [...],
    "iterations": { "<name>": {"predicates":[...],"repetitions":N,"stop_signal":..,"stop_cadence":..,"mode":..,"plan": {...}|null} },
    "final_predicates": [...] }
  ```
  (iteration fields from `universe.py:313-332`; config entries from `concertina_lib.py:568-599`).
* `tools/plan_exec.py` (new, 83 lines) loads the JSON, rebuilds `socratic_run.DataPlan` for iterations carrying a plan
  (`plan_exec.py:63-74`), opens a DuckDB or SQLite connection (`:42-48`, asserts engine ∈ {duckdb, sqlite}) and calls
  `ExecuteConcertina` (`:77-83`). Its docstring: "Running it needs a database connection and the Socrates engine, not
  the compiler, so a run costs what the evaluation costs" (`plan_exec.py:17-23`).
* The run-time half of Socrates moved out of the compiler into `socrates/socratic_run.py` (new) so that it can be used
  without importing the compiler; `socratic_logica.py` shrank by ~300 lines and now delegates (`socratic_logica.py:136-141`,
  `:794-801`).
* `socrates.cpp` changes in the same commit are performance work unrelated to stand-alone-ness: packed storage for
  computed integral keys via a whole-number fix-point analysis over the rules (`socrates.cpp:3037-3096`), single-thread
  for small deltas (`:1474-1476`, `:1577-1578`), throttled pass reporting (`:3380-3390`).

Limits (by inspection): only `SocraticPlan` has `Data()` (`grep "def Data"` → `socratic_logica.py:751` only), so
`compile` on a program with a *neural* iteration would fail with `AttributeError` at `run_in_terminal.py:213-214`
**[unverified by execution]**. `logica.py execute` still imports `tools/run_in_terminal`, which imports the compiler
modules (`run_in_terminal.py:23-34`); only `tools/plan_exec.py` itself is compiler-free. Stop-signal file paths
(`/tmp/logical_stop_<time>_<pred>.json`, `recursion_library.py:204-206`) are baked into the saved SQL, so a saved plan
is tied to a POSIX `/tmp` **[consequence inferred, not tested]**.

**Meaning for Logicanet.** This commit defines the natural boundary between "compiler" and "runtime": the plan JSON is a
language-neutral description of *what to run in which order*. Recommendation: **port now.** Make the C# compiler's
primary output a `CompiledPlan` object with exactly this shape (stages, requires, SQL, preambles, iterations, final
predicates) and make the C# runtime execute a `CompiledPlan`. Benefits: (1) the C# runtime can be validated against
plans produced by the Python compiler before the C# compiler exists; (2) the C# compiler can be diff-tested against
Python stage by stage; (3) a C# DuckDB extension can ship only the runtime and load pre-compiled plans (AOT-friendly,
no parser at run time).

---

## 5. DuckDB extensions: `@Extension`, `tools/build_extension.py` (827), `tools/make_aggregation.py` (1204), `tools/tranc.py` (1036), `examples/extensions/`

### 5.1 What it is — *Python → C++ → DuckDB extension*, not Logica → C++
* `tools/tranc.py:17-23`: "Python to C++ transpiler" for a typed subset of Python (classes with annotated fields,
  `list[T]`, loops, sorted with key lambdas, dicts, sets — see `tools/tranc_tests/`). CLI: `logica.py prog.py trancpy`
  / `trancpy_run` (`logica.py:287-294`).
* `tools/make_aggregation.py:17-27`: "Generate a DuckDB aggregate from a Python semigroup function" — a binary
  `(a, b) -> c` function with type annotations becomes a DuckDB aggregate (fold without identity). It also contains the
  shared helpers: locating DuckDB C headers (`GetDuckdbHeaders` `:36-62`), struct/list (de)serialisation between DuckDB
  vectors and C++ classes (`:487-604`), and **`append_extension_metadata`** (`:65-99`) which appends the 512-byte DuckDB
  extension footer (ABI type `C_STRUCT`, C-API version `v1.2.0`, platform from `PRAGMA platform`, unsigned).
* `tools/build_extension.py:17-27`: reads a `LOGICA_EXTENSION = {"name":…, "functions":[…], "aggregations":[…], "logica": "…"}`
  dict from a Python file (`:62-71`), transpiles the file with tranc (`:511`), generates C-API scalar callbacks
  (`scalar_callback` `:151-231`) and aggregate callbacks (`agg_callbacks` `:261-292`; state-size/init/update/combine/
  finalize/destroy, registration `:451-474`), a `DUCKDB_EXTENSION_ENTRYPOINT` (`:606`), compiles with
  `g++ -std=c++20 -O2 -shared -fPIC` (`:688-696`), appends the footer (`:698`), and writes a **Logica header
  `<name>.l`** (`:701-731`): `@Extension("<name>");` plus one wrapper per function,
  `F(a, b) = the_logica_value :- the_logica_value == SqlExpr("F({a}, {b})", {a:, b:}), the_logica_value ~ <type>;`
  (type hint derived from the Python annotations, `logica_type` `:650-666`), plus the `"logica"` text verbatim.
  Aggregation specs may be composed: `"TimelineUnionAgg = Finalize * ++ * ToPulse"` = unwrapper ∘ semigroup ∘ wrapper
  (`parse_agg_spec` `:41-59`). CLI: `logica.py ext.py build_extension | install_extension` (`logica.py:296-302`);
  install target `~/.logica/extensions/` (`build_extension.py:697`, `:736-739`).
* Examples: `examples/extensions/timeline.py:17-24` (+ generated `timeline.l`), `mergekv.py:17-19`, `tkp.py:14-32`
  (+ `tkp.l`).

### 5.2 Hook into the core
Tiny and entirely declarative:
* `@Extension` is an annotating predicate (`universe.py:162`);
* the DuckDB preamble emits `LOAD '<path>';` for each `@Engine("duckdb", extensions: …)` entry and each
  `@Extension(name)` (`universe.py:214-221`), resolving `name` → `name.duckdb_extension` in cwd, else
  `~/.logica/extensions/` (`ResolveExtension` `universe.py:224-234`);
* the connection is opened with `allow_unsigned_extensions: true` (`common/duckdb_logica.py:42-46`);
* the functions are made visible to Logica by *importing the generated `.l` header*
  (`import examples.extensions.tkp.TKP;` — `integration_tests/duckdb_tkp_test.l:28-31`), i.e. via ordinary `SqlExpr`
  rules. The compiler knows nothing about the functions themselves.
* Tests: `integration_tests/run_tests.py:206-222` (`test_extension` flag, off by default).
The tools are imported by `logica.py:57/72` but not by the compiler.

### 5.3 External dependencies
`g++` with C++20, DuckDB C headers (`duckdb.h`, `duckdb_extension.h`) and, for the test mode, `libduckdb`; the `duckdb`
Python package to detect version/platform (`make_aggregation.py:43-61`, `:102-104`). Linux/macOS only as written
(`make_aggregation.py:46-51`).

### 5.4 Relation to SQL
The generated SQL simply *calls* the functions (through `SqlExpr`); the extension provides scalar and aggregate
functions in native code. This is "user-defined runtime functions in a DuckDB extension", which is exactly the role a
C# extension would play.

### 5.5 Recommendation
* `@Extension` annotation, `extensions:` engine setting, `ResolveExtension`, `LOAD` in the preamble,
  `allow_unsigned_extensions`: **port now** (≈30 lines).
* `tranc.py`, `make_aggregation.py`, `build_extension.py`: **never port**. Their purpose (let Logica users write UDFs in
  a friendly language) is served in Logicanet by writing the functions in C#. Two delivery routes, both compatible
  with the same `.l` header convention:
  1. host-registered UDFs through DuckDB.NET on the connection (scalar/table functions; whether DuckDB.NET exposes
     *aggregate* UDF registration is **[unverified]**) — the direct analogue of Python's `connection.create_function`
     used for Clingo (`duckdb_logica.py:119`);
  2. a NativeAOT C# DuckDB extension using the same C extension API and footer that `make_aggregation.py:65-99` and
     `build_extension.py:606` document (C_STRUCT ABI). **[feasibility of NativeAOT + DuckDB C extension API not
     verified here]**
* **Seam:** an `IFunctionLibrary { string Name; string LogicaHeader; void Register(DuckDBConnection) }` so a library
  contributes (a) Logica rules that wrap SQL functions with type hints and (b) a connection initialiser. Keep the
  generated-header format (`F(args) = v :- v == SqlExpr("F({a})", {a:}), v ~ T;`) so existing `.l` headers work
  unchanged.

---

## 6. TKP — top-k proofs: `compiler/tkp_logica.py` (1409), `examples/extensions/tkp.py` / `tkp.l`

### 6.1 What it is
Probabilistic logic programming in the ProbLog/Scallop style: the *value* of a predicate is a DNF — a list of proofs,
each a set of probabilistic facts — truncated to the k most probable proofs.
* Value type: `[{facts: [{predicate: Str, args: Str, probability: Num}]}]` (`examples/extensions/tkp.l:3-5`).
* Runtime functions (typed Python compiled to a DuckDB extension, `examples/extensions/tkp.py`):
  `TkpProbConjunction(a, b)` (pairwise union of proofs, `:126-137`), `TkpTop(proofs, k)` (dedup, absorption, order by
  probability desc then lexicographic, cut to k, `Canonicalize` `:98-123`), `TkpProbability(v)` (exact
  inclusion–exclusion over the stored proofs, exponential in k, `:144-173`).
* Logica-level sugar shipped in the header (`tkp.l:8-17`): `TkpMakeFact`, `TKP(x, k) = TkpTop(MergeList(x), k)` (where
  `MergeList(e) = SqlExpr("flatten(array_agg({e}))", …)`, `duckdb_library.py:88`), synonyms `MakeFact`, `ProbConjunction`.
* Usage (`integration_tests/duckdb_tkp_test.l:44-52`): `T4P(x) = TKP(x, 4); @Recursive(Path, 10);
  Path(x, y) T4P= Edge(x, y); Path(x, z) T4P= ProbConjunction(Path(x, y), Path(y, z));` — a **user-defined
  aggregation** over extension functions inside ordinary (diamond) SQL recursion.

`compiler/tkp_logica.py` is something else: the **learning side**. Docstring `:17-31`: it "works on the logical program
after functor expansion, before any SQL", finds the "TKP world" by resolving calls through functional definitions down
to four anchor names `TkpMakeFact, TkpProbConjunction, TkpTop, TkpProbability` (`ANCHORS` `:48-49`, `ResolveToAnchor`
`:130`, `ExtractTkpWorld` `:313`), rewrites probability reads into relation reads (`RewriteProbabilityReads` `:548`),
and evaluates the proof recursion symbolically in pure Python with an explicit product-rule gradient
(`SparseTkpSolver` `:977-`, comment `:580-588`), so that `@NeuralTarget(Loss, learn: [W])` can train fact
probabilities (`integration_tests/duckdb_tkp_learn_test.l`). It is a custom-gradient node inside `NeuralTargetPlan`
(`neural_logica.py:2256-2258`, `RegisterTkpMember` `:2350`).

### 6.2 Hook into the core
* SQL path: none beyond `@Extension` + `SqlExpr` + custom aggregation — all core features.
* Learning path: imported by `neural_logica.py:72`; `tkp_logica.InjectableNames` is consulted in `AppendAutoGrounds`
  only after the early return for non-neural programs (`neural_logica.py:839`, `:861`); `TkpPlan` is built only in
  `NeuralTargetPlan.__init__` (`:2256`). Engine setting `tkp_strict_fixpoint` and env `LOGICA_TKP_TRACE`
  (`tkp_logica.py:1095-1103`, `:1151-1165`).
* One parser fix came with it (commit 3c9e3e2, refined since): an *alphanumeric* name never starts with `-`, so `-A()`
  is unary minus of `A()`, while a purely symbolic operator name such as `-+-(left:, right:)` may start with a minus
  (`parser_py/parse.py:891-899`) — a **core parser rule** the C# parser must have.

### 6.3 Dependencies
SQL path: the compiled `tkp.duckdb_extension` (g++ toolchain to build). Learning path: numpy (+ JAX or logix via the
neural plan).

### 6.4 Relation to SQL
SQL path is pure generated SQL calling three extension functions. Learning path bypasses SQL for the cone, like all
neural plans.

### 6.5 Recommendation
* SQL-path TKP: **defer**, costs nothing structurally. It becomes available the moment Logicanet has `@Extension`/UDF
  registration, `SqlExpr`, user-defined aggregations (`F(x) = Agg(...)`, `P() F= …`) and `MergeList`. The three
  functions are ~150 lines of straightforward list code — a good first "C# function library" example and a good
  end-to-end test (`duckdb_tkp_test.l`, golden `duckdb_tkp_test.txt`).
* `tkp_logica.py`: **out of scope** (depends on the neural plan).

---

## 7. Small side components

* **`common/logix.py` (1070)** — "a pure-numpy tensor engine with reverse-mode autodiff. A drop-in stand-in for the
  jax / jax.numpy pair within the neural fragment … Exists so that neural execution runs where jaxlib does not build —
  first of all Pyodide in the browser" (`logix.py:17-24`). Eager tape; `jit` traces once and serialises the tape into a
  straight-line numpy function via `exec()` (`:33-37`, `_Compile` `:906`). Selected by
  `@Engine(..., tensor_engine: "numpy")` or `LOGICA_TENSOR_ENGINE` (`neural_logica.py:2698-2711`). Dependency: numpy.
  No relation to SQL. **Out of scope.** Only consequence for the port: it is the reason numpy is a hard import of the
  Python compiler (§2.2) — do not replicate that coupling.
* **`common/platonic.py` (159)** — `PlatonicObject({"a": Num, "b": {"c": Str}})` checks that a JSON-like Python object
  obeys a schema (`platonic.py:17-29`). Only user: `type_inference/research/meta_types.py:19` (itself only used by its
  test). **Never.** (C# has a type system.)
* **`common/intelligence.py` (179)** — `Intelligence(command)` sends a prompt to OpenAI (`gpt-3.5-turbo`), Gemini
  (`gemini-2.0-flash`) or a local llama.cpp model, chosen by `LOGICA_LLAMA_MODEL_PATH` / `LOGICA_GEMINI_API_KEY` /
  `LOGICA_OPENAI_API_KEY` or interactive prompt (`intelligence.py:23-45`, `:140-`). Registered **only as a SQLite UDF**
  (`common/sqlite3_logica.py:306`) and declared only in the SQLite library (`compiler/dialect_libraries/sqlite_library.py:52`).
  Not reachable from DuckDB. **Never** (would be just another `IFunctionLibrary` if ever wanted).
* **`common/callclingo.py` (72)** — `RunClingo(script)` / `RunClingoFile(path)` returning JSON; the SQLite variant of
  the clingo UDFs (`sqlite3_logica.py:307-308`). **Never.**
* **`common/graph.py` (237)** — vis.js network rendering in notebooks; downloads vis.js at import time via `urllib`
  (`graph.py:19-25`). **Never.**
* **`common/image.py` (193)** — matplotlib/PIL animation of a DataFrame (`image.py:17-25`). **Never.**
* **`tools/proposition_repl.py` (90)** — "Playground to evaluate multiset propositions": reads a proposition, computes
  its assigned variables from the DNF, wraps it as `Q(x: x, …) :- <proposition>` and runs it
  (`proposition_repl.py:33-90`); uses `readline`. CLI `propositional_playground` (`logica.py:313-315`). **Defer**; it
  needs only `ParseProposition`, `DisjunctiveNormalForm.PropositionToDNF`, `AllMentionedVariables` to be public.
* **`tools/plan_exec.py`** — see §4. **Port now.**
* `docs/maxflow_simulation.html` (commit 6f15058) — a static demo page; irrelevant.

---

## 8. Clingo / ASP (explicitly out of scope — integration documented for the seam)

Five touch points:

1. **Parser**: rule-head denotations `couldbe`, `cantbe`, `shouldbe` are parsed for every rule
   (`parser_py/parse.py:1329-1331`) and stored as `couldbe_denoted` / `cantbe_denoted` / `shouldbe_denoted` flags on the
   rule (`:1356-1361`). The SQL compiler ignores the flags; such rules are only meant to be rendered to ASP.
2. **Rule → ASP renderer** `common/clingo_logica.py`: `Klingon(rules, predicates)` renders the *parsed AST* of the
   selected predicates as clingo text (`:24-26`): `couldbe` → choice `{ head }`, `cantbe` → integrity constraint,
   `shouldbe` → optimisation statement (`RenderRule` `:29-45`); supported built-ins `SUPPORTED_PREDICATES` (`:18-21`);
   `RunClingo(program, settings)` with `models_limit`, `time_limit`, `models_limit_soft` (`:233-283`). CLI:
   `print_clingo`, `run_clingo` (`logica.py:358-366`).
3. **Engine setting**: `@Engine("duckdb", clingo: {time_limit: ∞, models_limit: ∞})`; `LogicaProgram.NeedsClingo()`
   (`universe.py:1349-1352`).
4. **DuckDB Python UDFs** registered on the connection when the setting is present (`common/duckdb_logica.py:48-59`):
   `RunClingo`, `RunClingoFile`, `RunClingoTemplate`, `RunClingoFileTemplate`, `CompileClingo`, `Clingo`
   (`duckdb_logica.py:63-219`). `Clingo(predicates, within_model)` closes over **the raw, pre-unfolding rules**
   `logica_program.raw_rules` (`universe.py:607` "For Clingo", `duckdb_logica.py:58`) and over
   `logica_program.functors.args_of` for a completeness check (`duckdb_logica.py:176-193`); it renders the facts of the
   model argument + the Klingon program and returns `[{model_id, model: [{predicate, args: [Str]}]}]`.
5. **Dialect library rules** always present in the DuckDB library (`compiler/dialect_libraries/duckdb_library.py:97-144`):
   `Clingo(p, m)` (typed `SqlExpr("Clingo({p}, {m})")`), `CompileClingo`, `RunClingo*`, `RenderClingoArgs/Fact/Model`,
   `ClingoFact`, `ExtractClingoCall`, `ISum`.
   Also `@Recursive(P, 0)` means "do not unfold recursion", "used e.g. in Clingo predicates" (`functors.py:650-654`).

So Clingo runs **inside a SQL query as a UDF call**; it consumes parser AST, not SQL, and the generated SQL just calls
`Clingo(...)`. Example: `integration_tests/duckdb_clingo_blinking_test.l` (ASP fragment inside a diamond recursion).

**Seams to keep open (no implementation):** keep the three denotation flags in the C# AST (or reject them with a
dedicated error — but then the DuckDB library rules of point 5 should be dropped or kept inert); keep
`LogicaProgram.RawRules`; keep `@Engine` settings as an open dictionary; provide a connection-initialiser hook that
receives the compiled program (the same `IFunctionLibrary.Register(connection, program)` as §5.5).

---

## 9. IR / API surface the extensions use (what the C# core must keep public)

Counted from `neural_logica.py` + `socratic_logica.py`:

* **RuleStructure** (`compiler/rule_translate.py`): `ExtractRuleStructure(rule, allocator, external_vocabulary)`,
  `rs.ElliminateInternalVariables(assert_full_ellimination=False)`, fields `tables` (alias → predicate),
  `vars_map` ((alias, field) → var), `select`, `constraints`, `vars_unification`, `unnestings`, `distinct_denoted`,
  `full_rule_text`; helpers `NamesAllocator`, `AllMentionedVariables`, `ReplaceVariable`, `RuleCompileException`.
  The canonical entry is `ExtractStructure` (`neural_logica.py:685-691`): extract → eliminate → `program.RunInjections`
  → eliminate. **This normalised, injection-expanded conjunctive form is the real "middle IR" of Logica**; both
  non-SQL back-ends are alternative code generators from it. In C#: make `RuleStructure` an immutable public record
  and make the SQL printer just one consumer.
* **Program**: `program.rules` (list of `(name, rule)` after unfolding/functors/library), `program.annotations`
  (`.Engine()`, `.Ground(name) → (table_name, overwrite, copy_to_file)`, `.Iterations()`, raw `.annotations[...]`
  dictionaries with arbitrary extra keys), `program.predicate_signatures` (from type inference; **plans require type
  inference to have run**, `neural_logica.py:1363-1369`), `program.RunInjections`, `program.functors`
  (`direct_args_of`, `args_of`, `rules`), `program.raw_rules`, `program.execution` (`iterations`, `dependency_edges`),
  `SubqueryTranslator.TranslateTable(name, None, edge_needed=False)`.
* **Types**: `type_inference/research/reference_algebra.VeryConcreteType`, `RenderType` (`socratic_logica.py:283-293`).
* **Expression AST** node kinds consumed by `SocraticPlan.CompileRule.Expr` (`socratic_logica.py:470-548`): `variable`,
  `literal` (`the_number`, `the_string`, `the_bool`, `the_null`, `the_list`), `record`, `subscript`, `call`,
  `implication`, `combine`, `expression`, plus the `type.rendered_type` annotation that type inference writes into
  nodes (`:522-525`).

### Pipeline extension points (ordered) — recommended as an explicit `ICompilerPass` list in C#

| # | Stage | Python location | Used by |
|---|---|---|---|
| P1 | parsed rules → rules (before recursion unfolding) | `universe.py:738` | `RewriteNeuralTargets` |
| P2 | dependency analysis on original rules | `universe.py:745` | `ExtractNeuralComponents` |
| P3 | recursion mode registry + unfolder flags | `functors.py:801`, `:665-672`; `recursion_library.py:150-281` | neural, socratic |
| P4 | after `@Make` + dialect library (mutable rule list) | `universe.py:647-657` | `CompleteFunctorIslands` (core), `AppendAutoGrounds`, `ExtractColumnClasses` |
| P5 | validation after final annotations | `universe.py:667` | `CheckNeuralPredicatesIterate` |
| P6 | after type inference: compile iteration plans | `universe.py:680-681` | neural, socratic |
| P7 | per execution: attach plans to iterations | `universe.py:1084` | all plans |
| P8 | after iteration closure: add dependency edges | `universe.py:1112` | learning loops |
| P9 | preamble contributions (`LOAD`, `set threads`) | `universe.py:195-221` | extensions |
| P10 | connection initialisation (register UDFs) | `duckdb_logica.py:41-60` | clingo |
| P11 | scheduler: run iteration as plan; serialise plan | `concertina_lib.py:281-330`, `:566-668`; `run_in_terminal.py:180-228` | all plans, stand-alone compile |

Open dictionaries (do not model as closed records): `@Engine("duckdb", …)` settings (`threads`, `extensions`, `clingo`,
`tensor_engine`, `tkp_strict_fixpoint`, `motherduck`, `type_checking`), `@Recursive(P, depth, mode:, stop:, satellites:,
epsilon:, stop_cadence:, iterative:)`, `@Iteration(name, predicates:, repetitions:, mode:, stop_signal:, stop_cadence:,
neural:, socratic:, neural_target:)`.

---

## 10. Port now / later / never — consolidated

**Port now (part of or adjacent to the core)**
1. `CompleteFunctorIslands` + phase-name helpers (`neural_logica.py:256-303`, `:937-1128`) — needed for functor copies
   of diamond recursion on plain DuckDB.
2. The exact machinery naming (`_diamond`, `_portal`, `_fN`, `_ROne`, `_RZero`, `_MultBodyAggAux`, `_init`, `_before`,
   `_fixpoint`).
3. Iteration-plan seam in the scheduler (`IIterationPlan`, `WrittenTables`, progress, stats) even with zero
   implementations.
4. `CompiledPlan` JSON (compile / execute split, §4) as the compiler↔runtime boundary.
5. `@Extension`, `extensions:` setting, `LOAD` preamble, unsigned-extension connection option.
6. Parser details that arrived with extensions: unary minus vs. names (`parse.py:891-899`); `couldbe/cantbe/shouldbe`
   denotations (parse-and-flag, or explicit rejection).
7. `GROUP BY` reuse of the SELECT SQL text (`rule_translate.py` `field_sql`, `expr_translate.ConvertToSqlForGroupBy(expression, sql)`,
   commit b776e6f) — a core fix that came in with the Socrates work.

**Defer (design-compatible, add without restructuring)**
* Socrates-equivalent native recursion engine in C# (in-process, Appender/Arrow instead of CSV), incl.
  `AppendAutoGrounds`, `PlainFileRead`, socratic variant of the diamond functor.
* TKP SQL path as a C# function library; timeline/mergekv likewise.
* `propositional_playground`.

**Never / out of scope**
* Neural tensor compiler and runtime, `@NeuralTarget`, `tkp_logica.py`, `logix.py`.
* `tranc.py`, `make_aggregation.py`, `build_extension.py` (Python→C++ UDF toolchain).
* `platonic.py`, `intelligence.py`, `callclingo.py`, `graph.py`, `image.py`.
* Clingo (seam documented in §8).

---

## 11. Open questions / unverified items

* Packaging-level dependency declarations (numpy/jax/clingo/duckdb) — no `setup.py`/`pyproject.toml` in this checkout.
* `logica.py compile` with a neural iteration: expected `AttributeError` (no `NeuralPlan.Data`), not executed.
* Whether Socrates builds or runs on Windows: by inspection it cannot (`sys/mman.h`, `os.uname()`); not attempted.
* DuckDB.NET capabilities for scalar/aggregate/table UDFs and NativeAOT C-API extensions — not checked in this task.
* Portability of saved plans containing `/tmp/logical_stop_*.json` paths on Windows — inferred from
  `recursion_library.py:204-206`, not tested.
