# 05 — Integrating Logicanet into DuckDB through Fabricator

Scope: how a C# Logica port ("Logicanet") can be exposed in DuckDB through the Fabricator extension
(`D:\repos\fabricator-extension`, branch `v2.0-cyanoptera`, version 0.2.20, DuckDB **v2.0.1**). Read-only
analysis of docs and code, plus empirical probes against `build\release-v2\duckdb.exe` (DuckDB v2.0.1,
Fabricator 0.2.20 statically linked, managed payload `build\release-v2\extension\fabricator\fabricator`), run
from the scratchpad with an in-memory database (probe scripts:
`<scratchpad>\fab-probe\p1.sql` … `p7.sql`).

Markers: **[measured]** = I ran it on release-v2 today; **[doc-measured]** = the repo's docs record a
measurement; **[read]** = read from code/docs, not run; **[unverified]** = my inference.

---

## 0. TL;DR

* A Fabricator plugin is a managed assembly with a public `IProvider` class, found by reflection in a plugin
  folder (or as a built-in `Fabricator.*.dll` in the managed directory) and loaded into the **bridge's own
  AssemblyLoadContext** on a **CoreCLR** runtime hosted through hostfxr (not NativeAOT). It references only
  `Fabricator.Abstractions` (+ Apache.Arrow 23.0.0, host-provided). It contributes global scalar / table /
  in-out / collector / lateral / aggregate functions, **SQL-generating table functions** (`ISqlTableFunction`,
  DuckDB `bind_replace`), and DuckDB macros (DDL text). Global functions register only during
  `Extension::Load()`.
* `bind_replace` is fully supported for plugins **today, with no C++ or ABI change**: C# returns SQL **text**,
  the C++ hook parses it, requires exactly one SELECT, and returns a `SubqueryRef` that DuckDB re-binds in the
  caller's context. The call disappears from the plan (**[measured]**: `EXPLAIN` shows a bare `Seq Scan` with
  `Filters: g = 3`, `Projections: id`). Args must be bind-time constants; the generator re-runs on every bind
  (EXPLAIN, CREATE VIEW, every use of a view, every EXECUTE); there is no generated-SQL cache.
* Host queries (`IHostQuery`) run on a **fresh or pinned connection of their own** on the same
  `DatabaseInstance` — never the caller's `ClientContext` — so they are safe during bind and execute
  (**[doc-measured]** 14 shapes, none deadlocked), but they read **committed** state only and their temp
  tables are **invisible** to the caller's statement. The one sanctioned bridge back is
  `IHostConnection.Publish(sql)` → `fabricator_scan('<token>')` in the generated SQL.
* **[measured]** A Logica-style semi-naive fixpoint (transitive closure of a 50-edge chain, 49 iterations,
  ~200 host statements) runs **inside `bind_replace`** on a pinned connection and is handed back via
  `publish()`: correct (1275 rows), ~0.5 s warm, vs 0.003 s for the equivalent native `WITH RECURSIVE`.
* Recommended order: (a) pure `bind_replace` for single-statement programs → (c)/(b) hybrid for programs that
  need iteration (prefer: generated SQL that calls a Logica-owned table function which runs the loop at
  **execute** time) → (d) persistence via host-executed `CREATE VIEW`/`CREATE MACRO`. Details in §5.
* Logicanet itself should be a dependency-free library (no Apache.Arrow, no Fabricator types), multi-targeted
  to include **net8.0** (the framework-dependent payload's floor) alongside net10.0, synchronous entry points,
  thread-safe, deterministic, and trim/AOT-clean for the future. A thin adapter assembly holds the
  `IProvider`.

---

## 1. Plugin model

### 1.1 Runtime, versions, APIs

* **DuckDB 2.0.1**: submodule pinned to the v2.0.1 tag (`.gitmodules`; `git -C duckdb describe` → `v2.0.1`),
  build sets `DUCKDB_VERSION=v2.0.1` (`CLAUDE.md:1093-1095`). A 1.5.x line exists for maintenance only
  (`CLAUDE.md:1058-1066`). **[measured]** `SELECT version(), fabricator_version()` → `v2.0.1 | 0.2.20`.
* **C++ extension API, not the C API**: entry `DUCKDB_CPP_EXTENSION_ENTRY(fabricator, loader)`
  (`src/fabricator_extension.cpp:865`, plus `fabricator_core` at `:879`); functions registered with
  `ExtensionLoader::RegisterFunction` (`src/catalog/fabricator_schema_entry.cpp:4014`). The design note says why:
  "we register functions in C++ (DuckDB C++ API) and dispatch to C# over our existing Arrow ABI"
  (`docs/custom-functions-design.md:30-37`); the C API lacks catalog/storage/optimizer surfaces
  (`docs/aot-bridge.md:209-214`). The C API v2 binding ("Teal", `D:\repos\duckdb-capi2-dotnet`) is future work
  for DuckDB 2.1, and **C API v2 has no `bind_replace` for table functions** (`CLAUDE.md:266`, item (3) of the
  2026-11-29 note).
* **C++ ⇄ C# boundary**: a C vtable of `[UnmanagedCallersOnly]` function pointers + Arrow C Data Interface;
  `FABRICATOR_ABI_VERSION 103` (`src/include/fabricator/abi.h:1545`), exact-match check at boot
  (`src/fabricator/clr_host.cpp:478-480`). The bridge is loaded through hostfxr's
  `load_assembly_and_get_function_pointer` (`clr_host.cpp:61,456`).
* **CoreCLR, not NativeAOT.** The AOT SKU is "DESIGN — nothing built" (`docs/aot-bridge.md:3-8`); runtime plugins
  are impossible under AOT and would become compile-time composition (`docs/aot-bridge.md:172-197`).
* **TFMs**: `net11.0;net10.0;net8.0` for every managed project (`dotnet/Directory.Build.props:7`); net10.0 is the
  self-contained default, net8.0 is the floor of the framework-dependent payload with `RollForward=LatestMajor`
  (`Directory.Build.props:2-6,49`); `LangVersion latest` (`:50`); RID defaulted per OS (`:69-71`).

### 1.2 Discovery and loading

* Plugin roots: `FABRICATOR_PLUGIN_DIR` (comma list, **replaces** defaults) else `~/.duckdb/fabricator/plugins`
  then `<managed>/plugins` (`dotnet/Fabricator.Bridge/PluginPaths.cs:104,117-137`; `README.md:1813-1828`). The
  search is recursive and ordered by path; first root wins on name collisions (`docs/plugin-system.md:51-56,300-310`).
* Built-in providers are found by globbing `Fabricator*.dll` in the managed directory — "a built-in provider
  assembly must be `Fabricator.*`" (`docs/plugin-services.md:1439-1460`). Fluid is such a built-in, kept in its own
  project (`dotnet/Fabricator.FluidPlugin/Fabricator.FluidPlugin.csproj`, Description).
* Loader: `ProviderRegistry.Discover()` (`dotnet/Fabricator.Bridge/ProviderRegistry.cs:171`) →
  `ScanPluginDirectories` (`:367`), which loads into **the bridge's ALC**,
  `AssemblyLoadContext.GetLoadContext(typeof(ProviderRegistry).Assembly)` (`:396`), via `LoadFromAssemblyPath`
  (`:457`), installs a `Resolving` hook for private dependencies (`:502-521`), and instantiates every
  non-abstract `IProvider` with `Activator.CreateInstance` (`:286-301`), refusing provider-name collisions
  (`:470`). Why the bridge's ALC and not Default: `docs/plugin-system.md:17-31`. **No per-plugin ALC isolation**
  (deferred, `docs/plugin-system.md:615-619`), so a plugin's dependency closure must align with the host's.
* **Apache.Arrow must be shared** and pinned to the host's 23.0.0 (`docs/plugin-system.md:489-504`;
  `dotnet/Fabricator.Abstractions/Fabricator.Abstractions.csproj` → `Apache.Arrow 23.0.0`).
* Timing: global functions are registered from `LoadInternal` (`src/fabricator_extension.cpp:680,721`), i.e.
  only during `Extension::Load()`; a plugin added later is visible next load (`README.md:1826-1828`;
  `docs/plugin-system.md:456-464`). `fabricator_install_plugin()` can install mid-session but its global
  functions still appear only at next start (`docs/plugin-system.md:93-129`, gated by setting
  `fabricator_allow_plugin_install`).
* Diagnostics: `SELECT * FROM fabricator_plugins()` (status `loaded/no_backend/shared/rejected/root_missing`,
  `README.md:1792-1811`).

### 1.3 What a provider can contribute (all default-empty DIMs on `IProvider`)

`dotnet/Fabricator.Abstractions/IProvider.cs`:

| member | line | DuckDB object |
|---|---|---|
| `GlobalScalarFunctions` | 58 | scalar (Arrow batch in, array out; VOLATILE by default, `IScalarFunction.cs:40-49`) |
| `GlobalInOutFunctions` | 62 | table-in-out (streaming) |
| `GlobalCollectorFunctions` | 66 | table-in-out, pipeline breaker |
| `GlobalLateralFunctions` | 72 | correlated LATERAL `FROM t, f(t.a)` |
| `GlobalTableFunctions` | 77 | table function, output schema from `Bind` |
| `GlobalAggregateFunctions` | 81 | UDAF |
| `GlobalSqlTableFunctions` | 89 | **`bind_replace` table function** |
| `GlobalMacros` | 97 | `CREATE MACRO` DDL, system catalog, at load |
| `CatalogMacros` / `CatalogViews` | 109 / 120 | macros / views bound into an ATTACHed catalog of this provider |
| `HostsCatalog` | 163 | `false` for a functions-only provider |
| `OpenCatalog` | 172 | ATTACH … (TYPE fabricator, PROVIDER 'x') |

Catalog-bound variants exist for an ATTACHed provider (`ICatalogSqlTableFunction`, `ISqlTableFunction.cs:77-96`).
Host services via a locator: `FabricatorServices.GetRequired<IHostQuery>()` etc.
(`dotnet/Fabricator.Abstractions/FabricatorServices.cs:10-60`); services read the ambient `ClientContext`
per call and are usable only inside an ABI crossing (`:44-52`).

### 1.4 Minimal plugin (shape taken from `dotnet/Fabricator.SamplePlugin/SamplePlugin.cs:24-60,171-265`)

```csharp
using Apache.Arrow; using Apache.Arrow.Types; using Fabricator.Bridge;   // contract namespace

public sealed class LogicaProvider : IProvider
{
    public string Name => "logica";
    public bool HostsCatalog => false;                         // functions only (IProvider.cs:163)
    public IEnumerable<ITableFunction> GlobalTableFunctions => new ITableFunction[] { new Hello() };
    public IEnumerable<ISqlTableFunction> GlobalSqlTableFunctions => new ISqlTableFunction[] { new LogicaSql() };
    public string BuildConnectionString(string t, IReadOnlyDictionary<string, string> f, string b) =>
        throw new NotSupportedException();
    public IProviderCatalog OpenCatalog(string c, string o) => throw new NotSupportedException();
}

// a marshaled table function: SELECT * FROM logica_hello(3)
sealed class Hello : ITableFunction
{
    public string Name => "logica_hello";
    public Schema Parameters => new(new[] { Params.Positional("n", Int64Type.Default) }, null);
    public ITableFunctionBinding Bind(RecordBatch args) => new B(((Int64Array)args.Column(0)).GetValue(0) ?? 0);
    sealed class B(long n) : ITableFunctionBinding
    {
        public Schema OutputSchema => new(new[] { new Field("i", Int64Type.Default, false) }, null);
        public bool SupportsFilterPushdown => false;
        public bool SupportsProjectionPushdown => false;
        public async IAsyncEnumerable<RecordBatch> Execute(TableFunctionScan scan,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            var b = new Int64Array.Builder(); for (long i = 0; i < n; i++) b.Append(i);
            yield return new RecordBatch(OutputSchema, new IArrowArray[] { b.Build() }, (int)n);
            await Task.CompletedTask;
        }
        public void Dispose() { }
    }
}

// a bind_replace function: SELECT * FROM logica('<program>', 'Pred')
sealed class LogicaSql : ISqlTableFunction
{
    public string Name => "logica";
    public Schema Parameters => new(new[] {
        Params.Positional("program", StringType.Default, nullable: false),
        Params.Positional("predicate", StringType.Default, nullable: false) }, null);
    public string GenerateSql(RecordBatch a) =>
        Logicanet.CompileToDuckDbSelect(((StringArray)a.Column(0)).GetString(0),
                                        ((StringArray)a.Column(1)).GetString(0));   // must be ONE SELECT
}
```

csproj: reference `Fabricator.Abstractions` with `Private="false"` (project) or the NuGet package with
`ExcludeAssets="runtime"`, and set `CopyLocalLockFileAssemblies=true` so Logicanet.dll lands beside the plugin
(`Fabricator.SamplePlugin.csproj` ProjectReference; `docs/plugin-system.md:356-369`;
`docs/plugin-services.md:1198-1227`). Rule: any ambient-dependent host work must happen in `Execute()` itself,
not inside the async iterator body (`docs/plugin-system.md:131-151`; `docs/fluid-templating.md:4752-4772`).

---

## 2. `bind_replace` end to end

### 2.1 C# side

* Contract: `ISqlTableFunction { string Name; Schema Parameters; string GenerateSql(RecordBatch args); }`
  (`dotnet/Fabricator.Abstractions/ISqlTableFunction.cs:35-57`). `args` is a 1-row batch: positionals in declared
  order, then only the **supplied** named parameters, by field name (`:49-56`). A `NullType` field = DuckDB `ANY`
  (value passed uncast, `:40-46`). Authoring contract: deterministic, side-effect-free, exactly one SELECT, quote
  what you splice (`DuckSql`) because "binds happen WITHOUT execution … and REPEAT" (`:28-31`).
* Bridge handler `Bootstrap.GenerateTableSql` (`dotnet/Fabricator.Bridge/Bootstrap.cs:1405-1430`): handle 0 →
  global registry, else a catalog's generator with the ATTACH alias; returns UTF-8 text; exceptions → error string.
  `SqlGen.Check` refuses an empty result (`SqlGen.cs:71-76`).
* Fluid's version (`dotnet/Fabricator.FluidPlugin/FluidReplacementQueryFunction.cs:37-71`): `template` positional
  non-nullable, `params` named ANY; renders via `FluidEngine.Render` (`FluidEngine.cs:339-349`), which creates
  **one lazily-opened pinned host connection per render** and disposes it at the end; parsed templates are cached
  in a `ConcurrentDictionary` (`FluidEngine.cs:281,400-406`). That is the only cache — the rendered SQL is not
  cached.

### 2.2 C++ side

* Registration (global, at load): `kind == "table_sql"` → `TableFunction tf(name, {}, nullptr, nullptr)`, signature
  from the declared schema, `tf.bind_replace = FabricatorSqlGenBindReplace`, `loader.RegisterFunction(tf)`
  (`src/catalog/fabricator_schema_entry.cpp:3984-4014`). Catalog-bound equivalent with the ATTACH alias captured
  at entry creation: `GetOrCreateSqlTableFunction` (`:4243-4281`, alias at `:4272`). Named parameters are
  registered keyword-only with a `Value()` default, because DuckDB 2.0 otherwise treats them as required
  (`:2715-2723`).
* The hook (`:2776-2833`): sets the transaction/opener ambients (`:2781`), builds the 1-row Arrow batch from
  `input.inputs` + `input.named_parameters` (`:2786-2831`), calls `fabricator::GenerateTableSql`, then:

```cpp
// src/catalog/fabricator_schema_entry.cpp:2533-2544
unique_ptr<TableRef> FabricatorParseGeneratedSelect(const string &sql, ClientContext &context,
                                                   const string &fn_name) {
	Parser parser(context);
	parser.ParseQuery(sql);
	if (parser.statements.size() != 1 || parser.statements[0]->type != StatementType::SELECT_STATEMENT) {
		throw BinderException("fabricator function \"%s\" must generate exactly one SELECT statement (a PIVOT "
		                      "needs an explicit IN list); generated: %s", fn_name, sql);
	}
	auto select_stmt = unique_ptr_cast<SQLStatement, SelectStatement>(std::move(parser.statements[0]));
	return make_uniq<SubqueryRef>(std::move(select_stmt));
}
```

  DuckDB copies the call-site alias/column aliases onto the `SubqueryRef` and re-binds it in the calling context
  (`docs/macros-and-sqlgen-functions.md:305-331`). So the C# side returns **SQL text**; parsing and binding are
  DuckDB's.

### 2.3 Constraints, errors, caching

| property | evidence |
|---|---|
| arguments must be constants; a column ref fails at bind | **[measured]** `FROM tpl, fluid_replacement_query(tpl.s)` → "does not support lateral join column parameters … only supports literals". Doc: `macros-and-sqlgen-functions.md:440-443,524-528` |
| constant *expressions* are fine: `getvariable()`, a macro returning text, `?` in PREPARE (re-bound per EXECUTE, schema may change between EXECUTEs) | `fluid-templating.md:433-446`; **[measured]** `fluid_replacement_query(tc_tpl())` with a scalar macro argument |
| exactly one SELECT | **[measured]** `'SELECT 1; SELECT 2'` → `Binder Error: fabricator function "fluid_replacement_query" must generate exactly one SELECT statement …; generated: SELECT 1; SELECT 2` |
| a syntactically broken generation surfaces as a plain DuckDB Parser Error at the call site, without the generated text | **[measured]** a template rendering `WHERE g = ` → `Parser Error: syntax error at or near "="`, caret on the outer statement. A Logica adapter should validate/echo its own SQL in errors. |
| output schema known only after DuckDB binds the generated SQL (nothing declared) | `ISqlTableFunction.cs:20-21` |
| generator re-runs on every bind: EXPLAIN, DESCRIBE, CREATE VIEW, each view use, each EXECUTE | `macros-and-sqlgen-functions.md:444-447,457-459`; `fluid-templating.md:1187-1221`; **[measured]** a bind-time INSERT fired on `EXPLAIN` (audit = 1) |
| no plan/SQL cache; template parse cache only | `FluidEngine.cs:281` |
| pushdown is native | **[measured]** `EXPLAIN SELECT id FROM fluid_replacement_query('SELECT * FROM t WHERE g = {{ params.g }}', params := {'g': 3})` → single `Seq Scan memory.main.t`, `Projections: id`, `Filters: g = 3` |
| catalog-bound generator gets the ATTACH alias + live catalog for bind-time lookups | `ISqlTableFunction.cs:59-96` |
| view→sqlgen→view cycles are not caught by DuckDB's view-cycle detection | `macros-and-sqlgen-functions.md:681-684` |

**[measured]** An alternative that needs no sqlgen function at all: DuckDB's built-in `query()` accepts a
fabricator scalar's result: `SELECT * FROM query(fluid_render('SELECT 42 AS x', NULL))` → `42`, even though
`fluid_render` is VOLATILE. So a Logica **scalar** `logica_sql(program, pred)` + `query(...)` is also a
bind_replace route — and it is the route that survives a move to the C API v2/Teal, where `bind_replace` is
absent (`CLAUDE.md:266`).

---

## 3. Host queries

### 3.1 Surface (`dotnet/Fabricator.Abstractions/IHostQuery.cs`)

* `Query(sql, parameters?, inheritSession = true)` → Arrow stream, **fresh connection** each call (`:38-63`);
  without parameters several `;`-separated statements may run, the last one's result is returned (`:42-44`).
* `ExecuteNonQuery(sql, inheritSession = true)` → affected rows inferred from the result shape (`:65-90`).
* `OpenConnection(inheritSession)` → `IHostConnection` that outlives a call: one temp catalog, one session, one
  transaction context (`:92-129`), with `Query`, `ExecuteNonQuery`, `Publish(sql)` (`:208-273`).
* `RegisterRows(batch|schema)` / `ReleaseRows(token)` — Arrow in managed memory → `fabricator_scan('<token>')`,
  process-global registry, rows borrowed (`:131-183`).
* `inheritSession = true` copies every setting the caller SET, the search path and `SET VARIABLE`s, at open
  (`docs/host-query.md:389-422`).

C++ implementation: `MakeHostQueryStream` (`src/fabricator_host_query.cpp:943`) uses
`pinned ? pinned->conn : new Connection(db)` (`:974`) — a new `Connection` over the host `DatabaseInstance`;
`HostQueryService` (`:1159-1213`), `HostConnectionOpenService` (`:1215-1243`, session applied once at open).

### 3.2 Bind vs execute, transactions, re-entrancy

* **Never the in-flight `ClientContext`** — "a `ClientContext` is not reentrant … reusing that context would
  deadlock on the context lock or corrupt the outer query's state" (`docs/host-query.md:18-31`). That is how the
  "DuckDB forbids queries on the same connection from inside bind" restriction is side-stepped: it is a different
  connection on the same database.
* **Safe at bind** **[doc-measured]**: 14 shapes (constant query, reading tables, inside CREATE VIEW, inside an
  explicit transaction, EXPLAIN/DESCRIBE, nested re-entry, PREPARE ×2, reading Fabricator's own catalogs, CTAS into
  the catalog read at bind) — "none of them failed" (`docs/fluid-templating.md:470-509`). **[measured]** today:
  ~200 host statements inside one `bind_replace` worked.
* **Not the same transaction.** Host queries read **committed** state; the caller's uncommitted rows are invisible,
  identically at bind and execute (`IHostQuery.cs:20-25`; `docs/fluid-templating.md:510-525`). What a host
  connection writes is invisible to the statement being bound (its snapshot predates the commit) —
  "prepare then select DOES NOT WORK" (`docs/fluid-templating.md:1223-1260`). **[measured]**: a template that
  `CREATE TEMP TABLE tc2 …` then `SELECT * FROM tc2` → `Catalog Error: Table with name tc2 does not exist!`;
  likewise a real `CREATE OR REPLACE VIEW lv3` created and read in the same statement → does not exist; in the
  **next** statement it does. An ATTACHed catalog not yet touched by the transaction "works" by accident — a
  documented timing artefact, not to be relied on (`docs/fluid-templating.md:1262-1312`).
* **Temp tables, loops, final SQL**: yes, on a pinned connection (`docs/host-query.md:78-124`;
  `docs/fluid-templating.md:1445-1480`), and the one way to hand such a relation to the caller's statement is
  `Publish(sql)` → `fabricator_scan('<token>')` (`IHostQuery.cs:220-268`; `FluidHostPublish.cs:96-122`).
  Properties: lazy (runs when the scan pulls, no row cap); **single-use** (second scan fails loudly); **only one
  publication per pin can be scanned at a time** (two in one statement fail with the v84 refusal or
  "closed pending query result"; two separate renders = two pins work); an unscanned publication (EXPLAIN) holds
  the connection until an eviction cap; projection pushdown does not pass through it
  (`docs/fluid-templating.md:2651-2768`).
* **Writes at bind** fire on EXPLAIN and on every view use (1→2→3→4) (`docs/fluid-templating.md:527-545,1187-1221`).
  Staging into TEMP tables is idempotent under bind repetition; real tables are not (`:1532-1548`).
* **Hazards / restrictions recorded**: one live result stream per pinned connection (refused, not truncated:
  `src/fabricator_host_query.cpp:966-971`; `IHostQuery.cs:192-196`); named Arrow inputs refused on a pinned
  connection (`fabricator_host_query.cpp:957-962`); publishing from a surface that runs the statement on its own
  pin **deadlocks** and is refused (`FluidRelationInput.cs:33-44`, `FluidHostPublish.cs` RefusalKey remark);
  SQL Server lock-wait self-deadlock predicted but not observed (`docs/host-query.md:63-76`); host work in a plugin
  must be eager in `Execute()` because ambients are `AsyncLocal` per crossing (`docs/fluid-templating.md:4752-4772`);
  a scalar bind must not establish ambients (`docs/custom-functions-design.md:62-67`); never bind while holding
  `entry_lock_` (`docs/macros-and-sqlgen-functions.md:670-680`).
* **Future (DuckDB main / 2.1, not 2.0.1)**: `Connection::CreateInTransaction` (#29485) would give read-your-writes
  and atomicity with the caller, but temp objects then land in the caller's temp catalog, a failing host statement
  aborts the caller, and the transaction is planned without statistics (`docs/host-query.md:209-236`).

### 3.3 Costs

* **[measured]** 200 `{% query %}` round trips at bind ≈ 0.25 s (~1.2 ms each; each Fluid call is two host
  statements because Fluid first classifies with `json_serialize_sql`, `FluidHostQuery.cs:868-879`, so a plugin
  that skips classification should be nearer ~0.6 ms **[unverified]**). Teal measured ~0.3 ms per DuckDB statement
  on 2.0.1 (`CLAUDE.md:266`, phase 4).
* **[doc-measured]** boundary cost of moving rows out and back (100M rows, 8 threads): native 0.308 s,
  `fabricator_host_query` 1.861 s, publication 2.381 s (1 col) / 3.906 s (2 cols) (`docs/fluid-templating.md:2732-2768`).
  **[measured]** at 10M rows / 1 column the difference was within noise of the staging CTAS (0.019 s native,
  0.135–0.177 s staged ± published).

---

## 4. Macros, views, "Logica view"

* **Global macros** (`MacroDefinition(Name, CreateSql)`, `IProvider.GlobalMacros`): one complete `CREATE MACRO`,
  parsed by DuckDB and registered into the **system catalog** at load, `internal = true`; qualification rejected;
  broken ones skipped with a warning (`docs/macros-and-sqlgen-functions.md:50-130,151-185`;
  `fabricator_schema_entry.cpp:4015-4040`). Static: declared once per process, no runtime add/replace
  (`:186-189`).
* **Catalog-bound macros / views** of an ATTACHed provider (`CatalogMacroDefinition`, `ViewDefinition`): resolved as
  `db.schema.name`; materialised lazily by parse only; views are relations (in `duckdb_views()`,
  `duckdb_columns()`, `information_schema`), bodies anchored to the view's own catalog/schema, read-only
  (no SQL CREATE/DROP of declared views) (`docs/macros-and-sqlgen-functions.md:191-301,589-770`;
  `README.md:3176-3206,3573-3593`). Caveat for Logica: a macro body resolves unqualified names in the **caller's**
  context, a declared view body in the **provider catalog's** — neither matches "program over the user's
  tables" without qualification (`macros-and-sqlgen-functions.md:215-226`, `:635-646`).
* `docs/catalog-table-abstraction.md` is the provider-side `ITable`/`ITransaction` design for hosted tables
  (retiring `get_metadata`); relevant only if Logica predicates were exposed as tables of an ATTACHed catalog
  (`docs/catalog-table-abstraction.md:1-60,100-136`). Not needed for the function-based design.
* **Persistent user objects via host exec** **[measured]**:
  `SELECT fabricator_host_exec('CREATE OR REPLACE VIEW lv AS SELECT * FROM edges WHERE src < 3')` then
  `SELECT count(*) FROM lv` → 3; `CREATE OR REPLACE MACRO lp(k) AS TABLE …` → `FROM lp(10)` → 10. A plugin does the
  same with `IHostQuery.ExecuteNonQuery` (`SamplePlugin.cs:451-480`), from a VOLATILE scalar or a table function
  at execute time (not from a generator: bind-time writes fire on EXPLAIN). These land in the caller's current
  catalog/schema (inherited search path) and persist in a file database; visible from the next statement.
* **View over a sqlgen call** **[measured]**: `CREATE VIEW closure_v AS SELECT * FROM fluid_replacement_query(tc_tpl())`
  works; creation ran the iterative template once (0.58 s) and every use re-runs it (0.50 s; a self-join of the
  view 1.0 s — two binds, two pins, so the one-publication-per-pin limit does not bite).

---

## 5. Integration options for Logica, ranked

Recommended ranking: **1 (a)**, **2 (a)+(b) hybrid**, **3 (c)**, **4 (b) alone**, with **(d)** as an orthogonal
persistence layer on top of whichever is used.

### 5.1 (a) Pure `bind_replace` — programs that compile to one SELECT — RANK 1

* **Feasible today, zero C++/ABI change**: implement `ISqlTableFunction` (§1.4). Fluid proves a plugin can
  (`docs/plugin-system.md:272-279`).
* Cost: one managed crossing per bind; bytes live only in DuckDB; full native optimisation, parallelism,
  pushdown into base tables and into Fabricator's own catalog scans (§2.3).
* Missing/needed in the plugin: a compile cache keyed by (program text, predicate, options) — binds repeat;
  clear error messages that include the generated SQL; quoting of spliced identifiers; no host writes in the
  generator. Recursion only where Logicanet can emit `WITH RECURSIVE` or bounded unrolled CTEs **[unverified
  whether Logicanet's DuckDB dialect does this]**.
* Variant: scalar `logica_sql(...)` + built-in `query()` (§2.3, measured) — keeps working on C API v2.

### 5.2 (a)+(b) hybrid — RANK 2 for programs needing host-side iteration

* Shape: the generator returns one SELECT in which every iteratively-computed predicate is a call
  `logica_fixpoint('<serialized plan>')` to a Logica-owned **`ITableFunction`**; everything non-recursive stays native
  SQL around it. The table function's `Bind` derives the output schema cheaply (e.g. `SELECT * FROM (<init rule>)
  LIMIT 0` on a pinned connection, as `FluidRelationInput.DescribeGenerated` does, `FluidRelationInput.cs:95-106`,
  or from Logicanet's type inference); its `Execute` opens a pinned connection, runs the init + loop + stop test,
  and streams the final relation (model: `FluidQueryTableFunction.cs:84-108,195-259`).
* Why: the loop then runs at **execute** time only — not on EXPLAIN/DESCRIBE/CREATE VIEW — and the rest of the
  program keeps native pushdown. The plan travels as a string literal (constant arg), so there is no token
  lifetime to manage.
* Feasible today with existing surfaces **[read; hybrid itself not built or run]**. Costs: result rows cross the
  boundary once and the producer is pulled serially ("pulled under one mutex", `SamplePlugin.cs:154-165`); filter
  pushdown into it is a hint only (DuckDB re-applies); projection pushdown possible; committed reads only.
* Must avoid what `fluid_query` does — it renders twice per SELECT. **[measured]** one `fluid_query` SELECT rendered
  its template **2×** (bind for the schema + execute), an EXPLAIN **1×**; the fixpoint via `fluid_query` took ~1.0 s
  warm vs ~0.5 s via `fluid_replacement_query`+`publish`.

### 5.3 (c) bind_replace + iteration during bind + `Publish` — RANK 3 (works today, easiest to build)

* **[measured]** works end to end with today's Fluid surface: semi-naive transitive closure (CREATE TEMP TABLE,
  ≤200 iterations of `CREATE OR REPLACE TEMP TABLE nxt …EXCEPT…`, `{% query %}` stop test, INSERT), final
  `SELECT * FROM {{ publish('tc') }}` → 1275 rows; 0.77 s cold, 0.49–0.52 s warm. Native `WITH RECURSIVE`: 0.003 s.
  A C# plugin calls `IHostQuery.OpenConnection()` / `IHostConnection.ExecuteNonQuery` / `Query` / `Publish`
  directly (all in Abstractions; Fluid's `FluidRenderSession.cs:156,183-198` does exactly that).
* Costs/limits: the whole loop runs on **every bind** (EXPLAIN runs it; CREATE VIEW runs it; each view use runs it);
  intermediates live in the pin's temp catalog (same DatabaseInstance, spillable); result crosses Arrow out and in
  (~6–8× native at 100M rows, §3.3); one publication per pin scannable at a time (use one pin per published
  relation or join inside the loop); no projection pushdown through the publication; unscanned publications
  (EXPLAIN) hold a connection until evicted; committed-reads only; a failure mid-loop surfaces as a bind error.
* Why not via a real (non-temp) table named in the generated SQL: invisible to the statement being bound
  (measured, §3.2).

### 5.4 (b) table function running the multi-statement plan and streaming — RANK 4 as a standalone design

* Feasible today (`fluid_query` is the working model). Versus 5.2, the whole program — including its non-recursive
  parts — is executed on the host connection and streamed back, so DuckDB cannot optimise across it; output schema
  must be produced at `Bind`. Use it only if the hybrid's split is too complex for a first version.

### 5.5 (d) Persistent "Logica views" / macros — orthogonal, cheap

* (d1) `CREATE VIEW v AS SELECT * FROM logica('<program>', 'P')` — works today (measured with Fluid); stores the call;
  every use re-binds and therefore recompiles (and, under 5.3, re-runs the loop); requires the plugin at read time.
* (d2) `logica_define('v', program, 'P')` issuing `CREATE OR REPLACE VIEW v AS <compiled SQL>` (or `CREATE MACRO v(args)
  AS TABLE …` for parameterised predicates) via `IHostQuery.ExecuteNonQuery` from a VOLATILE scalar or table
  function — measured mechanism; persisted SQL needs no plugin at read time; single-statement programs only; visible
  from the next statement; landed in the caller's current schema.
* (d3) Provider-declared `CatalogViews`/`CatalogMacros` of an ATTACHed "logica" catalog (e.g. over a folder of `.l`
  files): needs `HostsCatalog = true` and an `IProviderCatalog`; views would be listed in `duckdb_views()`, but bodies
  resolve unqualified names in the Logica catalog, not the user's — every table reference must be qualified, and the
  ATTACH alias of other catalogs is unknown at declaration time (`macros-and-sqlgen-functions.md:635-646`). Not
  recommended initially.
* `GlobalMacros` are static per process — fine for a fixed Logica runtime library (helper macros), not for user
  programs.

### 5.6 Summary table

| option | works today? | C++/ABI change | runs at | bytes live | crossings | pushdown |
|---|---|---|---|---|---|---|
| (a) | yes | none | bind (compile only) | DuckDB only | 1 per bind | full native |
| (a)+(b) | yes, not built | none | bind: schema probe; execute: loop | pin temp catalog + Arrow stream | 1 + schema probe + N stmts + stream | native outside, hint inside |
| (c) | yes (measured with Fluid) | none | bind (every bind) | pin temp catalog + Arrow | 1 + N stmts + publish probe + stream | native outside, none through publication |
| (b) | yes (fluid_query model) | none | bind (schema) + execute | pin + Arrow stream | as (a)+(b) but whole program | hint / projection only |
| (d2) | yes (measured) | none | define time | DuckDB catalog | 1 host exec | full native |

---

## 6. Build/packaging conventions Logicanet must satisfy

1. **Split**: `Logicanet` (pure compiler library: program text → SQL or a statement plan) and a thin adapter
   (`Fabricator.Logica` if shipped as a built-in — the glob contract requires the `Fabricator.*` name,
   `docs/plugin-services.md:1456-1460` — or any name as a plugin-folder plugin). Only the adapter references
   `Fabricator.Abstractions`/Apache.Arrow.
2. **No Apache.Arrow in Logicanet**; if the adapter needs it, it must use the host's 23.0.0 and not copy it
   (`docs/plugin-system.md:489-504`).
3. **TFMs**: the host runs net10.0 (self-contained default), net11.0, or net8.0+ framework-dependent with roll-forward
   (`Directory.Build.props:2-7,49`). A plugin cannot target a newer runtime than the one running. To load in every SKU,
   multi-target **`net8.0;net10.0`** (net11.0 optional). C# 14 syntax on a net8.0 TFM works for most features with
   `LangVersion` set, but features needing new runtime/BCL APIs do not **[unverified per feature]**. A net10-only
   Logicanet would load only in the self-contained/net10+ payloads **[inference]**. netstandard2.0 is not needed —
   every host is CoreCLR ≥ 8 and `Fabricator.Abstractions` itself targets net8/10/11.
4. **Dependencies**: ideally none beyond the BCL. No per-plugin ALC isolation, so any shared package
   (Microsoft.Extensions.*, System.* out-of-band packages) must not conflict with the host payload's versions; the host's
   copy wins by simple name (`docs/plugin-services.md:95-106,1082-1105`).
5. **Build output**: plugins have no publish step; set `CopyLocalLockFileAssemblies=true` and exclude the Fabricator
   packages' runtime assets (`ExcludeAssets="runtime"` on the one Fabricator package reference)
   (`docs/plugin-services.md:1198-1227`). Folder plugins: `<root>/<name>/<version>/<platform|any>/` + a
   `fabricator-plugin.json` manifest for `fabricator_install_plugin` (`docs/plugin-system.md:98-106,153-188`;
   `Fabricator.SamplePlugin.csproj` `PackPluginArchive`).
6. **Contract versioning**: `Fabricator.Abstractions` AssemblyVersion is pinned at 1.0.0.0; packages
   `Fabricator.Abstractions`/`Fabricator.Common` 0.2.x are produced into `artifacts/` and attached to releases, not on
   nuget.org (`docs/plugin-services.md:1107-1140,1229-1261`). Out-of-tree plugins today pin the repo by SHA.
7. **API shape**: synchronous compile entry point (the ABI is sync; the repo's convention is to block once at the
   wrapper, `CLAUDE.md:105-111`); thread-safe and re-entrant (generators run concurrently on several connections);
   deterministic for identical input (binds repeat); no global mutable state keyed by session.
8. **AOT/trimming**: not required today (CoreCLR host). For the future AOT SKU and for Teal NativeAOT extensions, keep
   Logicanet `IsAotCompatible`: no `Reflection.Emit`, no `System.Linq.Expressions.Compile`, source-generated
   `System.Text.Json` if JSON is used, no dynamic assembly loading. Fluid's Parlot compiled mode is the recorded
   counter-example (`docs/aot-bridge.md` R2, `:263-275`).

---

## 7. Open / unverified

* Whether Logicanet can emit `WITH RECURSIVE` (or DuckDB `USING KEY`) for some recursive programs, shrinking the set
  that needs option 5.2/5.3 — not examined here.
* The (a)+(b) hybrid is a design; not built or measured.
* `query(<fabricator scalar>)` measured only with `fluid_render`; a non-VOLATILE Logica scalar should behave the same
  **[unverified]**.
* Per-statement host overhead for a plugin calling `IHostConnection` directly (without Fluid's classifier) not measured.
* Behaviour on DuckDB 2.1 (`CreateInTransaction`, Teal/C API v2 without `bind_replace`) is from repo notes only.
