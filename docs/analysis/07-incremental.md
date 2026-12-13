# 07 — Incremental maintenance: DbspNet, OpenIVM, and the Logicanet IR boundary

Scope: what the Logicanet IR must look like now so that a second, incremental stage (OpenIVM or DbspNet) does not force a rewrite.
Sources read: `D:\repos\dbsp-net` (HEAD `df57304`), `D:\repos\openivm` (HEAD `7dfe65b6`), `D:\repos\logica` (HEAD `dd47d30`).
All repos were read only. To get evidence I compiled sample Logica programs with the Python compiler (driver script in the scratchpad, `PYTHONDONTWRITEBYTECODE`, nothing written into the repo). I also ran `EXPLAIN` in DuckDB **1.5.2** (Python). OpenIVM targets DuckDB 2.0.1 (`openivm/README.md:12`), so plan shapes may differ slightly.

Citation format: `repo-relative-path:line`. **[unverified]** marks inferences I did not confirm by running code or tests.

---

## 0. Summary

1. **DbspNet's real frontend is a public relational IR, not SQL text.** SQL is parsed into `LogicalPlan` records, which `PlanToCircuit` lowers to circuits. Both `LogicalPlan` and `PlanToCircuit.CompileProgram(tables, views)` are public. Logicanet can build `LogicalPlan` directly and skip SQL.
2. **DbspNet recursion is narrow.** It handles one linear, positive, set-semantic recursive relation per CTE, whose body uses only filter, project, inner join and UNION ALL. Inserts are maintained semi-naively and deletes by DRED. It does not support mutual recursion, aggregation or negation inside recursion, nesting, or parallel execution of recursive plans. The general DBSP incremental nested circuit is explicitly deferred.
3. **OpenIVM cannot maintain recursion** (recursive CTEs fall back to full refresh). It maintains one SQL query per `CREATE MATERIALIZED VIEW` well only when the query has a "nice" shape. Logica's current DuckDB output is mostly not nice:
   - Negation becomes a correlated `MIN` subquery `IS NULL` with an `unnest` trick.
   - Recursion becomes a driver loop of `CREATE OR REPLACE TABLE` statements.
   - Everything is inlined into one CTE chain per predicate.
4. **Recommended boundary:** AST → normalised Rule IR (strata computed, recursion still explicit) → relational-algebra IR (RA IR) with an explicit multi-relation `Fixpoint` node → backends.
   - DuckDB SQL printer: consumes the RA IR.
   - OpenIVM: consumes the same SQL printer with an "IVM profile", one materialized view per predicate.
   - DbspNet: consumes the RA IR, lowered to DbspNet `LogicalPlan`, with Core `CircuitBuilder` as an escape hatch.
   - **Do not** copy the Python compiler's rule-level recursion unrolling (`functors.py` `UnfoldRecursions`) or its parse-time negation desugaring (`parse.py:1094-1135`). Both destroy information that the incremental backends need.

---

## Part A — DbspNet (`D:\repos\dbsp-net`)

### A1. Frontend: what goes in, and is there an IR?

**Three entry levels exist:**

| Level | API | Notes |
|---|---|---|
| SQL text | `SqlProgram.Compile(IReadOnlyList<string> statements, ISet<string> outputViews, …)` (`src/DbspNet.Sql/Compiler/SqlProgram.cs:25-36`); single query via `Parser.ParseStatement` + `Resolver.Resolve` + `PlanToCircuit.Compile(PlanOptimizer.Optimize(plan))` (`README.md:47-67`) | Program = `CREATE TABLE` / `CREATE VIEW` statements in dependency order (`SqlProgram.cs:20-24`) |
| Logical plan | `PlanToCircuit.CompileProgram(IReadOnlyList<CreateTablePlan>, IReadOnlyList<ProgramView>, …)` (`PlanToCircuit.cs:401-405`); `PlanToCircuit.Compile(LogicalPlan …)` (`PlanToCircuit.cs:33-72`); `ProgramView(string ViewName, LogicalPlan Query, bool IsOutput)` (`CompiledProgram.cs:70`) | Public. `SqlProgram.Resolve` exposes the resolved plans "before / instead of compiling" (`SqlProgram.cs:84-95`) |
| Circuit builder | `RootCircuit.Build(builder => …)`, `CircuitBuilder` + extension methods (`ARCHITECTURE.md:147-151`; `Core/Circuit/CircuitBuilder.cs:77-234`; `Core/Operators/Linear/LinearOperators.cs:22-230`; `Core/Operators/Stateful/StatefulOperators.cs:80-1135`; `Core/Operators/Nested/NestedOperators.cs:34-102`) | Fully programmatic and generic over the row type |

**Parser and dialect.**
- The parser is hand-written: a lexer plus recursive descent. Its AST mirrors the SQL surface 1:1 (`ARCHITECTURE.md:84-86`).
- The dialect is "PostgreSQL by default", with switches for Feldera and Spark behaviour (`README.md:96-97`). The switches are `numericStringCoercion`, `NullCollation` and `NumericDialect` (`SqlProgram.cs:29-31`).
- The pipeline is SQL text → AST → `Resolver` → `LogicalPlan` → `PlanOptimizer` → `PlanToCircuit` (typed or structural) (`ARCHITECTURE.md:50-67`).

**Gaps that block feeding it Logica's DuckDB SQL text:**
- `FROM` is mandatory: `Expect(TokenKind.From)` (`Parser.cs:657`); `SelectStatement.From` is non-nullable (`Parser/Ast/SqlStatements.cs:73`). Logica emits `SELECT 1 AS col0, 2 AS col1 UNION ALL …` for facts (see Appendix).
- `VALUES` is not a row source (`docs/skipped.md:367-369`).
- There are no `ROW(...)` or `ARRAY[...]` constructors, no ARRAY or MAP types, and no runtime struct values; ROW columns are flattened to dotted leaf columns (`skipped.md:376-377, 695-706`; `docs/design-nested-types.md:3-4`).
- `ARG_MIN`, `ARG_MAX` and `ARRAY_AGG` are missing (`skipped.md:448-449`). Only one argument per aggregate is allowed (`skipped.md:453-454`).
- There is no DML (`README.md:195-196`).

**The relational IR is `LogicalPlan`.**
- It is a public record algebra (`src/DbspNet.Sql/Plan/LogicalPlan.cs:15`). Every node carries its `Schema`.
- Nodes: Scan, CteScan, RecursiveCte, Filter, TemporalFilter, TopK, PartitionedTopK, PartitionedRank, WindowAggregate, WindowOffset, UnionAll, Distinct, Difference, ScalarSubqueryJoin, Project, Join, SemiJoin (with `IsAnti`), CorrelatedScalarSubqueryJoin, Aggregate, PointInTime (`ARCHITECTURE.md:95-99`; definitions at `LogicalPlan.cs:30-485`).
- Expressions are public `ResolvedExpression` records: `ResolvedColumn(index)`, `ResolvedBinary`, `ResolvedFunctionCall(name, args, type)`, and so on (`Plan/ResolvedExpression.cs:16-112`). `Schema`, `SchemaColumn` and the `SqlType` records are public (`Plan/Schema.cs:20-28`; `TypeSystem/SqlType.cs:10-151`).

**Could Logicanet emit `LogicalPlan` directly? Yes, technically, with caveats:**
- **It is not a stable API.** The project's own plan to split the frontend into a reusable library is "plan only, nothing built" (`docs/design-sql-frontend-split.md:3`). It says generalisation "should wait until a second consumer exists" (`:5-9`, §2.4 at `:93-101`), and that "the plan language is shaped by DBSP … no standalone Sort, no Values node and no Correlate" (`:58-60`). Logicanet would be that second consumer, so expect co-evolution.
- **The function registry is internal.** `IScalarFunction` and `ScalarFunctionRegistry` are internal (`Expressions/ScalarFunctionRegistry.cs:25, 85`). A hand-built `ResolvedFunctionCall` must therefore carry DbspNet's own result-type rules. The binder does that today, and Logicanet would have to replicate it **[unverified risk]**.
- **Recursion objects are awkward to build externally.** `CteRef.Plan` has an `internal set` (`LogicalPlan.cs:60`). The resolver closes the cycle by assigning `selfRef.Plan = rcp` (`Plan/Resolver.cs:614-641`). External code can only create `CteRef(name, basePlan)`. The recursive-body compiler matches the self-reference by `ReferenceEquals` (`PlanToCircuit.cs:5188`), so that probably works, but it is untested **[unverified]**.
- **Dialect modes are process-global statics.** They are swapped during `Resolve` (`SqlProgram.cs:103-120`, `NullCollationMode`, `NumericDialectMode`). Note `ResolvedCast.NumericEpochMillis` captures `NumericDialectMode.IsFeldera` at construction (`ResolvedExpression.cs:60-68`).
- **Aggregates are a closed enum.** `AggregateKind` has CountStar, Count, Sum, Min, Max, Avg, ApproxCountDistinct, ApproxPercentile, CountDistinct and the Var/Stddev family (`LogicalPlan.cs:430-460`). ArgMin, List, Set and `++` cannot be expressed at this level without changing DbspNet.
- **A view reference is a `ScanPlan` by name.** Program compile wires a scan to the already-built view stream (`PlanToCircuit.cs:494-497`; the catalog registers each view as a table, `SqlProgram.cs:139-146`). A Logica predicate DAG therefore maps 1:1 onto `ProgramView`s.

**A stale comment.** The `SemiJoinPlan.IsAnti` doc says "reserved … always false in v1" (`LogicalPlan.cs:390-393`). In fact the resolver sets `IsAnti: isNegated` (`Resolver.cs:3575, 3653`), and the compiler emits `Difference(outer, matched)` (`PlanToCircuit.cs:5399-5408`). Anti-joins work; the doc is stale.

### A2. Recursion

**What exists.**
- `Core/Operators/Nested/` has three pieces:
  - `FixpointOperator` (naive),
  - `SemiNaiveFixpointOperator` (semi-naive inserts plus DRED deletes),
  - `NestedScopeBuilder` (body wiring).

  (`ARCHITECTURE.md:252-255`; `docs/handoff/memory/nested-circuit-fixpoint.md`.)
- Public entry points are `CircuitBuilder.Fixpoint(body, codec, maxIterations=10_000)` and `CircuitBuilder.SemiNaiveFixpoint(body ⇒ (Base, Step), codec, spineConfig, maxIterations=10_000)` (`NestedOperators.cs:34-53, 79-102`). Both operator classes are `internal sealed` (`FixpointOperator.cs:41`, `SemiNaiveFixpointOperator.cs:45`).
- The DBSP structure is present in its naive form:
  - Imports are integrated, like δ₀ followed by ∫.
  - The feedback stream acts as the inner z⁻¹.
  - The converged R is exported as the outer-tick delta (`FixpointOperator.cs:21-26`).
  - Naive evaluation recomputes the whole fixpoint every tick (`FixpointOperator.cs:27-33`).
- **The full DBSP incremental nested circuit is not implemented.** That is the version with persistent per-operator inner traces, i.e. incrementalisation in both time dimensions. `NestedScopeBuilder` says so: body operators are stateless, and "persisting per-operator traces across outer ticks … is the next stage" (`NestedScopeBuilder.cs:19-26`).
- What SQL actually uses is `SemiNaiveFixpointOperator`, which applies the classical Datalog algorithms:
  - **Inserts** (semi-naive): seed `base(ΔI⁺) ∪ step(R, ΔI⁺)`, then iterate the frontier through `step` against the full `I` (`SemiNaiveFixpointOperator.cs:31-33, 192-207`).
  - **Deletes** (DRED): over-delete through `I_old`, then re-derive through the surviving edges (`:34-37, 213-260`).
  - A tick runs delete-then-insert (`:39-42, 159-164`).
  - Multiset input deltas (|weight| > 1) fall back to full recompute (`:111-137`).
  - The materialised `R` grows unbounded, with no GC (`:95-97`; `skipped.md:777-779`).

**Body operators** (`NestedScopeBuilder.cs:62-138`):
- Available: `Import` (any outer stream), `Filter`, `Map`, `Union`, `Distinct`, and an equi-`Join` (batch hash join, stateless).
- Missing: Difference/Negate, antijoin, aggregate and outer join.
- There is a single row type `TRow` and a single feedback stream `recRef` per fixpoint.

**From SQL.** `WITH RECURSIVE` resolves to `RecursiveCtePlan(BasePlan, RecursivePlan, SelfRef, Schema)` (`LogicalPlan.cs:82-93`; `Resolver.cs:562-641`). Compilation goes through `CompileRecursiveCteFixpoint` and `CompileRecursiveBody` (`PlanToCircuit.cs:5078-5280`). The v1 restrictions (`skipped.md:136-144`; `PlanToCircuit.cs:5088-5092, 5185-5276`; `README.md:187-188`) are:
- the body is UNION ALL of at least one base branch and one recursive branch;
- the body may reference **only base tables and the self-reference**, not other CTEs;
- no aggregates, subqueries or outer joins in the body;
- no nested recursion;
- **set semantics are forced** ("deliberate deviation from strict UNION ALL bag semantics to guarantee termination"), with a 10,000-iteration cap that throws.

**Not supported.**
- **Mutual recursion:** one self-reference per CTE and no multi-relation fixpoint. No mention in `skipped.md`; it is not planned anywhere I found.
- **Aggregation in recursion:** rejected at SQL level, and Core has no body operator for it.
- **Negation in recursion:** no difference or antijoin operator inside the scope.
- **Parallel compile:** recursive CTEs are a parallel blocker (`ARCHITECTURE.md:200-202`; `PlanToCircuit.cs:1215`).
- Feldera (the reference runtime) supports recursive views. DbspNet's `skipped.md` lists only the body restrictions above and the retain-keys/GC gap (`skipped.md:777-779`). It does not list mutual recursion as a tracked item.

**Correctness caveats [unverified, from reading the code].**
- The operator documents that it assumes `step` is *linear in the self-reference* (`SemiNaiveFixpointOperator.cs:13-16`). I found no resolver check that rejects two self-references in one branch. For a non-linear rule such as `TC(x,z) :- TC(x,y), TC(y,z)`, `StepOnly(frontier, …)` (`:206, 271-275`) would compute only frontier⋈frontier and miss frontier⋈R.
- The insert seed calls `BaseUnionStep(_r, inserted)` with *all* imports set to their deltas at once (`:195, 263-268`). For a branch that joins two imported tables of which only one changed, that misses ΔA⋈B.
- All recursive tests use a single-table transitive closure (`tests/DbspNet.Tests/EndToEnd/RecursiveCtePbtTests.cs:24-34`; `tests/DbspNet.Tests/Sql/RecursiveCteTests.cs`).
- Before relying on DbspNet recursion, Logicanet should add PBTs for multi-relation and non-linear bodies, or its IR should guarantee "linear, ≤1 import per branch". The second option can be met by hoisting invariant joins out of the loop (see C6).

### A3. Operators, types, aggregation vs Logica

**Operators.**
- Linear: `MapRows`, `FlatMapRows`, `Filter`, `MapFilterRows`, `Union`, `Difference`, `Negate`, `ZSetInput` (`ARCHITECTURE.md:209-224`; `LinearOperators.cs:70-230`).
- Stateful (`ARCHITECTURE.md:226-250`; `StatefulOperators.cs:80-1135`):
  - `DistinctOp`, `IncrementalAggregateOp`, `LinearAggregateOp`;
  - inner, left and full joins, plus a residual outer join;
  - TopK, PartitionedTopK and ranks, window aggregates, LAG/LEAD, temporal filter, lateness, `IntegrateOp`, point-in-time.
- Semi- and anti-joins have no dedicated operator; they are built from join plus `Difference` (`ARCHITECTURE.md:257-258`; `PlanToCircuit.cs:5399-5408`).

**Types.** `INTEGER`/`BIGINT`/`REAL`/`DOUBLE`, `DECIMAL(p,s)`, `VARCHAR` (UTF-8), `BOOLEAN`, `DATE`/`TIME`/`TIMESTAMP`, `INTERVAL` (`README.md:107-115`). ROW is flattened to leaf columns, so there is no struct value. There is no ARRAY, MAP, VARIANT/JSON value type or UUID (`skipped.md:695-711`). JSON support is limited to the scalar `JSON_EXTRACT_STRING` (`README.md:153`). Logica records and lists therefore have no DbspNet counterpart beyond record flattening.

**Aggregates, SQL level.** COUNT, SUM, AVG, MIN, MAX, exact COUNT(DISTINCT), STDDEV/VARIANCE, HLL, DDSketch quantiles, and FILTER (`README.md:159-165`).
**Aggregates, Core level.** A pluggable `IAggregator<TValue,TOut>` with `Compute` and an optional incremental `Update` (`Core/Operators/Stateful/Aggregators/IAggregator.cs:15-41`), plus `ILinearAggregator`/`IPartialAggregator` (`ARCHITECTURE.md:260-268`). Adding one at SQL level requires an `AggregateKind`, resolver and compiler arms (`ARCHITECTURE.md:437-440`).

| Logica | DuckDB SQL Logica emits | DbspNet SQL/plan | DbspNet Core |
|---|---|---|---|
| `Min=`, `Max=` | `MIN`, `MAX` | yes (trace-based; insert-only tables keep less state, `README.md:101-103`) | `MinMaxAggregator` |
| `+=` / `Sum=` | `SUM` (`expr_translate.py:44`) | yes (linear, trace-free) | yes |
| `Count=` | `COUNT(DISTINCT x)` on DuckDB (`dialects.py:475`) | `CountDistinct` | yes |
| `Avg=` | `AVG` | yes | yes |
| `ArgMin`/`ArgMax` | `argmin(a,v)` via library (`duckdb_library.py:27-32`) | **no** (`skipped.md:448`) | custom `IAggregator` |
| `List=` / `Array` / `Set=` | `ARRAY_AGG(...)`, `ARRAY_AGG(DISTINCT … ORDER BY …)` (`dialects.py:490`) | **no**, and no ARRAY type | custom aggregator, but no list value type in `StructuralRow` cells **[unverified]** |
| `++=` | `LIST_REDUCE(LIST(x),(a,b)->a\|\|b)` (`dialects.py:491`) | **no** | custom (string or array concat; order-dependent!) |
| `1=` / AnyValue | `MIN(x)` (`expr_translate.py:42`) | yes, as MIN | yes |
| `StringAgg` | `GROUP_CONCAT` (`dialects.py:477`) | **no** | custom |

Semantic note: Logica aggregates are only allowed in `distinct`-denoted heads (`rule_translate.py:878-886`). That matches DBSP's grouped aggregate, which emits one row per key with retract/insert on change. Order-dependent aggregates (`++`, ordered list) need a deterministic order key for incremental equivalence.

### A4. API surface and packaging

- **Target:** `net10.0` only, `LangVersion latest`, nullable enabled, warnings as errors (`Directory.Build.props`; `ARCHITECTURE.md:10`). A .NET 10/11 Logicanet can reference it. Nothing targets net11.
- **Distribution:** no NuGet metadata (`IsPackable`, `Version` or `PackageId` absent from the csprojs). Consume it by `ProjectReference`, a git submodule or a locally packed build. Dependencies: Core uses `Clast.BloomFilter` and `Clast.DatabaseDecimal`; Sql adds `System.IO.Hashing` (`ARCHITECTURE.md:38-43`).
- **AOT: not AOT-ready.** There is no `IsAotCompatible`.
  - The typed path emits types with `Reflection.Emit`: `TypedRowEmitter.cs:57` (`AssemblyBuilder.DefineDynamicAssembly`) and `EmittedEqualityCodec.cs:34`.
  - The structural path compiles expressions with `Expression.Lambda(...).Compile()` (`Expressions/ExpressionCompiler.cs:55-56`, and many in `TypedPlanCompiler.cs`).
  - Core uses `Expression.Compile` too (`Core/Circuit/Stream.cs:54`, `StateFootprint.cs:271`).
  - Under NativeAOT, Reflection.Emit fails and `Expression.Compile` drops to the interpreter **[inferred]**. The structural path might run interpreted; the typed path would not.
- **Internals exposure:** many `InternalsVisibleTo` (Core → Sql, Persistence, Connectors, Benchmarks; `src/DbspNet.Core/DbspNet.Core.csproj`). Key operator classes are internal. The public surface is `CircuitBuilder` extension methods, `ZSet`, `IndexedZSet`, `StructuralRow`, the `LogicalPlan` records, `CompiledProgram` (with `Table(name).Insert/Delete/Push`, `Step()`, `Outputs[...]`), and the Arrow boundary (`README.md:69-87, 227-228`).
- **What a Logicanet backend would consume:** `DbspNet.Sql` (the `LogicalPlan` records, `PlanToCircuit.CompileProgram`, `CompileOptions`, `CompiledProgram`) and `DbspNet.Core` (`CircuitBuilder`, `NestedOperators`, `IAggregator`) for anything the plan language cannot express.

---

## Part B — OpenIVM (`D:\repos\openivm`)

### B5. What it maintains, how, and whether Logica's output survives

**Declaration.**
- Syntax: `CREATE [OR REPLACE] MATERIALIZED VIEW [cat.][schema.]name [REFRESH EVERY '<interval>'] AS <query>`, refreshed with `PRAGMA refresh('name')`. Views can be chained into pipelines with cascade modes (`README.md:22-42, 66-80, 88-103`; `docs/refresh/pipelines.md:1-24`).
- It is a DuckDB extension: a parser extension intercepts the DDL and creates per-source delta tables, metadata, an `openivm_data_<view>` table and a user-facing view (`CLAUDE.md:45-55`).
- **Input is SQL text only.** Classification works on DuckDB's bound logical plan (`CLAUDE.md:49-63`). There is no plan-level API to target.

**Delta capture and propagation.**
- An optimizer extension injects a capture operator into INSERT, DELETE, UPDATE and MERGE plans on tracked tables. It writes `openivm_delta_<table>` rows with `openivm_multiplicity` ±1 (Z-set weight) and `openivm_timestamp` in the caller's transaction (`docs/internals/delta-tables.md:20-29`; `CLAUDE.md:115`).
- Refresh steps (`delta-tables.md:35-47`; `CLAUDE.md:57-63, 96-111`):
  1. Scan the deltas since `last_update`.
  2. Rewrite the plan with per-operator delta rules into a delta query.
  3. Insert the result into the view's delta table.
  4. Upsert by `RefreshType` (MERGE for grouped aggregates, counting consolidation for projections, group or partition recompute, or `FULL_REFRESH`).
  5. Publish the visible delta for downstream MVs.
  6. Clean up.
- Joins use 2^N−1 inclusion–exclusion terms, or N-term telescoping, with a maximum of 16 tables (`CLAUDE.md:84-94`; `docs/limitations.md:64`).
- The operator taxonomy follows DBSP §6: LINEAR, PRODUCT, STATEFUL, NON_LINEAR, FULL_ONLY (`docs/internals/linearity.md:13-25`).

**Supported SQL subset** (`README.md:121-142`; `limitations.md`):

| Construct | Strategy |
|---|---|
| SPJ, `WHERE`, expressions; UNION ALL; CTEs (inlined by DuckDB); UNNEST of constants; constant leaves | incremental, LINEAR (`linearity.md:21`; `union-all.md:27`; `cte-subquery.md:22-30`) |
| Inner, cross and arbitrary-predicate joins | incremental, PRODUCT |
| LEFT/RIGHT joins; FULL OUTER join | incremental MERGE or group recompute; MERGE plus recompute (`limitations.md:58-60`) |
| GROUP BY with SUM/COUNT/AVG/STDDEV; HAVING; ungrouped aggregates | incremental (`limitations.md:92-101`) |
| MIN/MAX | insert-only incremental, otherwise group recompute (`limitations.md:96`) |
| `arg_min`/`arg_max`, `bool_*`, `any_value` | group recompute (`limitations.md:17`; `CLAUDE.md:111`) |
| `LIST`/`array_agg` | affected-group recompute (`limitations.md:99`) |
| `COUNT(DISTINCT)` and other DISTINCT aggregates | GROUP_RECOMPUTE (`limitations.md:51`) |
| `STRING_AGG`/`GROUP_CONCAT`/`MEDIAN`/percentiles, regression aggregates | **FULL_REFRESH** (`limitations.md:17-18`) |
| `DISTINCT` (top level) | incremental; DISTINCT inside a larger query uses recompute (`distinct.md:133-139`) |
| `UNION` (distinct) | GROUP_RECOMPUTE (`union-all.md:116-121`) |
| `EXISTS`/`NOT EXISTS`/`IN`/`NOT IN`/SEMI/ANTI | aux-state (match counts), **only with one left base table and one right base table** and a projection/filter on the left (`semi-anti-join.md:29-34, 61-71`). A left side that is itself a join, a right side that is a derived table, or UNION ALL arms that each contain semi/anti → FULL_REFRESH (`:95-99`). Aggregates over semi/anti → group recompute or full (`limitations.md:21`) |
| Correlated scalar subqueries planned as `SINGLE` `DELIM_JOIN` | affected-key GROUP_RECOMPUTE on visible correlated keys (`limitations.md:54`; `cte-subquery.md:40-45`) |
| Window functions | partition recompute (`limitations.md:55-57`) |
| `ORDER BY … LIMIT k` | top-k at publication (`limitations.md:48-49`) |
| **Recursive CTEs** | **FULL_REFRESH**: "Semi-naive evaluation not yet implemented" (`limitations.md:27`; `cte-subquery.md:62`). In code, `REC_CTE` is not in the classifier switch and hits `default: MarkIncompatible` (`src/core/incremental_checker.cpp:641-643`) |
| Volatile functions (`RANDOM`, per-row `NOW`) | FULL_REFRESH (`limitations.md:41`) |
| UNNEST of a non-constant list | incompatible (`incremental_checker.cpp:429-435`) |

**Is Logica's typical output maintainable?** I compiled `tc.l` (facts, transitive closure, negation, `+=`, recursive `Min=`). Outputs are in `scratchpad/analysis/l/*.sql`.

1. **Facts** compile to `WITH t_0_Edge AS (SELECT * FROM (SELECT 1 AS col0, 2 AS col1 UNION ALL …))`. Constant leaves are LINEAR, so this is fine. In practice facts should be base tables if they are meant to change.
2. **Plain aggregation** (`Degree(x) += 1`) compiles to `SELECT …, SUM(1) … GROUP BY` and maps to AGGREGATE_GROUP MERGE. Fine.
3. **Negation** `~Edge(y, z)` compiles to `WHERE ((SELECT MIN(CASE WHEN x_7.unnested_pod = 0 THEN 1 ELSE NULL END) FROM t_0_Edge AS t_1_Edge, (select unnest([0]::double[]) as unnested_pod) as x_7 WHERE t_1_Edge.col0 = Edge.col1) IS NULL)`.
   - The source of this form is Logica's parser, which desugars `~P` into `IsNull(combine Min= 1 :- P)` (`parser_py/parse.py:1094-1135`), plus the `MagicalEntangle` builtin (`compiler/dialects.py:478`).
   - DuckDB 1.5.2 plans this as `DELIM_JOIN (SINGLE)` over a grouped `min` (verified with EXPLAIN). In OpenIVM it can at best be an affected-key GROUP_RECOMPUTE.
   - The equivalent `NOT EXISTS` plans as a `RIGHT_ANTI` comparison join (verified). That is OpenIVM's aux-state anti-join path, but only if the left side is a single base table. Logica's negated rules usually have join bodies, which fall back to FULL_REFRESH unless split into separate MVs.
   - Whether an upstream MV counts as a "base table" for the semi/anti extractor is **[unverified]**.
4. **Recursion.**
   - **DuckDB engine (default):** the default mode is `diamond` with depth 32 (`compiler/universe.py:752-757`). Output is a *script*: `CREATE OR REPLACE TABLE logica_home.TC_portal AS …`, re-executed by an `@Iteration` driver loop (`recursion_library.py:150-282`; sample `tc.sql`). It is not a view, so OpenIVM cannot maintain it.
   - **Other engines (default depth 8):** "vertical" unrolling gives a CTE chain `TC_r0 … TC_r7`, each level `UNION ALL` of base and `step(prev)` (sample `tc_sqlite.sql`). With `Min=` in recursion, every level has a `GROUP BY … MIN(...)`. Such a chain is non-recursive, so OpenIVM can classify it. The cost is O(depth) levels, and with MIN plus deletes it becomes group recompute per level. Non-linear recursion inlined by DuckDB could blow up exponentially **[unverified]**. The result is still "depth-N" semantics, not the fixpoint.
   - **`WITH RECURSIVE` (if Logicanet emitted it):** FULL_REFRESH.
5. **Lists and records.** `List=`, `Set=` and ArgMin go to group recompute; `++=` (via `LIST_REDUCE` over `LIST`) goes to group recompute at best **[unverified]**; `StringAgg` (`GROUP_CONCAT`) goes to FULL_REFRESH; `x in list` / Unnest of a column goes to FULL_REFRESH.
6. **One big CTE chain per predicate.** Logica's `FormattedPredicateSql` inlines every dependency into one `WITH` chain, and OpenIVM gives the *whole view* one `RefreshType` (`CLAUDE.md:98-109`). Mixing aggregates, negation and joins in one MV degrades it to GROUP_RECOMPUTE or FULL_REFRESH. One MV per IDB predicate, refreshed with cascade, is the shape OpenIVM is built for (`pipelines.md:1-24`).

**Constructs that break OpenIVM** (in Logica terms):
- any recursion (iteration scripts, or `WITH RECURSIVE`);
- `IsNull(combine …)` negation over join bodies;
- `GROUP_CONCAT`, `MEDIAN`, other holistic aggregates;
- unnest of columns;
- volatile functions;
- joins wider than 16 tables;
- semi/anti joins whose left side is a join (unless split into MVs);
- ungrouped aggregates over negation.

---

## Part C — Synthesis

### C6. Recommended IR boundary

```
Logica text
  │ parser (keep surface faithful: spans, annotations, NO negation desugaring)
  ▼
AST
  │ desugar functional predicates, ++/infix, records; resolve imports/functors; type inference
  ▼
Rule IR  (normalised Datalog)                       ← analyses: SCCs, strata, linearity,
  predicates (EDB/IDB/fact/external, typed columns,      monotonicity, semantics class
  set|bag, keys), rules = head(+agg spec) :- body
  body literals: Atom | Negation(conj) | Compare | Assign | InList/Unnest | SubAggregate
  annotations as data (@Recursive depth/mode/stop, @OrderBy, @Limit, @Ground, @Engine…)
  recursion STILL EXPLICIT (no unrolling here)
  │ rule → algebra translation, per stratum
  ▼
RA IR  (typed relational algebra DAG, named relations, explicit outputs)
  Scan, Values, Select, Map/Project, FlatMap(Unnest), Join(inner; equi keys + residual),
  SemiJoin, AntiJoin(keys, null-semantics), UnionAll, Distinct, Difference,
  Aggregate(keys, aggs with semantic properties), Window, TopK (sink-side only),
  Fixpoint{…}  (+ scalar Expr IR with a portable function catalog)
  │
  ├─► DuckDB SQL printer (stage 1): chooses Fixpoint lowering (unroll / iterate / WITH RECURSIVE)
  ├─► OpenIVM profile of the same printer: one MV per relation node, IVM-friendly shapes
  └─► DbspNet backend: RA → DbspNet LogicalPlan → PlanToCircuit.CompileProgram;
                       escape hatch RA → Core CircuitBuilder (custom IAggregator, multi-relation fixpoint)
```

**Which level each backend consumes, and why.**
- **DuckDB SQL printer → RA IR.** SQL is algebra with syntax. Printing from the RA IR lets the printer decide CTE inlining versus `CREATE TABLE` grounding, and choose how to lower a `Fixpoint`: unrolled CTE chain, iteration script (to reproduce Logica's diamond/iterative semantics), or `WITH RECURSIVE` when the fixpoint is linear and set-valued.
- **OpenIVM → SQL from the RA IR via an "IVM profile".** OpenIVM only accepts SQL text, so it cannot consume an IR directly (B5). The profile:
  - partitions the DAG into one `CREATE MATERIALIZED VIEW` per relation node (optionally inlining trivial SPJ nodes);
  - prints AntiJoin as `NOT EXISTS` (never `(SELECT MIN…) IS NULL`);
  - keeps a single aggregate at the top of a view and avoids DISTINCT under aggregates;
  - prints facts as base tables or constant CTEs;
  - routes recursion away from OpenIVM.

  The RA IR has to make these shapes *recognisable*. That is why AntiJoin must be a first-class node rather than an IsNull/aggregate encoding.
- **DbspNet → RA IR, lowered to DbspNet `LogicalPlan`.** This is the closest structural match (A1): Scan/Filter/Project/Join/SemiJoin(IsAnti)/UnionAll/Distinct/Difference/Aggregate/RecursiveCte map almost 1:1. It reuses DbspNet's ~6k-line `PlanToCircuit` (nulls, keys, parallel exchange, persistence, typed fast path), so Logicanet does not reimplement it.
  - Use the Core `CircuitBuilder` only where `LogicalPlan` cannot express a construct: ArgMin, List and `++` via custom `IAggregator`, and mutual recursion via a tagged-union relation in one `SemiNaiveFixpoint`.
  - Upstreaming the missing features to DbspNet is better than a parallel lowering: new `AggregateKind`s, a multi-relation recursive plan, and aggregation inside recursion.
  - **Never DbspNet via SQL text.** That would re-parse through a PostgreSQL-flavoured parser lacking FROM-less SELECT, arrays and structs (A1), and recursion structure would be lost.
- **The Rule IR is not a backend input.** It still has variables, unification and functional predicates. It is the place for analyses (stratification, linearity, semantics class), and could later feed a Datalog-native engine (Socrates, Clingo).

**Fixpoint node (RA IR).**
```
Fixpoint {
  Members:      [R1..Rk]            // one SCC = mutually recursive relations, each with schema
  Imports:      [X1..Xm]            // loop-invariant sub-DAGs, computed OUTSIDE (lower strata)
  Init[Ri]:     RA plan over Imports           // non-recursive branches
  Step[Ri]:     RA plan over Imports ∪ RecRef(Rj)  // recursive branches
  SetSemantics: bool                // Distinct per iteration (required for true fixpoint)
  Bound:        Unbounded | MaxIterations(n)    // Logica @Recursive depth; DuckDB default 32, else 8
  Stop:         None | Convergence | StopRelation(ref)   // Logica stop:, -1 = until fixpoint
  Schedule:     Jacobi | GaussSeidel            // vertical/flat vs diamond (in-place) iteration
  Facts:        per-branch #RecRefs (linearity), aggregates-in-loop with monotonicity class,
                negation-in-loop (non-stratifiable?), SemanticsClass (below), Stratum index
}
```

- **Imports separated from the body.** Every subterm that depends on no member should be hoisted into an import. This includes joins of two base relations, antijoins against lower strata, and aggregates over lower strata. The DbspNet body then becomes "one recursive reference plus one import per join" with only filter, map, join and union. That is exactly what `SemiNaiveFixpointOperator` handles safely (A2 caveats), and it is also how DBSP's δ₀/∫ brackets are meant to be used.
- **Stratified negation.**
  - Represent it as `AntiJoin(left, right)` where `right` comes from a strictly lower stratum. Inside a `Fixpoint`, `right` must be an import.
  - Negation through recursion (non-stratifiable) is legal in Logica only because Logica unrolls. Mark it `SemanticsClass = BoundedIteration`, and reject it for "true fixpoint" backends.
  - Aggregation edges get the same treatment, with one exception: lattice-monotone aggregates (Min=, Max=) inside a loop, such as shortest paths, form a recognisable class.
- **Semantics classes** (computed in the Rule IR, consumed by backends):
  - **(a) Positive, set-semantic, stratified recursion.** For example transitive closure or reachability. The true fixpoint *is* the intended meaning; Logica's depth is only an execution bound and silently truncates if too small.
    - DbspNet: native fixpoint, incremental, ignores the bound (or keeps it as a guard).
    - DuckDB: `WITH RECURSIVE … UNION` or iteration until convergence.
    - The printer should warn when a bounded unroll may truncate.
  - **(b) Monotone aggregation in recursion** (`Min=`/`Max=`).
    - It has a well-defined fixpoint without negative cycles, but DbspNet cannot express it: no aggregate in the scope and none allowed by SQL (A2).
    - OpenIVM cannot either.
    - Until DbspNet grows aggregate-in-scope, the only fallback is bounded unrolling (class c lowering).
  - **(c) Bounded iteration.** This covers `Sum=`/`Count=` in recursion, bag-semantic recursion, `stop:` predicates, neural/socratic modes, and non-stratifiable programs.
    - There is no fixpoint semantics: Logica's meaning is "apply F N times" (vertical: `P_r0 … P_rN`, `recursion_library.py:19-34`) or N in-place Gauss–Seidel sweeps (diamond, `recursion_library.py:164, 227-233`; `functors.py:505-514`).
    - To be faithful for DBSP, the iteration counter must become data. Either unroll into N non-recursive strata, or index the relation by iteration `R(i, …)` with `i < N`.
    - Unrolling gives N ordinary incremental layers, which is correct on any DBSP engine and on OpenIVM (as N chained MVs), at N× the operator cost.
  - **Gauss–Seidel caveat.** For classes (b) and (c), diamond and vertical intermediate states differ. The `Schedule` attribute keeps DuckDB output equal to the Python reference. Incremental backends should use Jacobi or the true fixpoint and document the difference.
- **Bag vs set has to be explicit on relations and operators.** Logica rule bodies are bag (`UNION ALL`, no DISTINCT in the generated SQL), while aggregated predicates must be `distinct`. DBSP needs `Distinct` placed deliberately: at the fixpoint, and wherever Logica demands sets. DbspNet recursion forces sets (`skipped.md:141-144`) and recomputes from scratch when an import delta has |weight| > 1 (`SemiNaiveFixpointOperator.cs:111-137`). The lowering should therefore insert `Distinct` on Fixpoint imports when `SetSemantics` holds.
- **Aggregates as a closed enum with properties.** Properties: linear/invertible, lattice-monotone, holistic, order-dependent, result type. Backends map them as follows:
  - DbspNet: `LinearAggregate` vs `IncrementalAggregate` vs custom `IAggregator`.
  - OpenIVM: MERGE vs group recompute vs full refresh.
  - Fixpoint legality.
- **Nested types stay explicit** (records, lists). The DbspNet backend can flatten records into leaf columns (as DbspNet does for ROW) and reject lists. The OpenIVM and DuckDB printers keep `STRUCT`/`LIST`.
- **`SqlExpr(...)` escape hatches** (used heavily in the DuckDB library, `duckdb_library.py:28-60`) must be marked non-portable in the Expr IR. They block the DbspNet backend for that relation.
- **Program as a DAG of named relations with stable identities.** It maps onto DbspNet `ProgramView`s (and snapshot fingerprints), OpenIVM MV names and pipelines, and DuckDB CTEs or grounded tables. Do not bake per-predicate CTE inlining into the IR.

**What not to copy from the Python compiler.**
1. Rule-level recursion unrolling *before* SQL generation (`functors.py:644-714`, called from `universe.py:752-757`). It erases the SCC structure and the Fixpoint, so neither incremental engine could recover it. Move unrolling into the DuckDB printer, driven by `Bound`/`Schedule`.
2. Parse-time negation desugaring into `IsNull(combine Min= 1 :- …)` (`parse.py:1094-1135`). Keep `Negation` until the RA IR and lower it to `AntiJoin`.
3. Engine-specific defaults inside the compiler core (DuckDB uses diamond/32, others 8; `universe.py:752-757`). Keep them as backend policy.

### C7. Theory, tied to what DbspNet implements

- **DBSP** (Budiu et al., VLDB 2023), cited in `README.md:3-8`. A recursive query is a *nested circuit*: an inner time dimension, δ₀ to lift the outer value into the inner stream, a feedback z⁻¹, ∫ to extract the fixpoint, and `distinct` on the recursive relation for set semantics and termination.
  - Datalog with stratified negation compiles to one fixpoint circuit per recursive stratum. Negation becomes Z-set difference/antijoin against relations computed in lower strata, i.e. outside the loop.
  - Incrementalising the nested circuit (applying the incrementalisation theorem in both time dimensions) yields an algorithm that generalises semi-naive evaluation to arbitrary insertions *and deletions*, for any body built from DBSP operators.
  - Everything in this bullet is from the paper and general knowledge; neither repo restates it. DbspNet's docs never mention Datalog (grep).
- **What DbspNet actually implements.**
  - **Naive nested circuit** (`FixpointOperator`): correct under retractions but recomputes every tick (`FixpointOperator.cs:27-33`).
  - **Hand-specialised semi-naive inserts plus DRED deletes** (`SemiNaiveFixpointOperator`) for one linear, positive, set-semantic recursion with a filter/map/inner-join/union body (`:12-43`). These are the classical Datalog maintenance algorithms, not DBSP's generic incremental nested circuit, which is explicitly deferred (`NestedScopeBuilder.cs:19-26`).
  - **Consequence for Logicanet:** today only class (a), linear and single-relation, is incrementally maintainable on DbspNet. Classes (b) and (c), and mutual recursion, need either unrolling into ordinary strata (works, cost × N) or upstream work. That work is a multi-relation fixpoint (or a tagged-union encoding through `SemiNaiveFixpoint`), aggregates and difference inside `NestedScopeBuilder`, and ideally the generic incremental nested circuit, which would also bring aggregation in recursion. The RA IR's explicit `Fixpoint{Members, Imports, Bound, Stop, Schedule, SemanticsClass}` is what makes each of those options a backend decision rather than a frontend rewrite.
- **OpenIVM.** It explicitly lacks semi-naive evaluation (`limitations.md:27`). Two strategies are possible for recursive strata under OpenIVM:
  - bounded unrolling as chained MVs (classes a, b and c, at depth-N semantics);
  - Logicanet itself generating semi-naive/DRED delta SQL that reads OpenIVM's `openivm_delta_*` tables (feasibility **[unverified]**; it would bypass OpenIVM for those strata).

---

## Appendix — evidence and unverified items

**Generated SQL samples** are in `scratchpad/analysis/l/`:
- `tc.l` source;
- `tc.sql`: DuckDB diamond `CREATE OR REPLACE TABLE … TC_portal`;
- `tc_sqlite.sql`: vertical unroll `TC_r0..TC_r7`, plus `Dist` with `GROUP BY … MIN` per level;
- plan checks `plan.py`, `plan2.py`: DELIM_JOIN SINGLE for Logica negation, RIGHT_ANTI for NOT EXISTS, REC_CTE for recursive CTE, all on DuckDB 1.5.2.

**Unverified items:**
1. DbspNet semi-naive correctness for non-linear recursion and for branches with ≥2 imports. My reading says both are unsafe; tests cover only single-table transitive closure.
2. Building `RecursiveCtePlan` outside the resolver given `CteRef.Plan`'s internal setter.
3. DbspNet `StructuralRow` holding list values for custom aggregators.
4. NativeAOT behaviour of DbspNet's structural path.
5. OpenIVM treating an upstream MV as a "base table" for the semi/anti aux-state path.
6. The OpenIVM strategy for `LIST_REDUCE(LIST(...))` and `ARRAY_AGG(DISTINCT … ORDER BY …)`.
7. Exponential plan growth for unrolled non-linear recursion in DuckDB/OpenIVM.
8. DuckDB 2.0.1 plans (OpenIVM's target) versus the 1.5.2 plans I inspected.
9. Feldera recursion capabilities (general knowledge only).
