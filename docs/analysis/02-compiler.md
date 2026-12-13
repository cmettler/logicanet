# 02 — Logica compiler (AST → SQL), analysis for the Logicanet C# port

Source: `D:\repos\logica` at `dd47d30`. All paths below are relative to that root. Line numbers are from that commit.
Reference runs: Python 3.12.12, duckdb 1.5.2, numpy 2.4.4. `logica.py` cannot be started directly on Windows
(`tools/proposition_repl.py:20` imports `readline`), so every run went through a driver in the scratchpad that stubs
`readline` and calls `logica.py` unchanged:
`<scratchpad>\analysis\run_logica.py`.
Test programs are in `...\scratchpad\analysis\progs\`, generated SQL and plan JSON in `...\scratchpad\analysis\out\`.
Nothing was written inside `D:\repos`.

Legend: **[V]** verified by running the reference compiler and/or DuckDB 1.5.2; **[R]** read from source only;
**[U]** unverified / inferred.

## 0. Findings that change the brief's assumptions

1. **Default recursion on DuckDB is not "unroll 8 times".** `compiler/universe.py:751-757`: for engine `duckdb` the
   default is `mode = 'diamond'`, `depth = 32`. Depth 8 with static unrolling is the default only for the other engines.
   Diamond mode produces *several SQL statements plus an iteration descriptor* that a runtime driver ("Concertina",
   `common/concertina_lib.py`) must loop. A single self-contained SQL statement is produced for a recursive DuckDB
   program only when the user writes `@Recursive(P, N, mode: null)` with N ≤ 20 **[V]** (or, from reading
   `functors.py:831-834`, any N together with `iterative: false` **[R]**).
2. **The compiler's real output is a plan, not a script.** `LogicaProgram.execution` (class `Logica`,
   `universe.py:63-142`) holds `table_to_export_map` (action name → SQL), `dependency_edges`,
   `data_dependency_edges`, `iterations`, `preamble`, `main_predicate_sql`. `logica.py print` concatenates the pieces
   in DFS order, which for iterative programs is not an executable order (it prefixes
   `SELECT Error("This program requires iteration via Concertina engine.");`, `logica.py:389-393`).
3. **Three defects in the reference found while testing** (details in §3 and §6):
   - a functor copy of an `∞` diamond recursion stops after two rounds and returns a wrong result **[V]**;
   - a user `@Ground(P)` on a diamond-recursive predicate is silently dropped **[V]**;
   - printed statement order is not deterministic across processes for programs with a multi-member iteration **[V]**.
4. Negation is **not** `NOT EXISTS`, outer joins are **not** `LEFT JOIN`, `distinct` is **not** `SELECT DISTINCT`.
   The compiler emits only comma joins + `WHERE`, `GROUP BY`, `UNION ALL`, and correlated scalar aggregate subqueries.

---

## 1. Pipeline

Entry points: `logica.py:368-393` (`print`) and `tools/run_in_terminal.py:136-150` (`run`), both doing
`parse.ParseFile(...)['rule']` → `universe.LogicaProgram(rules, user_flags)` → `FormattedPredicateSql(predicate)`.
`run`/`compile` then hand `program.execution` to `concertina_lib.BuildConcertina` (`common/concertina_lib.py:566-633`).

The AST is plain nested `dict`/`list`; strings are `HeritageAwareString` (a `str` subclass carrying source span,
`parser_py/parse.py:51-98`). There are no node classes; every pass is a tree walk keyed on dict keys.

### Stage A — rewrites that happen inside the parser (`parser_py/parse.py`), i.e. *before* "parsed AST"

The compiler never sees these constructs, so the port must put them somewhere:

| Pass | Where | Output |
|---|---|---|
| Functor call `R := F(A: V)` → `@Make(R, F, {A: V})` rule | `parse.py:1236-1273` | annotation rule |
| `F(x) --> e` → `@CompileAsUdf(F)` + `F(x) = e` | `parse.py:1276-1289` | 2 rules |
| `order_by(...)`/`limit(...)` head denotations → `@OrderBy`/`@Limit` rules | `parse.py:1751-1778` | annotation rules |
| Negation `~P` → `IsNull(combine Min= 1 :- P)` | `parse.py:1094-1153` | `call IsNull` over a `combine` |
| `A => B` → `~(A, ~B)` | `parse.py:1047-1068` | nested negation |
| `l[i]` → `Element(l, i)` (nested for `l[i, j]`) | `parse.py:932-968` | `call Element` |
| `x Op= e :- body`, `Op{e :- body}`, `combine Op= e :- body` → `combine` rule with head `Combine(logica_value? Op= e)` | `parse.py:690-809` | `combine` node (a nested rule) |
| **DNF**: body disjunction `|` → one rule per disjunct | `DisjunctiveNormalForm`, `parse.py:1626-1686`, applied at `1837` | more rules |
| **Multi-body aggregation**: predicate with >1 `distinct` rules → rules renamed `P_MultBodyAggAux` (aggregations stripped) + one aggregating rule `P(...) distinct :- P_MultBodyAggAux(...)` | `MultiBodyAggregation`, `parse.py:1490-1623`, applied at `1839` | rules |
| **Aggregation as expression**: `{operator, argument}` → `{expression: call Op(argument)}`; `+`→`Agg+`, `++`→`Agg++`, `*`→`` `*` `` | `AggergationsAsExpressions`, `parse.py:1689-1748`, applied at `1841` | rules |
| Import prefixing/renaming | `parse.py:1843-1912` | rules |

Note: disjunction that survives inside a `combine`/negation is a compile error (`rule_translate.py:711-716`).

### Stage B — `LogicaProgram.__init__` (`compiler/universe.py:598-686`)

| # | Pass | Code | Produces |
|---|---|---|---|
| B1 | **Recursion unfolding** (`UnfoldRecursion`) | `universe.py:608`, `731-757` | new rule list (deep copy) with recursion replaced by `@Make`/`@Ground`/`@Iteration` rules |
| B1a | throw-away `Annotations(rules, {})` to read `@Recursive` → `depth_map` | `universe.py:732-733` | dict `pred → {'1': depth, 'stop':…, 'mode':…}` |
| B1b | `neural_logica.RewriteNeuralTargets` (no-op without `@NeuralTarget`) | `universe.py:738` | rules |
| B1c | `InscribeOrbits`: writes `satellites` (and the `stop` predicate) into `body.conjunction.satellites` so they count as dependencies | `universe.py:703-729`, `739` | mutated rules |
| B1d | `functors.Functors(rules)`: dependency maps `direct_args_of`, `args_of` (transitive closure; numpy matrix squaring if numpy importable, else memoised BFS) | `functors.py:100-121`, `213-284` | `Functors` object |
| B1e | `neural_logica.ExtractNeuralComponents(f)` (empty without `@NeuralTarget`) | `universe.py:745` | `self.neural_components` |
| B1f | `Functors.UnfoldRecursions(depth_map, default_mode, default_depth)` | `functors.py:644-707` | rules; see §3 |
| B2 | Dollar-param scan `${name}` over *every string in the AST* (incl. `full_text`) | `universe.py:614`, `830-851` | `self.dollar_params` |
| B3 | **Annotation collection #1** `Annotations(rules, user_flags)` | `universe.py:618`, `165-180`, `486-589` | `annotations[@Name][subject] = {arg: value, '__rule_text'}`; `flag_values` |
| B4 | **Functor expansion** `RunMakes` → `Functors.MakeAll` | `universe.py:637`, `822-828`; `functors.py:304-339`, `388-454` | `extended_rules` (original + cloned/renamed rules `X_fN`), `self.functors` |
| B4a | nil pruning `RemoveRulesProvenToBeNil` (rules referencing `nil` dropped, predicates with no surviving rule become `nil` transitively) | `functors.py:709-765` | renames heads to `Nullified…`, replaces refs by `nil` |
| B5 | Append **dialect library** (re-parsed from text on every construction) | `universe.py:640-642`, `dialects.py:507-508` | `extended_rules += library_rules` |
| B6 | `neural_logica.CompleteFunctorIslands(extended_rules)` — **on the plain SQL path**, see §3.6 | `universe.py:647`, `neural_logica.py:959-1128` | clones portals/`@Ground`/`@Iteration` per functor family |
| B7 | `neural_logica.AppendAutoGrounds` (returns immediately unless an `@Iteration` has `neural`/`socratic`/`neural_target`) | `universe.py:652`, `neural_logica.py:821-…` | — |
| B8 | `neural_logica.ExtractColumnClasses` (empty unless program is neural) | `universe.py:657`, `neural_logica.py:320-331` | `self.column_classes` |
| B9 | Rule index: `self.rules = [(pred, rule)]`, `self.defined_predicates` | `universe.py:659-662` | list (linear scans later, `GetPredicateRules` `856-859`) |
| B10 | `CheckDistinctConsistency` | `universe.py:663`, `688-701` | error or nothing |
| B11 | **Annotation collection #2** on `extended_rules` (functors created new annotation rules) | `universe.py:666` | `self.annotations` |
| B12 | `neural_logica.CheckNeuralPredicatesIterate` | `universe.py:667` | error or nothing |
| B13 | **Type inference hook (whole program)**: `infer.TypesInferenceEngine(rules, dialect).InferTypes()`, `TypeErrorChecker` | `universe.py:674-675`, `805-820` | AST mutated in place (`node['type'] = {the_type, rendered_type, type_name, element_type_name, combine_psql_type}`); `predicate_signatures`; `required_type_definitions`; `typing_preamble` |
| B14 | `neural_logica.CompilePlans`, `socratic_logica.CompilePlans` | `universe.py:680-681` | `self.neural_plans` (empty for plain programs) |
| B15 | `BuildUdfs` (compiles each `@CompileAsUdf` twice, `@BareAggregation`) | `universe.py:684`, `759-800` | `custom_udfs`, `custom_udf_definitions` |

Type checking is on by default for `psql`, `duckdb`, `clickhouse` (`universe.py:369-384`); it can be turned off with
`@Engine("duckdb", type_checking: false)`, but then typed list literals fail (`expr_translate.py:285-288`) and
`TypeRepr` (needed by diamond portals) has no type.

### Stage C — `FormattedPredicateSql(name)` (`universe.py:1114-1176`)

| # | Pass | Code | Produces |
|---|---|---|---|
| C1 | `InitializeExecution` | `1068-1084` | fresh `Logica` execution: preamble text, dialect object, `iterations` (from `@Iteration`), `workflow_predicates_stack=[name]` |
| C2 | `PredicateSql(name)` | `886-932` | SQL string of the main predicate: one rule → that rule's SELECT; several rules → `SELECT * FROM (r1 UNION ALL r2 …) AS UNUSED_TABLE_NAME`; then `ORDER BY`/`LIMIT` |
| C3 | per rule `SingleRuleSql` | `1274-1329` | SQL string of one rule |
| C3a | (combine only) `dialect.DecorateCombineRule` | `1280-1281`, `dialects.py:342-409` | rule with `MagicalEntangle` + `x in [0]` |
| C3b | **Rule normalisation** `rule_translate.ExtractRuleStructure` | `rule_translate.py:854-888` | `RuleStructure` (§1.1) |
| C3c | **Predicate injection / inlining** `RunInjections` (fixed point) | `universe.py:1197-1272` | `RuleStructure` with callee tables merged in |
| C3d | **Variable elimination** `ElliminateInternalVariables(assert_full_ellimination=True)` | `rule_translate.py:309-446` | substitutions applied; error if a variable cannot be assigned |
| C3e | `UnificationsToConstraints` | `rule_translate.py:462-483` | leftover unifications become `==` constraints |
| C3f | **Type inference hook (per rule, post-injection)** `infer.TypeInferenceForStructure` | `universe.py:1292-1302`, `infer.py:531-611` | types on the structure's expressions; more record types; `typing_preamble` rebuilt |
| C3g | nil check | `universe.py:1304-1314` | `/* nil */ SELECT NULL FROM (SELECT 42 AS MONAD) AS NIRVANA WHERE MONAD = 0` or error |
| C3h | **SQL generation** `RuleStructure.AsSql` | `rule_translate.py:485-585` | SELECT text; recursion into referenced tables via `SubqueryTranslator.TranslateTable` and into `combine` via `TranslateRule` |
| C4 | Table reference resolution `SubqueryTranslator.TranslateTable` | `universe.py:1480-1498` | alias target: `table_aliases` entry / grounded table name / CTE name / inline `(subquery)` / raw external name |
| C4a | Grounded predicate → `TranslateTableAttachedToFile` | `1377-1443` | `CREATE OR REPLACE TABLE … AS …;` stored in `table_to_export_map`, `defines_and_exports`; edge in `dependency_edges` |
| C4b | CTE predicate → `TranslateWithedTable` | `1445-1471` | `table_to_with_sql_map[cte_name] = sql`; appended to `table_to_with_dependencies[parent]` |
| C5 | `PerformIterationClosure` (if one member of an `@Iteration` was compiled, compile all) | `1090-1112` | more entries in `table_to_export_map` |
| C6 | `UpdateExecutionWithTyping` | `1086-1088` | `preamble += typing_preamble` |
| C7 | **WITH-clause assembly** `GenerateWithClauses(name)` | `1331-1344` | `WITH a AS (…),\nb AS (…)` prefix, in post-order (dependencies first) |
| C8 | UDF definitions, defines/exports concatenation | `1141-1149` | script text |
| C9 | **Flag substitution** `UseFlagsAsParameters` — textual `${flag}` replace on finished SQL, to a fixed point (≤100 rounds) | `1151`, `1164-1174`, `1178-1195` | final strings |

**Dependency ordering** is not a compiler pass. Within one statement it falls out of post-order appends
(`universe.py:1464-1470`). Across statements the compiler only records edges
(`dependency_edges` at `1380-1383`, `data_dependency_edges` at `1495-1497`); ordering is done at run time by
`Concertina.SortActions` (`concertina_lib.py:86-143`).

### 1.1 `RuleStructure` — the only real IR (`rule_translate.py:187-214`)

| Field | Meaning |
|---|---|
| `tables: OrderedDict[alias → predicate]` | FROM items |
| `vars_map[(alias, field)] → var`, `inv_vars_map[var] → (alias, field)` | column ↔ variable binding |
| `vars_unification: [{left, right}]` | pending equalities |
| `constraints: [expr]` | WHERE conjuncts |
| `select: OrderedDict[field → expr]` | SELECT list (int keys are positional → `colN`) |
| `unnestings: [[var_expr, list_expr]]` | `x in list` |
| `distinct_vars` | GROUP BY keys = select keys minus aggregated ones, `sorted(key=str)` (`884-887`) |
| `external_vocabulary` | outer-query variable → SQL text, for correlated `combine` |
| `synonym_log`, `vars_heritage_map`, `full_rule_text` | diagnostics |

`ExtractRuleStructure` steps (`854-888`): deep-copy rule → `DisambiguateCombineVariables` (rename variables first
introduced inside a `combine` to `v # disambiguated with x_N`, `817-851`) → `InlinePredicateValues` (every
expression-position call to something that is neither a built-in nor a UDF becomes a fresh variable `x_N` plus a body
conjunct `P(args…, logica_value: x_N)`; does not descend into `combine`, `750-789`) → `HeadToSelect` (`67-84`;
empty head gets `atom = 'yes'`) → for each select entry that is a bare variable add `var == fresh x_N` (`869-874`) →
`ExtractConjunctiveStructure` (`670-718`):

- predicate call in `<=,<,>,>=,!=,&&,||,!,IsNull,Like,Constraint,is,is not,~` → constraint (`592-596`);
- other predicate call → new table alias, and per argument a fresh `x_N` unified with the argument (`598-616`);
- `a == b`: unification if either side is a variable or a record, else an `==` constraint (`675-708`);
- `x in L`: if `L` is `Container(...)` → constraint `In(x, L)` **[U: `In` is not a known function, so this looks dead on DuckDB]**; otherwise an unnesting plus `x == ValueOfUnnested(x_N)` (`619-667`).

Variable elimination (`309-446`): "internal" = all mentioned variables minus those bound to a column/unnest/outer
vocabulary. Loop until no change: for each unification, if one side is an internal variable that does not occur in
the other side (also not inside combines), and either the other side uses only extracted variables or the variable is
a user variable (not `x_…`), substitute it everywhere. Record patterns are destructured
(`{a: x} == e` ⇒ `x := e.a`). Whatever remains becomes a WHERE equality.

Injection rule (`universe.py:1209-1211`, `260-267`): a referenced predicate is inlined iff it has **exactly one rule**,
the rule is **not `distinct`**, and it has none of `@OrderBy`, `@Limit`, `@Ground`, `@NoInject`, `@With`. Everything
else is a table: grounded table if `@Ground`; otherwise a CTE (default — `Annotations.With` returns `True` unless
`@NoWith`/`@Ground`, `428-444`); `@NoWith` gives an inline `(subquery)` recompiled at every reference (`1491-1492`).

---

## 2. Annotations

Recognised names: `Annotations.ANNOTATING_PREDICATES`, `universe.py:156-163`. Any other `@X` head is a compile
error (`494-500`). Arguments are evaluated by compiling the head record to JSON text with a `QL` in
`convert_to_json` mode and `json.loads` (`534-558`): positional args become keys `"1"`, `"2"`, …; arg `0` is the
subject; predicate literals become `{"predicate_name": "P"}`. Variables and aggregations are rejected (`523-550`).
A subject may be annotated at most once per annotation (`578-586`).

| Annotation | Arguments | Semantics | Code |
|---|---|---|---|
| `@Engine(name, k: v…)` | engine string; `type_checking: bool`; DuckDB keys `threads: n`, `extensions: str|[str]`, `motherduck: bool`, `clingo: bool|{…}` | Selects dialect (default `duckdb`, or user flag `logica_default_engine`, `168-171`). `threads` → `set threads to N;`; `extensions` → `LOAD '<path>';`; `motherduck` suppresses the sequence; `clingo` registers Python UDFs on the connection | `362-384`, `195-222`, `1349-1352`, `common/duckdb_logica.py:41-57` |
| `@Recursive(P, N, …)` | `N` depth (`-1`/`∞` = unbounded → `1000000000`; `0` = do not unfold); `mode: "diamond"|"iterative"|"neural"|"socratic"|null`; `iterative: bool` (legacy); `stop: Pred`; `satellites: [Pred]`; `ignition: n`; `stop_cadence: n` | See §3 | `universe.py:731-757`, `functors.py:638-848` |
| `@Iteration(Name, predicates: [P…], repetitions: N, stop_signal: "file", stop_cadence: n, mode: "diamond", neural:, socratic:, neural_target:)` | normally generated by the recursion library; user-writable | Passed through to the runtime as `execution.iterations[Name]`; compiler only uses it for the iteration closure | `313-332`, `1082`, `1090-1107` |
| `@OrderBy(P, "col", …)` / head `order_by(…)` | positional strings; `"col desc"` or a following `"DESC"` element | Appends ` ORDER BY …` to `P`'s SQL wherever `P` is compiled (also inside a CTE). Blocks injection. Columns are checked against the inferred signature | `346-349`, `453-466`, `861-884` |
| `@Limit(P, n)` / head `limit(n)` | one int | Appends ` LIMIT n`. Blocks injection | `334-344`, `446-451` |
| `@Ground(P)`, `@Ground(P, "db.table")`, `@Ground(P, Q)` | optional table name or another grounded predicate (share its table); `overwrite: bool` (default true); `copy_to_file: "path"` (DuckDB only) | `P` is materialised: `CREATE OR REPLACE TABLE <name> AS <sql>;` (+ `COPY <name> TO '<path>';`), default name `<Dataset>.P`. If `P` has no rules it is just a name for an existing table. Blocks injection, creates a plan action and a dependency edge | `397-418`, `1377-1443` |
| `@With(P)` / `@NoWith(P)` | — | Force CTE (and block injection) / force inline subquery. Both together is an error | `420-444` |
| `@NoInject(P)` | positional only | Never inline `P` | `257-258` |
| `@Dataset("name")` | singleton | Default schema for grounded tables; default `logica_home` on DuckDB | `351-360` |
| `@AttachDatabase("alias", "path")` | one string | Preamble `DETACH DATABASE IF EXISTS alias; ATTACH DATABASE 'path' AS alias;` (+ ` (TYPE SQLITE)` if path ends in `.sqlite`). If alias is `logica_home`, schema creation is skipped | `269-292`, `196-199` |
| `@DefineFlag("name", "default")` | default string | Declares a flag; CLI `--name=value`. Undeclared user flags are an error | `236-255`, `logica.py:75-94` |
| `@ResetFlagValue("name", "value")` | | Overrides the default (user flag still wins) | `242-243` |
| `${name}` | anywhere in program text | Textual replacement in the *finished SQL*, repeated until stable (flags may refer to flags). `${YYYY…}`, `${MM}`, `${DD}` are exempt from the "must be defined" check | `830-834`, `1178-1195` |
| `FlagValue("name")` | built-in call | Flag value as a string literal | `expr_translate.py:627-642` |
| `@Make(R, F, {A: V})` / `R := F(A: V)` | predicate, functor, map arg→predicate (or int/string constant → generated `LogicaCompilerConstantN`) | Clone `F` and everything between `F` and the substituted arguments, with arguments replaced; clones named `X_fN` (N = creation counter), call-key cached; clones inherit `@Limit/@OrderBy/@Ground/@NoInject/@Iteration` of their originals | `functors.py:162-183`, `300-454`, `356-377` |
| `@CompileAsUdf(F)` / `F(x) --> e` | — | Emits `CREATE TEMP FUNCTION F(x ANY TYPE) AS (…)` for non-psql engines. **Invalid on DuckDB [V]** (`Parser Error … near "ANY"`; test suite comment "There are not UDFs in DuckDB", `integration_tests/run_tests.py:311`) | `universe.py:294-301`, `956-1066` |
| `@CompileAsTvf(P, [args])` | | BigQuery `CREATE TEMP TABLE FUNCTION`. Not for DuckDB | `303-311`, `1154-1156` |
| `@BareAggregation(F, semigroup: G)` | | PostgreSQL `CREATE AGGREGATE`. Not for DuckDB | `776-800` |
| `@DifferentiallyPrivate(P)` | | `SELECT WITH DIFFERENTIAL_PRIVACY` (BigQuery) | `rule_translate.py:495-498` |
| `@Extension("name")` | | DuckDB preamble `LOAD '<name>.duckdb_extension';`, resolved against cwd then `~/.logica/extensions/` | `220-234` |
| `@NeuralTarget(Loss, learn: [W], …)` | | Neural training (other agent). Rewritten at `universe.py:738` | `neural_logica.py:622-…` |
| `@Flag` | — | Listed but never read **[R]** | `157` |

Existence check: `@Limit, @OrderBy, @NoInject, @CompileAsTvf, @With, @NoWith, @CompileAsUdf` must name a predicate
that exists (`468-484`).

DuckDB preamble actually emitted **[V]**:

```sql
-- Initializing DuckDB environment.
create schema if not exists logica_home;
-- Empty record, has to have a field by DuckDB syntax.
drop type if exists logicarecord893574736 cascade; create type logicarecord893574736 as struct(nirvana numeric);
create sequence if not exists eternal_logical_sequence;

-- Logica type: logicarecord599365031
drop type if exists logicarecord599365031 cascade; create type logicarecord599365031 as struct(col0 double, col1 double);
```

The type definitions come from type inference (`type_inference/research/infer.py:793-850`); names are
`'logicarecord%d' % (md5(rendered_type)[:16] % 10**9)` (`infer.py:697-701`), so they are stable. Note the preamble
does `drop type … cascade` on every run. Four library-derived types are always emitted, used or not.

---

## 3. Recursion

### 3.1 Analysis and strategy selection

`Functors.RecursiveAnalysis` (`functors.py:780-848`):

- A recursive component ("cover") is the set of predicates mutually reachable through `args_of`
  (`783-799`); `_MultBodyAggAux` helpers are skipped as seeds.
- The **representative** `p` of a component is `min(c ∩ annotated)` if any member has `@Recursive`, else `min(c)`
  (lexicographic, `815-818`). Depth and options are read from `p` only.
- `-1` → `1000000000` (`823-824`); `neural`/`socratic` default to `-1` (`819-822`).
- Style (`827-839`):
  1. `mode` (or the engine default) in `diamond|neural|socratic` → **diamond**;
  2. `mode == "iterative"`, or `iterative: true`, or (`iterative` not false and depth > 20) → **iterative_horizontal**;
  3. `IsCutOfCover(p, c)` (every cycle passes through `p`, `767-778`) → **vertical**;
  4. otherwise → **horizontal**.

Engine defaults (`universe.py:751-757`): DuckDB → `default_mode='diamond'`, `default_depth=32`; others →
`None`, `8`. On DuckDB the only way to reach styles 3/4 is an explicit `mode: null` **[V]**.

All four styles work the same way mechanically: rename rule heads/body references in place, then **generate Logica
source text** for a small "library" of `@Make` rules (`compiler/dialect_libraries/recursion_library.py`),
**parse it**, and append it. The actual copying is done later by the ordinary functor pass (B4).

### 3.2 Vertical (static unroll, one statement) — `functors.py:588-636`, `recursion_library.py:19-62`

Head `P` → `P_recursive_head`, self references → `P_recursive`, other cover members `C` → `C_recursive_head`. Library:

```
P_r0 := P_recursive_head(P_recursive: nil);
P_r1 := P_recursive_head(P_recursive: P_r0);
…
P_rN := P_recursive_head(P_recursive: P_r{N-1});
P := P_rN();
C := C_recursive_head(P_recursive: P);      # for each other cover member
```

So depth N means N+1 applications of the rules; level 0 keeps only the base rules because rules mentioning `nil` are
pruned. The result is a **chain of CTEs in a single statement**.

(a) Linear TC, `@Recursive(TC, 3, mode: null)` **[V]** (`progs/tc_vert.l`; ran and returned the 6 expected pairs):

```sql
WITH t_1_Edge AS (SELECT * FROM (
    SELECT 1 AS col0, 2 AS col1 UNION ALL SELECT 2 AS col0, 3 AS col1 UNION ALL SELECT 3 AS col0, 4 AS col1
) AS UNUSED_TABLE_NAME  ),
t_12_TC_MultBodyAggAux_recursive_head_f1 AS (SELECT * FROM (
    SELECT t_13_Edge.col0 AS col0, t_13_Edge.col1 AS col1 FROM t_1_Edge AS t_13_Edge
) AS UNUSED_TABLE_NAME  ),
t_11_TC_r0 AS (SELECT
  TC_MultBodyAggAux_recursive_head_f1.col0 AS col0, TC_MultBodyAggAux_recursive_head_f1.col1 AS col1
FROM t_12_TC_MultBodyAggAux_recursive_head_f1 AS TC_MultBodyAggAux_recursive_head_f1
GROUP BY TC_MultBodyAggAux_recursive_head_f1.col0, TC_MultBodyAggAux_recursive_head_f1.col1),
t_8_TC_MultBodyAggAux_recursive_head_f2 AS (SELECT * FROM (
    SELECT t_9_Edge.col0 AS col0, t_9_Edge.col1 AS col1 FROM t_1_Edge AS t_9_Edge
   UNION ALL
    SELECT TC_r0.col0 AS col0, t_10_Edge.col1 AS col1
    FROM t_11_TC_r0 AS TC_r0, t_1_Edge AS t_10_Edge
    WHERE (t_10_Edge.col0 = TC_r0.col1)
) AS UNUSED_TABLE_NAME  ),
t_7_TC_r1 AS (… GROUP BY …),
t_4_TC_MultBodyAggAux_recursive_head_f3 AS (… reads t_7_TC_r1 …),
t_3_TC_r2 AS (… GROUP BY …),
t_0_TC_MultBodyAggAux_recursive_head_f4 AS (… reads t_3_TC_r2 …)
SELECT … FROM t_0_TC_MultBodyAggAux_recursive_head_f4 AS … GROUP BY …;
```

(whitespace condensed; exact text in `out/tc_vert.TC.sql`).

(b)/(d) Non-linear with aggregation, `D(x,y) Min= d :- E(x,y,d); D(x,z) Min= D(x,y)+D(y,z);`
`@Recursive(D, 2, mode: null)` **[V]**:

```sql
t_4_D_MultBodyAggAux_recursive_head_f2 AS (SELECT * FROM (
    SELECT t_5_E.col0 AS col0, t_5_E.col1 AS col1, t_5_E.col2 AS logica_value FROM t_1_E AS t_5_E
   UNION ALL
    SELECT D_r0.col0 AS col0, t_6_D_r0.col1 AS col1,
      ((D_r0.logica_value) + (t_6_D_r0.logica_value)) AS logica_value
    FROM t_7_D_r0 AS D_r0, t_7_D_r0 AS t_6_D_r0
    WHERE (t_6_D_r0.col0 = D_r0.col1)
) AS UNUSED_TABLE_NAME  ),
t_3_D_r1 AS (SELECT
  D_MultBodyAggAux_recursive_head_f2.col0 AS col0,
  D_MultBodyAggAux_recursive_head_f2.col1 AS col1,
  MIN(D_MultBodyAggAux_recursive_head_f2.logica_value) AS logica_value
FROM t_4_D_MultBodyAggAux_recursive_head_f2 AS D_MultBodyAggAux_recursive_head_f2
GROUP BY D_MultBodyAggAux_recursive_head_f2.col0, D_MultBodyAggAux_recursive_head_f2.col1),
```

The level-k CTE is referenced twice by level k+1; this stays linear in size only because the level is a CTE.
Aggregation inside recursion is nothing special: each level is "union of rule bodies → GROUP BY + aggregate".

(c) Mutual recursion `Even(0); Odd(x+1) :- Even(x), x<6; Even(x+1) :- Odd(x), x<6;` with
`@Recursive(Even, 3, mode: null)` **[V]**: `Even` cuts the cycle, so only `Even` is unrolled; `Odd` has one
non-distinct rule and is *injected* into each level:

```sql
t_2_Even_r1 AS (SELECT * FROM (
    SELECT ((((Even_r0.col0) + (1))) + (1)) AS col0
    FROM t_3_Even_r0 AS Even_r0
    WHERE (((Even_r0.col0) + (1)) < 6) AND (Even_r0.col0 < 6)
   UNION ALL
    SELECT 0 AS col0
) AS UNUSED_TABLE_NAME  ),
```

### 3.3 Horizontal (flat static unroll) — `functors.py:456-499`, `recursion_library.py:64-101`

Used when the representative does not cut every cycle. Heads `P` → `P_ROne`, body refs `C` → `C_RZero` for all cover
members; library, for every member `P` and `i` in `0..N`:

```
P_fr0 := P_ROne(A_RZero: nil, B_RZero: nil);
P_fri := P_ROne(A_RZero: A_fr{i-1}, B_RZero: B_fr{i-1});
P := P_frN();
```

Every member advances one step per level (Jacobi style). **[V]** with `progs/horiz.l`
(CTEs `t_3_A_fr0`, `t_1_B_fr1`, final `A`; empty levels are nil-pruned).

### 3.4 Iterative horizontal ("iterative" mode) — `functors.py:673-704`, `recursion_library.py:285-365`

Same renaming, but the first `ignition_steps` levels are each **grounded tables** and the runtime loops over two of
them. `ignition = len(cover) + 3`, bumped by one if its parity equals the depth's (`680-682`); override with
`ignition:`. With `inset = 2` and `g = ignition_steps`:

```
P_ifr{i} := P_ROne(A_RZero: A_ifr{i-1}, …)            for i in 0..g-1   (level 0 reads nil)
@Ground(P_ifr{i});                                     for i ≠ g-2
@Ground(P_ifr{g-2}, P_ifr{g-4});                       # level g-2 writes into the table of level g-4
P := P_ifr{g-1}();
@Iteration(<min(cover)>, predicates: [P_ifr{g-3} for all P] + [P_ifr{g-2} for all P],
           repetitions: (N + 1 - g) // 2 + 1 [, stop_signal: "/tmp/logical_stop_<time>_<Stop>.json"]);
```

So two tables ping-pong: level g-3 reads table(g-4) and writes table(g-3); level g-2 reads table(g-3) and writes
table(g-4). One repetition = two rule applications. **[V]** plan for `@Recursive(Even, 6, mode: "iterative")`:

```
- Even_ifr2 | requires ['Odd_ifr1'] | CREATE OR REPLACE TABLE logica_home.Even_ifr2 AS …
- Even_ifr3 | requires ['Odd_ifr2'] | CREATE OR REPLACE TABLE logica_home.Even_ifr1 AS …
- Odd_ifr3  | requires ['Even_ifr2'] | CREATE OR REPLACE TABLE logica_home.Odd_ifr1 AS …
iterations: "Even": {predicates: [Even_ifr2, Odd_ifr2, Even_ifr3, Odd_ifr3], repetitions: 2, mode: null}
```

(e) Stop condition in this mode, `integration_tests/duckdb_stop_test.l`
(`@Recursive(N, ∞, mode: "iterative", stop: S); N() = 0 :- ~N(); N() = N() + 1; S("yes") :- N() > 10;`) **[V compile]**:

```sql
CREATE OR REPLACE TABLE logica_home.S_ifr2 AS SELECT
  E'yes' AS col0
FROM
  logica_home.N_ifr1 AS N_ifr1
WHERE
  (N_ifr1.logica_value > 10);COPY logica_home.S_ifr2 TO '/tmp/logical_stop_17971706433604095_S.json';
```

```
iterations: "N": {predicates: [N_ifr2, S_ifr2, N_ifr3, S_ifr3], repetitions: 499999999,
                  stop_signal: "/tmp/logical_stop_17971706433604095_S.json"}
```

The stop predicate must be inside the recursive component (else `FunctorError`, `functors.py:683-696`);
`satellites:` is how a user pulls extra predicates in.

### 3.5 Diamond (DuckDB default) — `functors.py:502-585`, `recursion_library.py:103-282`

Renaming as in 3.3 (`P` → `P_ROne`, refs → `C_RZero`). Any user `@Ground` on a cover member is **removed**
(`551-556`). Generated library for cover order `[A, B, C]`:

```
@Ground(A_portal);
@Ground(A_diamond, A_portal);                       # A_diamond writes into A_portal's table
A_portal(<f>: TypeRepr("A", "<f>"), …) :- 1 = 0;    # typed, empty seed
A_diamond := A_ROne(A_RZero: A_portal, B_RZero: B_portal, C_RZero: C_portal);
A := A_ROne(A_RZero: A_diamond, B_RZero: B_diamond, C_RZero: C_diamond);
B := B_ROne(A_RZero: A,         B_RZero: B_diamond, C_RZero: C_diamond);   # earlier member → fresh value
…
@Iteration(A_diamond_iter, predicates: [A_diamond, B_diamond, C_diamond],
           repetitions: N, mode: "diamond" [, stop_signal: "…"] [, stop_cadence: k]);
```

- Order (`DiamondOrder`, `103-126`): main first, then the stop predicate, then greedily the member with the largest
  fraction of in-cover dependencies already placed, ties by name.
- `TypeRepr("A","f")` is replaced after type inference by a literal of the inferred type
  (`0`, `E'a'`, `true`, `CAST('2000-01-01' AS TIMESTAMP)`, `[…]`, `{…}`; `expr_translate.py:308-333`), so the seed
  table has usable column types.
- Depth `∞` without a user stop adds fixpoint detection (`198-200`, `258-267`):
  ```
  @Ground(A_before);  @Ground(A_fixpoint, copy_to_file: "<file>");
  A_before(..r) :- A_portal(..r);
  A_fixpoint() :- Array{ r -> r :- A_before(..r)} == Array{ r -> r :- A_diamond(..r)};
  ```
  and the iteration list becomes `[A_before, <diamonds…>, A_fixpoint]`. Only the **main** predicate is compared.

What this becomes in SQL, default TC **[V]** (`progs/tc.l`, full text `out/tc.TC.sql`; the program ran correctly):

```sql
-- action TC_portal (runs once, requires nothing)
CREATE OR REPLACE TABLE logica_home.TC_portal AS SELECT
  0 AS col0,
  0 AS col1
FROM
  (SELECT 'singleton' as s) as unused_singleton
WHERE
  (1 = 0);

-- action TC_diamond (requires TC_portal; repeated 32 times by the runtime)
CREATE OR REPLACE TABLE logica_home.TC_portal AS WITH t_1_Edge AS (…),
t_3_TC_MultBodyAggAux_f1 AS (SELECT * FROM (
    SELECT t_4_Edge.col0 AS col0, t_4_Edge.col1 AS col1 FROM t_1_Edge AS t_4_Edge
   UNION ALL
    SELECT TC_portal.col0 AS col0, t_5_Edge.col1 AS col1
    FROM logica_home.TC_portal AS TC_portal, t_1_Edge AS t_5_Edge
    WHERE (t_5_Edge.col0 = TC_portal.col1)
) AS UNUSED_TABLE_NAME  )
SELECT TC_MultBodyAggAux_f1.col0 AS col0, TC_MultBodyAggAux_f1.col1 AS col1
FROM t_3_TC_MultBodyAggAux_f1 AS TC_MultBodyAggAux_f1
GROUP BY TC_MultBodyAggAux_f1.col0, TC_MultBodyAggAux_f1.col1;

-- action TC (final, requires TC_diamond): one more application, as a plain query
WITH t_1_Edge AS (…),
t_0_TC_MultBodyAggAux_f2 AS (… FROM logica_home.TC_portal AS TC_diamond, t_1_Edge AS t_2_Edge …)
SELECT … GROUP BY …;
```

Plan handed to the runtime **[V]** (`logica.py compile`, `out/tc.TC.plan.json`):

```
- TC_portal  | intermediate | requires []            | CREATE OR REPLACE TABLE logica_home.TC_portal AS SELECT …
- TC_diamond | intermediate | requires ['TC_portal'] | CREATE OR REPLACE TABLE logica_home.TC_portal AS WITH …
- TC         | final        | requires ['TC_diamond']| WITH …
iterations: "TC_diamond_iter": {predicates: [TC_diamond], repetitions: 32, stop_signal: null, mode: "diamond"}
```

This is **naive evaluation** (whole relation recomputed each round: `P := T(P)`), Gauss–Seidel across members
(a later member in the same round reads the table an earlier member just replaced), with a fixed round count unless a
stop is given. There is no semi-naive/delta evaluation anywhere in the compiler.

(b)/(d) `D(x,z) Min= D(x,y)+D(y,z)` default mode **[V]**: same three actions; the step body reads
`logica_home.D_portal AS D_portal, logica_home.D_portal AS t_5_D_portal` and aggregates with `MIN(...) … GROUP BY`.

(c) Mutual recursion default mode **[V]**: two portals, two diamonds, order `[Even_diamond, Odd_diamond]`:

```sql
CREATE OR REPLACE TABLE logica_home.Odd_portal AS SELECT
  ((Even_portal.col0) + (1)) AS col0
FROM logica_home.Even_portal AS Even_portal
WHERE (Even_portal.col0 < 6);
CREATE OR REPLACE TABLE logica_home.Even_portal AS SELECT * FROM (
    SELECT ((Odd_portal.col0) + (1)) AS col0 FROM logica_home.Odd_portal AS Odd_portal WHERE (Odd_portal.col0 < 6)
   UNION ALL
    SELECT 0 AS col0
) AS UNUSED_TABLE_NAME  ;
```

(e) Fixpoint (`@Recursive(TC, -1)`) **[V]**:

```sql
CREATE OR REPLACE TABLE logica_home.TC_before AS SELECT
  TC_portal.*
FROM
  logica_home.TC_portal AS TC_portal;

CREATE OR REPLACE TABLE logica_home.TC_fixpoint AS SELECT
  E'yes' AS atom
FROM
  (SELECT 'singleton' as s) as unused_singleton
WHERE
  ((SELECT
    ARRAY_AGG((CASE WHEN x_7.unnested_pod = 0 THEN {arg: TC_before, value: TC_before} ELSE NULL END).value order by (CASE WHEN x_7.unnested_pod = 0 THEN {arg: TC_before, value: TC_before} ELSE NULL END).arg) AS logica_value
  FROM
    logica_home.TC_before AS TC_before, (select unnest([0]::double[]) as unnested_pod) as x_7) = (SELECT
    ARRAY_AGG(… TC_diamond …) AS logica_value
  FROM
    logica_home.TC_portal AS TC_diamond, (select unnest([0]::double[]) as unnested_pod) as x_23));COPY logica_home.TC_fixpoint TO '/tmp/logical_stop_17971705746743429_TC_fixpoint.json';
```

```
iterations: "TC_diamond_iter": {predicates: [TC_before, TC_diamond, TC_fixpoint], repetitions: 1000000000,
                                stop_signal: "/tmp/logical_stop_…_TC_fixpoint.json", mode: "diamond"}
```

A user stop (`integration_tests/duckdb_diamond_tc_test.l`, `@Recursive(TC, 1000, stop: Stop)`) gives
`predicates: [TC_diamond, Stop_diamond, PrevTC_diamond]` and
`…;COPY logica_home.Stop_portal TO '/tmp/logical_stop_<ts>_Stop.json';` **[V compile]**.

### 3.6 `CompleteFunctorIslands` and the "stable name format" (`compiler/neural_logica.py`)

Although it lives in `neural_logica.py`, this pass is on the plain SQL path (`universe.py:647`). Problem it solves: a
functor copy `Second := Closure(R: S)` of a diamond-recursive predicate clones the rules it can see
(`Closure_diamond_f3`, `Closure_MultBodyAggAux_f1_f3`, …) but not the `@Iteration` (its subject heads no rule) and
not the portal (a functor argument-independent predicate). `CompleteFunctorIslands` (`959-1128`) repairs this
**purely from names**:

1. map each diamond/neural/socratic `@Iteration` member to its rule (`979-993`);
2. find heads of shape `<base>_diamond<family>` with `family = (_fN)+` via `PHASE_PATTERN` (`274-275`, `995-1006`);
3. per family: clone non-diamond members (`X_before`, `X_fixpoint`) if the functor did not (`1021-1030`); rename
   portal/member reads in every rule whose head ends with the family suffix (`1034-1037`); clone or retarget the
   `@Ground` rules, appending the family to the stop file name (`1043-1062`); clone auxiliaries that read island
   state but did not depend on the functor arguments (`1068-1111`); clone each portal's seed rule and add
   `@Ground(X_portal<family>)` (`1112-1119`); clone the `@Iteration` as `<name><family>` (`1121-1127`).

The names `_portal`, `_diamond`, `_init`, `_before`, `_fixpoint` (`MACHINERY_SUFFIXES`, `256-257`), `_ROne`,
`_RZero`, `_MultBodyAggAux` (`AUX_MARKER`, `129`), and the functor suffix `_fN` are parsed back by `OriginPredicate`
(`260-271`) and `ParsePhase` (`278-290`, docstring: "a stable output format of the last two transformations"). They
are therefore a contract between passes, and a user predicate named e.g. `Foo_portal` would be misread **[U]**.

**[V]** `progs/dfunctor.l` plan: two independent islands
(`Closure_portal/_before/_diamond/_fixpoint` and `…_f3`) and two iterations
(`Closure_diamond_iter`, `Closure_diamond_iter_f3`).

**Defect [V].** The cloned stop file is named `…_Closure_fixpoint.json_f3` (`neural_logica.py:1050-1051`). DuckDB
picks the COPY format from the extension: `.json` writes an empty file for an empty table, but `.json_f3` falls back
to CSV *with a header line*, so the file is never empty and the copy's loop stops at once. Measured with a 10-node
chain (`progs/dfunctor5.l`, stop files redirected into the scratchpad by `run_patched.py`): original closure = 45
pairs, functor copy = 24 pairs (should be 45). `integration_tests/diamond_functor_test.py` passes only because its
chains are short enough for two rounds plus the final pass.

**Defect [V].** `@Ground(TC)` on a diamond-recursive `TC` (`progs/tc_ground.l`): the plan has no `TC` table; `TC` is a
CTE inside the consumer. The comment at `functors.py:553-555` says the diamond re-creates the ground; it does not.

### 3.7 What is left to the runtime

Compiler output consumed by `concertina_lib.BuildConcertina` (`566-633`): `preambles`, `config` = list of actions
`{name, type: data|intermediate|final, requires, action: {predicate, launcher, engine, sql}}`, `iterations`,
`final_predicates`. `logica.py compile` serialises exactly this to JSON (`tools/run_in_terminal.py:181-217`).

Driver behaviour the port must reproduce if results are to match the golden files:

- `SortActions` (`concertina_lib.py:86-143`): topological order, an iteration's members kept contiguous in the
  `@Iteration` list order, ties broken by name.
- Loop (`256-292`): run the head action; if it belongs to an iteration, increment its count; if count ≥ repetitions it
  is complete; else if the stop signal fires it is complete; else re-insert it after the contiguous block of the same
  iteration → round robin.
- Stop signal (`238-254`): checked only when `count % stop_cadence == 0`; fires if the file exists and is non-empty;
  once fired it stays fired for the whole iteration. Because each member is checked *after its own run*, members
  queued behind the stop predicate run once more, and the final pass adds another application **[R: traced from the
  source, not stepped through]**. The golden for `duckdb_stop_test` is `N() = 14` for the stop condition
  `N() > 10`, so an overshoot is observable in the expected results.
- In diamond mode all members form one "half"; otherwise the list is split into upper/lower halves for dependency
  purposes (`170-198`).
- Stop files are POSIX paths `/tmp/logical_stop_<time.time()>_<pred>.json` (`recursion_library.py:203-206`,
  `322-326`). On Windows this resolves to the current drive root. A port should read the stop table directly.

Contained in one SQL statement: non-recursive programs without `@Ground`, and vertical/horizontal unrolling.
Everything else is multi-statement and needs the driver.

---

## 4. DuckDB dialect surface

Dialect class: `compiler/dialects.py:462-520`; base class `44-55` (`MaybeCascadingDeletionWord` → `''`,
`PredicateLiteral` → `'predicate_name:<P>'`, `IsPostgreSQLish`). Engine-specific branches on `dialect.Name()` are
also scattered through `expr_translate.py` (`253, 277, 285, 312, 360, 390, 399, 409, 411, 418, 574, 706, 715, 734`)
and `universe.py` (`195, 287, 1409`).

### 4.1 Statement and clause level

| Construct | Emitted form | Source | Status |
|---|---|---|---|
| Rule | `SELECT\n  <expr> AS <col>,…\nFROM\n  <items>\nWHERE\n  <c1> AND\n  <c2>\nGROUP BY <exprs>` | `rule_translate.py:494-585` | V |
| Column names | named field as is; positional `colN`; functional value `logica_value`; nullary head `E'yes' AS atom` | `rule_translate.py:60-64`, `81-82` | V |
| Joins | comma-separated FROM + WHERE equalities only. No `JOIN`/`LEFT JOIN` anywhere | `rule_translate.py:551` | V |
| Body-less rule | no FROM; if only constraints: `FROM (SELECT 'singleton' as s) as unused_singleton` | `rule_translate.py:519-550` | V |
| Several rules | `SELECT * FROM (\n r1 UNION ALL\n r2 \n) AS UNUSED_TABLE_NAME <order> <limit>` | `universe.py:923-926` | V |
| `distinct` | `GROUP BY <select expression text>` (DuckDB groups by expression, `GroupBySpecBy() == 'expr'`). No `SELECT DISTINCT` | `rule_translate.py:565-579`, `dialects.py:516-517` | V |
| GROUP BY on literals | string literal → `(<sql> || '')`, number literal → `<sql> + 0` | `expr_translate.py:532-544` | R |
| Aggregation | plain aggregate calls in SELECT; aggregate-ness is known only from the head (`HeadToSelect`) | `rule_translate.py:67-84` | V |
| `@OrderBy` / `@Limit` | ` ORDER BY a desc, b` / ` LIMIT n`, appended to the predicate's SQL, including inside a CTE | `universe.py:446-466`, `896-897` | V |
| CTE | `WITH t_1_Edge AS (…),\nt_0_X AS (…)\nSELECT …`; non-recursive `WITH` only (no `WITH RECURSIVE`) | `universe.py:1331-1344` | V |
| Grounding | `CREATE OR REPLACE TABLE <ds>.<P> AS <sql>;` (`CREATE TABLE` if `overwrite: false`), optional `COPY <t> TO '<file>';`, comment `-- Interacting with table <t>` | `universe.py:1389`, `1409-1426` | V |
| Attach | `DETACH DATABASE IF EXISTS a;` `ATTACH DATABASE 'p' AS a[ (TYPE SQLITE)];` | `universe.py:283-292` | V |
| Types | `drop type if exists T cascade; create type T as struct(f double, g text[], h T2);` | `infer.py:802-828` | V |
| Sequence | `create sequence if not exists eternal_logical_sequence;` / `nextval('eternal_logical_sequence')` | `universe.py:209-210`, `duckdb_library.py:80-83` | V |
| Settings/extensions | `set threads to N;`, `LOAD '<file>.duckdb_extension';` | `universe.py:211-221` | V |
| Unnest (`x in L`) | FROM item `(select unnest(<L>) as unnested_pod) as x_N`, value `x_N.unnested_pod`; may reference earlier FROM items (implicit lateral) | `dialects.py:472`, `510-511` | V |
| Aggregating expression (`combine`) | correlated scalar subquery `(SELECT <agg>(…) AS logica_value FROM … WHERE …)` | `expr_translate.py:728-746` | V |
| Scope pin for aggregates | every combine gets an extra `(select unnest([0]::double[]) as unnested_pod) as x_N` and its aggregate argument is wrapped as `(CASE WHEN x_N.unnested_pod = 0 THEN <arg> ELSE NULL END)` | `dialects.py:342-409`, `478` | V |
| Negation `~P(...)` | `((SELECT MIN((CASE WHEN x.unnested_pod = 0 THEN 1 ELSE NULL END)) AS logica_value FROM … WHERE <correlation>) IS NULL)`. No `EXISTS`/`NOT EXISTS` | `parse.py:1111-1153` | V |
| Empty relation `nil` | `/* nil */ SELECT NULL FROM (SELECT 42 AS MONAD) AS NIRVANA WHERE MONAD = 0` (appears inside combines) | `universe.py:1314` | V |
| External table | name emitted verbatim; `` `x` `` stays back-quoted (**rejected by DuckDB [V]**); `` `(select …)` `` has its parentheses stripped, giving `FROM select 1 as a AS select1asa` (**invalid [V]**) | `universe.py:1473-1498` | V |
| `..r` (whole row) | `T.*` in SELECT; row as value is the table alias itself (`ARRAY_AGG(TC_portal order by TC_portal)`) | `rule_translate.py:509-514`, `230-242` | V |
| `..rest` with exclusions | `(SELECT AS STRUCT T.* EXCEPT (a))` — BigQuery only; type error on DuckDB | `rule_translate.py:173-184` | V |
| Window functions | only via built-ins `CumulativeSum/Max/Min`, `WindowSum/Max/Min`: `SUM(x) OVER (PARTITION BY … ORDER BY … ROWS BETWEEN … AND CURRENT ROW)` | `expr_translate.py:104-123`, `470-493` | V (syntax) |
| UDF | `CREATE TEMP FUNCTION F(x ANY TYPE) AS (…)` — invalid on DuckDB | `universe.py:1055-1058` | V |

### 4.2 Values and literals

| Logica | DuckDB SQL | Source |
|---|---|---|
| number | text as written (`1`, `2.0`) | `expr_translate.py:249-250` |
| string | `E'…'` with `\` → `\\`, `'` → `''`, tab → `\t`, newline → `\n` | `252-259` |
| `true`/`false`/`null` | as written | `296-300` |
| list `[a, b]` | `[a, b]::<elem>[]` — element type from inference is mandatory (`double`, `text`, `bool`, `timestamp`, `logicarecordN`, nested `[]`) | `270-294`, `infer.py:775-791` |
| record `{a: x, b: y}` | `{a: x, b: y}` (struct literal, keys unquoted; a quoted key `{"Q": …}` passes through) | `418-423` |
| predicate literal | `'predicate_name:P'` | `dialects.py:51-52` |
| `TypeRepr(P, f)` | sample literal of the inferred type | `308-333` |

`Num` is always `double` on DuckDB (`infer.py:779-780`) — list literals of integers are `::double[]`, record types use
`double`; plain numeric columns keep whatever DuckDB infers.

### 4.3 Functions: dialect overrides (`dialects.py:468-492`)

Verified against DuckDB 1.5.2 unless marked.

| Logica | SQL template | OK on DuckDB? |
|---|---|---|
| `Element(l, i)` / `l[i]` | `array_extract({0},  CAST({1}+1 AS BIGINT))` | yes |
| `Range(n)` | `Range({0})` | yes |
| `ValueOfUnnested` (internal) | `{0}.unnested_pod` | yes |
| `Size` | `LEN({0})` | yes |
| `Join` | `ARRAY_TO_STRING({0}, {1})` | yes |
| `Count` | `COUNT(DISTINCT {0})` | yes |
| `StringAgg` | `GROUP_CONCAT(%s)` | yes |
| `Sort` | `SortList({0})` | **no** (SQLite UDF name) |
| `MagicalEntangle` (internal) | `(CASE WHEN {1} = 0 THEN {0} ELSE NULL END)` | yes |
| `Format` | `Printf(%s)` | yes |
| `Least` / `Greatest` | `LEAST(%s)` / `GREATEST(%s)` | yes |
| `ToString` | `CAST(%s AS TEXT)` | yes |
| `ToFloat64` | `CAST(%s AS DOUBLE)` | yes |
| `DateAddDay` | `DATE({0}, {1} || ' days')` | **no** |
| `DateDiffDay` | `CAST(JULIANDAY({0}) - JULIANDAY({1}) AS INT64)` | **no** |
| `CurrentTimestamp` | `GET_CURRENT_TIMESTAMP()` | U (Python client needed `pytz`) |
| `TimeAdd` | `{0} + to_microseconds(cast(1000000 * {1} as int64))` | yes |
| `Rand` | `RANDOM(%s)` | yes |
| `Log` | `LN(%s)` | yes |
| `Set` | `ARRAY_AGG(DISTINCT {0} ORDER BY {0})` | yes |
| `Agg++` (`++=`) | `LIST_REDUCE(LIST(%s), (a, b) -> a || b)` (lambda) | yes, lists and strings |

Inherited from the BigQuery base table (`expr_translate.py:35-78`) and still in effect for DuckDB:

| Logica | SQL | OK? |
|---|---|---|
| `ToInt64` / `ToUInt64` | `CAST(%s AS INT64)` / `CAST(%s AS UINT64)` | yes |
| `1=` (any value) | `MIN(%s)` | yes |
| `Agg+` (`+=`) | `SUM(%s)` | yes |
| `List` | `ARRAY_AGG(%s)` | yes |
| `ExactCount` | `COUNT(DISTINCT %s)` | yes |
| `!x` / unary `-x` | `NOT %s` / `- %s` | yes |
| `IsNull` | `(%s IS NULL)` | yes |
| `Like` | `({0} LIKE {1})` | yes |
| `Concat` | `ARRAY_CONCAT({0}, {1})` | yes |
| `Constraint`, `Container`, `Aggr` | `%s` | — |
| `Median` | `APPROX_QUANTILES(%s, 2)[OFFSET(1)]` | **no** |
| `SomeValue` | `ARRAY_AGG(%s IGNORE NULLS LIMIT 1)[OFFSET(0)]` | **no** |
| `RangeOf` | `GENERATE_ARRAY(0, ARRAY_LENGTH(%s) - 1)` | **no** |
| `Unique` | `ARRAY(SELECT DISTINCT x FROM UNNEST(%s) as x ORDER BY x)` | parses, but returns structs `{'unnest': 1}` — wrong |
| `TimestampAddDays` | `TIMESTAMP_ADD(…)` | **no** |
| `Cast(x, "T")` / `TryCast` | `CAST(x AS T)` / `TRY_CAST(x AS T)`; with a record/type second arg: `(x::<type_name>)` | yes |
| `SqlExpr("tpl {a}", {a: e})` | `tpl.format(**args)` passthrough | yes |

Plus **269 "bulk" functions** from `common/data/processed_functions.py` (BigQuery StandardSQL catalogue):
`CamelCase` name → `SNAKE_UPPER(%s)` with arity range (`expr_translate.py:180-206`). Many work on DuckDB by
coincidence (`Abs, Coalesce, Sum, Avg, Max, Min, Length, Substr, Upper, Split, Replace, RegexpExtract,
RegexpReplace, StartsWith, If, Ifnull, Nullif, Mod, Md5, Round, Floor, AnyValue, ArrayLength, Countif,
ApproxCountDistinct, JsonExtract, DateTrunc, Error` — all **[V]**), many do not (`Div, SafeDivide, FarmFingerprint,
ToJsonString, JsonExtractScalar, LogicalOr, RegexpContains` — all **[V]** fail; the `St*`, `Net*`, `Keys*`, `Hll*`
families **[U]**). Arity is validated against the BigQuery numbers.

### 4.4 `duckdb_library.py` (Logica source prepended to every program, `compiler/dialect_libraries/duckdb_library.py:17-145`)

| Predicate | Relies on |
|---|---|
| `->(left:, right:)` | struct `{arg: left, value: right}` |
| `` `=`(left:, right:) ``, `Arrow`, `Num`, `Str` | pure Logica |
| `ArgMin` / `ArgMax` | `argmin({a}, {v})` / `argmax({a}, {v})` |
| `ArgMaxK` / `ArgMinK` | `(array_agg({arg} order by {value} [desc]))[1:{lim}]` (ordered aggregate + list slice) |
| `Array` | `ARRAY_AGG({value} order by {arg})` |
| `RecordAsJson` | `ROW_TO_JSON({r})` **[V]** |
| `Fingerprint`, `NaturalHash` | `hash(cast({x} as string)) // cast(2 as ubigint)` then `CAST(… AS INT64)` |
| `UniformHash`, `NormalHash` | arithmetic over `NaturalHash`, `Sqrt`, `Log`, `Cos` |
| `ReadFile` | `(select struct_pack(size := any_value(size), content := any_value(content), filename := any_value(filename)) from read_text({filename}))` |
| `Chr`, `Ord` | `Chr(cast({x} as integer))`, `Ord({x})` |
| `Epoch`, `TimeDiffSeconds`, `ToTime` | `epoch_ns({a})`, timestamp subtraction, `cast({a} as timestamp)` |
| `UniqueNumber`, `UnsafeToUseUniqueNumber` | `nextval('eternal_logical_sequence')` |
| `MergeList` | `flatten(array_agg({e}))` |
| `ProverChoice` | `NaturalHash`, `UniqueNumber`, `%`, `Size`, `Element` |
| `PrintToConsole` | a UDF `PrintToConsole` that is registered only for SQLite **[R]** |
| `Clingo`, `CompileClingo`, `RunClingo*`, `ExtractClingoCall`, `RenderClingo*`, `ClingoFact`, `QuoteIt`, `JoinOrEmpty`, `ISum` | Python UDFs registered on the connection (`common/duckdb_logica.py:66-219`) |

JSON: there are no JSON functions in the DuckDB dialect apart from `ROW_TO_JSON`. `duckdb_json_test` parses JSON by
casting a `VARCHAR` to a named struct type: `(Data.logica_value::logicarecord726459406).a` **[V]**.

### 4.5 Constructs a standard-SQL engine would reject

`{k: v}` struct literals and `x.field` on them; `[..]::t[]` list literals; `E'…'` strings; `unnest` in a SELECT list
and the implicit lateral reference to earlier FROM items; `array_extract`, list slicing `[1:k]`, `list_contains`,
`LIST_REDUCE` with a lambda, `flatten`; `argmin/argmax`; ordered and `DISTINCT … ORDER BY` aggregates; `hash`,
`//`, `ubigint`; `GROUP BY <expression>` relied on to match SELECT text; using a table alias as a row value;
`CREATE OR REPLACE TABLE`; `COPY … TO`; `create type … as struct`; `ATTACH`/`DETACH`; `nextval('…')`; `read_text`;
`TRY_CAST`; `::` casts.

---

## 5. Expression translation

`QL.ConvertToSql` (`compiler/expr_translate.py:555-760`) is a string-returning recursive walk. Dispatch order:
`variable` → `literal` → `call` (analytic, `SqlExpr`, `TypeRepr`, `Cast/TryCast`, `FlagValue`, built-in functions,
custom UDFs, infix operators) → `subscript` → `record` → `combine` → `implication`.

Effective DuckDB operator table (base `79-98` + `dialects.py:497-502`). Every infix result is wrapped in one more
pair of parentheses (`678-679`).

| Logica | SQL (as emitted) | Verified example |
|---|---|---|
| `a == b` | `(a = b)` | `(T.a = 1)` |
| `a != b`, `<`, `<=`, `>`, `>=` | `(a != b)` etc. | `(x_4.unnested_pod > 1)` |
| `a + b`, `-`, `*` | `((a) + (b))` | `((T.a) * (2))` |
| `a / b` | `((a) / (b))` — DuckDB `/` is always floating division (`7/2 = 3.5` **[V]**); Logica has no integer division | `((T.a) / (2))` |
| `a % b` | `((a) % (b))` | `((T.a) % (2))` |
| `a ^ b` | `(POW(a, b))` | `(POW(T.a, 2))` |
| `a ++ b` | `((a) || (b))` — strings and lists | `((T.b) || (E'!'))`, `((T.l) || ([9]::double[]))` |
| `a && b`, `a || b` | `(a AND b)`, `(a OR b)` | `(((T.a > 0) AND (T.a < 5)) OR (T.b = E'y'))` |
| `!a` | `NOT a` | `NOT (T.a > 1)` |
| `-a` | `- a` | `- T.a` |
| `a in L` (expression) | `(list_contains(L, a))` | `(list_contains([1, 2]::double[], T.a))` |
| `a in L` (body proposition) | unnest FROM item (§4.1) | |
| `a is null`, `a is not null` | `(a IS null)`, `(a IS NOT null)` | |
| `a -> b` | library record: `{arg: a, value: b}` | `{arg: T.a, value: T.b}` |
| `{a: x}` | `{a: x}` | `{a: T.a, bb: T.b}` |
| `r.f` | `r.f`; positional `r.colN`; if `r` is a record literal the field expression is returned directly (`688-692`); if `r` is an `if` whose branches are all record literals the subscript is pushed into the branches (`SubIfStruct`, `495-530`); otherwise plain `<sql>.f` (an `if` with a non-literal branch would give `CASE … END.f` **[U]**) | `T.r.p` |
| `l[i]` | `array_extract(l,  CAST(i+1 AS BIGINT))` — **0-based in Logica, +1 for DuckDB**; the index is not parenthesised but every infix result already is | `array_extract(T.l,  CAST(T.a+1 AS BIGINT))` |
| `if c then x else if d then y else z` | `CASE WHEN c THEN x WHEN d THEN y ELSE z END` (no parentheses) | verified |
| `ToString(x)` / `ToInt64(x)` / `ToFloat64(x)` | `CAST(x AS TEXT)` / `CAST(x AS INT64)` / `CAST(x AS DOUBLE)` | verified |
| `Size(l)`, `Coalesce(a, b)` | `LEN(l)`, `COALESCE(a, b)` | verified |
| `SqlExpr("lower({x})", {x: b})` | `lower(T.b)` | verified |
| `F(x)` user function | inlined by injection: `G(x) = F(F(x))`, `F(x) = x * 2 + 1` → `((((((((Sub.a) * (2))) + (1))) * (2))) + (1))` | verified |
| aggregates in a head: `+=`, `Count=`, `List=`, `Max=`, `ArgMax=`, `Array=` | `SUM(x)`, `COUNT(DISTINCT x)`, `ARRAY_AGG(x)`, `MAX(x)`, `argmax(a, v)`, `ARRAY_AGG(v order by a)` | `out` of `progs/exprs.l` E7 |
| `Sum{x :- x in l}` | `(SELECT SUM((CASE WHEN x_6.unnested_pod = 0 THEN x_5.unnested_pod ELSE NULL END)) AS logica_value FROM (select unnest(T.l) as unnested_pod) as x_5, (select unnest([0]::double[]) as unnested_pod) as x_6)` | verified |

Function-template mechanics (`230-242`): a template containing `%s` is filled with `', '.join(args)`; otherwise
`str.format(*args)` / `format(**{left,right})`. `-` is the only operator with two arities (`649-650`).
Null handling: there is no implicit null logic; the compiler emits `IS NULL`/`COALESCE` only where the program (or
the negation encoding) asks.

---

## 6. Determinism and naming

Names come from one `NamesAllocator` (`rule_translate.py:130-170`) per compilation:

- **Variables**: `x_<n>`, one global counter, the hint is ignored (`142-145`). The counter advances for every
  predicate argument, every inlined call, every head variable, every unnest, every combine variable, and every
  combine decoration — also for rules that are compiled and then discarded. That is why printed aliases jump
  (`x_23`, `x_42`, `x_84`). Users may not name variables `x_…` (`parse.py:527-530`).
- **Table aliases / CTE names**: `AllocateTable(hint)` returns the sanitised predicate name itself if it is free
  and does not start with a digit, else `t_<n>_<name>` (`147-166`). Since body aliases are allocated before the
  CTE that implements the predicate, the first reference is `Edge` and the CTE is `t_1_Edge`.
- **Functor copies**: `<name>_f<creation_count>` (`functors.py:396`, `427-428`); `MakeAll` processes instructions in
  `sorted` order (`311`), cached by call key (`379-386`).
- **Recursion artefacts**: `_recursive`, `_recursive_head`, `_r<i>`, `_ROne`, `_RZero`, `_fr<i>`, `_ifr<i>`,
  `_diamond`, `_portal`, `_before`, `_fixpoint`, `<main>_diamond_iter`; constants `LogicaCompilerConstant<n>`.
- **Record types**: md5-based (§2).
- **Combine variables**: `v # disambiguated with x_N` (never printed; stripped in error messages).

Is output deterministic? Measured by compiling 8 programs under `PYTHONHASHSEED=0..5` and hashing the SQL **[V]**:

- 7 of 8 were byte-identical across seeds (with numpy installed).
- `duckdb_diamond_stop_order_test.l` produced **two different texts** (3 seeds each): the *order of statements*
  differs. Cause: `PerformIterationClosure` iterates `set(iteration['predicates'])` (`universe.py:1100-1102`).
  The plan is semantically the same (the runtime sorts), but `print` text is not stable.
- Every program with a stop condition embeds `str(time.time())` in a file name
  (`recursion_library.py:205-206`, `324-326`) → **never byte-reproducible**.
- Without numpy, `args_of` is filled in `set` iteration order (`functors.py:120-121`), which changes the order of
  recursive components and of appended library rules **[U: not measured]**.
- `BuildConcertina` uses sets for edges, `requires` lists and preambles (`concertina_lib.py:570-572`, `602-604`,
  `632`): plan JSON field order varies; execution order does not.
- A multi-rule *top-level* predicate gets a fresh allocator per rule when no allocator is passed
  (`universe.py:1278`), so alias numbering restarts per disjunct **[R]**.

Global / mutable state:

| State | Where |
|---|---|
| AST mutated in place by type inference (`node['type']`) and during SQL printing (`v['variable']['dont_expand'] = True`) | `infer.py:743-763`; `rule_translate.py:510-511`, `543-545` |
| `LogicaProgram.execution` replaced on every `FormattedPredicateSql`; `typing_preamble` and `required_type_definitions` grow as more predicates are compiled | `universe.py:1070`, `1300-1302` |
| `QL.BULK_FUNCTIONS` class-level cache | `expr_translate.py:99-100`, `180-206` |
| `Functors.creation_count`, `cached_calls`, `constant_literal_function` | `functors.py:107-109` |
| `depth_map` (annotation dicts) mutated by `RecursiveAnalysis` and `InscribeOrbits` | `functors.py:819-824`; `universe.py:713-717` |
| Rules list mutated in place by unfolding (`rules[:] = new_rules`, renames) | `functors.py:478-488`, `543-563`, `610-627` |
| Parser global `TOO_MUCH`; C++ parser switch `LOGICA_PARSER` | `parse.py:129-131`, `1785-1790` |
| `Concertina.DISPLAY_COUNT`, `duckdb_logica.display_id_counter`; env `LOGICA_TERMINAL_ONELINE`, `LOGICA_TENSOR_DIAGNOSTICS`, `LOGICAPATH` | `concertina_lib.py:79-84`, `222`; `logica.py:97-106`, `218` |
| Translating the same expression twice yields different SQL (fresh aliases for its subqueries) — the reason SELECT text is reused for GROUP BY | `expr_translate.py:532-537`; `rule_translate.py:507`, `516` |

---

## 7. Porting hazards

**Dynamic Python**

- No `eval`/`exec` in the compiler. `ast.literal_eval` is used for single-quoted strings in the parser
  (`parse.py:568`).
- **Program text generated and re-parsed at compile time**: recursion libraries (`functors.py:491-499`, `573-585`,
  `629-636`), constant functions (`329-333`), `@Ground` clones (`neural_logica.py:1118-1119`), the dialect library
  on every `LogicaProgram()` (`universe.py:640-641`).
- **Annotation arguments via SQL-to-JSON round trip** (`universe.py:535-558`): a `QL` with `Thrower` objects standing
  in for the vocabulary and the subquery translator, output parsed with `json.loads`.
- **Duck typing as control flow**: `ArgsOf` returns a `set` when final and a *generator* when preliminary, and
  `BuildArgs` tests `isinstance(args_of_e, set)` (`functors.py:240-284`); sentinel strings `building_<p>` live in the
  same map as real data.
- **Marker strings in SQL**: `/* nil */` prefix tested with `startswith` (`universe.py:899`, `913`, `1314`, `1328`);
  `'(SELECT AS STRUCT'` prefix recognises an "except" variable (`rule_translate.py:173-184`); `'.' not in sql`
  decides whether a variable is a whole table (`expr_translate.py:552-553`); predicate names are parsed with a regex
  and `endswith` (§3.6).
- **String templating**: `%`-format vs `str.format` chosen by `'%s' in template` (`expr_translate.py:230-242`);
  `SqlExpr` and UDF application use `str.format(**args)`, so `{`/`}` in a user template are format fields (a DuckDB
  struct literal inside `SqlExpr` needs `{{ }}`); the whole pipeline concatenates and re-indents SQL strings
  (`Indent2`, `'\n'.join('  ' + l …)`).
- **Flags by textual replace on final SQL** (`universe.py:1178-1195`): substitutes inside literals and identifiers
  alike; any `${…}` in the source (comments are stripped earlier, strings are not) must be a declared flag.
- **Python recursion limit as a feature**: `RunInjections` aborts after `sys.getrecursionlimit()` rounds
  (`universe.py:1198-1204`); a `RuntimeError("maximum recursion…")` is turned into a user error (`1318-1324`). All
  tree walks are recursive; deep unrolling produces deep trees.
- **A latent bug that shapes behaviour**: `AssignToRecord` declares `global done` (`rule_translate.py:349`) while
  `done` is a local of the enclosing method, so record destructuring does not by itself trigger another elimination
  round. A "corrected" port can eliminate more variables than the reference and produce different SQL **[R]**.
- Dead code: `universe.py:1493-1494` after a `return`; `if True:`/`if … and False:` blocks (`1117`, `1163`, `377`).
- `HeritageAwareString` slicing dominates parse time (340k `__getitem__` calls for a 22-rule program).

**Hot spots** (cProfile, `prof.py`/`prof2.py` in the scratchpad) **[V]**

| Program | `LogicaProgram()` | `FormattedPredicateSql` | Notes |
|---|---|---|---|
| `psql_recursion_test.l` on DuckDB, diamond (22 user rules → 80) | 2.04 s | 0.19 s | 1.80 s of construction is `ParseFile` of the DuckDB library + recursion library |
| same, `@Recursive(Distance, 20, mode: null)` (→ 219 rules, 31 kB SQL) | 2.54 s | 1.17 s | 350k `deepcopy` calls (0.81 s cumulative); 408k type-inference `Walk` calls (0.62 s); `QL.__init__` ×311 = 0.32 s (deep-copies the 269-entry function table each time, `expr_translate.py:145-150`) |

Structural costs:

- `copy.deepcopy`: whole rule list in `Functors.__init__` (`functors.py:102`) — built twice per program
  (`universe.py:740`, `826`); `UnfoldRecursions` (`648`); `AllRulesOf` per `@Make` (`298`); `CollectAnnotations`
  (`377`); every rule on every `ExtractRuleStructure` (`rule_translate.py:856`); `DecorateCombineRule`
  (`dialects.py:347`); three whole-program copies in the parser rewrites.
- Full-program scans: `GetPredicateRules` is a linear scan per lookup (`universe.py:856-859`), called per table per
  injection round; `UpdateStructure` rebuilds `rules_of` and re-walks after every functor call
  (`functors.py:134-151`); `RemoveRulesProvenToBeNil` is a whole-program fixed point (`729-749`);
  `ReplaceVariableEverywhere` walks the whole structure per substitution (`rule_translate.py:292-306`), inside a
  fixed-point loop; `QL.ConvertToSql` finds a function by looping over the dict (`expr_translate.py:643-680`).
- Transitive closure of the dependency graph by dense matrix squaring (`functors.py:213-238`) instead of SCCs.
- A CTE's subtree is recompiled once per grounded parent just to re-register dependencies
  (`universe.py:1456-1462`); `@NoWith` predicates are recompiled at every reference; UDFs are compiled twice
  (`770`); the per-rule type inference re-runs after every injection (`1292-1302`).
- Unrolling depth N multiplies rule count by N before any SQL exists (80 → 219 rules for N = 20).

**Cleanly separable**

- `recursion_library.py`: pure functions (cover, deps, depth) → rule text. Replace text with AST construction.
- `dialects.py` DuckDB class + the DuckDB rows of §4/§5: pure tables.
- `Annotations`: pure once the JSON hack is replaced by a constant evaluator.
- `NamesAllocator`, `DecorateCombineRule`, `DisjunctiveNormalForm`, `MultiBodyAggregation`,
  `AggergationsAsExpressions`: self-contained.
- `RuleStructure` extraction/elimination: separable from SQL printing if `AsSql` stops calling back into
  `SubqueryTranslator` (today printing a rule triggers compilation of other predicates and mutates execution state).

**Tangled**: `LogicaProgram` ↔ `SubqueryTranslator` ↔ `RuleStructure.AsSql` ↔ `QL` (mutual recursion with shared
mutable `execution`); type inference interleaved with SQL generation; name-based contracts between unfolding,
functors and `CompleteFunctorIslands`.

---

## 8. Recommendation for the C# compiler

Use explicit passes over immutable records; make the plan (not a SQL script) the compiler's product.

| # | IR | Produced by | Replaces |
|---|---|---|---|
| 1 | **Syntax tree** (`record` types, source spans) | parser | dict AST + `HeritageAwareString` |
| 2 | **Core program**: rules with explicit node kinds `Atom`, `Unify`, `In`, `Not(body)`, `Aggregate(op, expr, body)`, `If`, `Call`, `Record`, `Subscript`; DNF and multi-body aggregation applied | desugaring passes (Stage A) | parser-embedded rewrites; keep negation and aggregation *explicit* here and lower them to the `IsNull(combine Min= 1)` / `MagicalEntangle` encoding only in the SQL backend |
| 3 | **Program model**: predicate table, typed annotation records, dependency graph with SCCs (Tarjan) | annotation pass + graph pass | `Annotations` dicts, `args_of` closure |
| 4 | **Stratified program**: non-recursive predicates + `RecursiveComponent { Members, Order, Depth, Stop, Mode }`; functors expanded by AST cloning with a substitution map | functor pass + recursion-strategy pass | text generation/re-parse; suffix-based name contracts (keep the same emitted names for compatibility, but carry origin/phase/family as fields) |
| 5 | **Typed rules** | type inference (separate pass, results in side tables keyed by node id) | in-place `node['type']` |
| 6 | **Conjunctive query** per rule (tables, unnests, constraints, select, group keys, correlated subqueries); injection and variable elimination as pure functions returning new values | rule lowering | `RuleStructure` |
| 7 | **Relational algebra DAG**: `Scan`, `Values`, `Unnest`, `Join` (equi-keys extracted), `Filter`, `Project`, `Aggregate`, `UnionAll`, `AntiJoin`/`ScalarSubquery`, `OrderLimit`, `Materialize` (ground), shared nodes for CTEs, and `Fixpoint(component, body, depth, stop)` | from 6 + the predicate-level decisions of `PredicateSql`/`TranslateTable` | nothing today — this is the new layer |
| 8 | **SQL AST** + printer | DuckDB backend from 7 | string concatenation |
| 9 | **Execution plan**: preamble, actions (name, SQL, requires, kind), iterations (members, repetitions, stop) | DuckDB backend | `Logica` execution object + `BuildConcertina` |

Where the RA IR sits in today's pipeline: after `RunInjections` + `ElliminateInternalVariables` +
`UnificationsToConstraints` + per-rule type inference (`universe.py:1288-1302`) and before `AsSql` (`1317`), with the
union-of-rules / CTE / ground decisions of `PredicateSql` and `TranslateTable` (`886-932`, `1480-1498`) expressed as
RA nodes instead of string wrapping. The recursion strategy (unroll vs. iterate vs. fixpoint) should be chosen *on*
the `Fixpoint` node by the backend: the DuckDB backend expands it to unrolled CTEs or to portal/diamond actions; a
DBSP backend maps it to a nested fixpoint circuit and can ignore depth.

Points to settle early:

1. **Golden-test strategy.** Byte-identical SQL requires replaying the exact sequence of `AllocateVar`/`AllocateTable`
   calls, including discarded recompilations, and is impossible for stop-condition programs (timestamp) and unstable
   for multi-member iterations. Compare **query results** against the reference (`integration_tests/*.txt`), and
   compare SQL only after alias canonicalisation.
2. **Driver semantics are part of the language as tested.** Results of stop-condition programs depend on
   Concertina's scheduling (§3.7). Decide whether Logicanet reproduces it or defines exact stop semantics and
   regenerates those goldens.
3. **Recursion semantics for DBSP.** The reference computes `Tⁿ(∅)` naively. For monotone programs with set
   semantics this equals the least fixpoint once n is large enough; for non-`distinct` (bag) predicates, non-monotone
   aggregates (`N() = N() + 1`), or negation inside the component, the result depends on n and on member order. The
   `Fixpoint` node should record which case applies so the incremental backend can refuse or bound it.
4. **Do not port** the file-based stop signal, the `/tmp` paths, UDF/TVF/BareAggregation emitters, the BigQuery
   bulk function table as-is (curate a DuckDB table from §4.3), back-quoted table names, or the two reference
   defects in §3.6.
5. Parse the dialect library once (or embed it pre-parsed); it dominates compile time in the reference.

## Appendix — files produced during this analysis

All under `<scratchpad>\analysis\`:
`run_logica.py` (driver), `run_patched.py` (run with stop files redirected), `show_plan.py`, `show_plan_sql.py`,
`prof.py`, `prof2.py`, `progs\*.l` (test programs), `out\*.sql`, `out\*.plan.json`.

Unrelated observation: `D:\repos\logica\.vscode\settings.json` appeared as an untracked file at 15:00 during the
session. It is an editor-written file (`chat.agentSkillsLocations`), not produced by this analysis.
