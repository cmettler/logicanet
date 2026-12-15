# Analysis

Source analysis of the Logica reference implementation (`D:\repos\logica` at commit `dd47d30`, 2026-12-07) and
of the systems Logicanet will run in. Each report cites the reference as `file:line` at that commit. Reports
were written on 2026-12-13; the Logica reports by agents on the Fable model, the integration reports on Opus.

| report | scope | status |
|---|---|---|
| [00-website.md](00-website.md) | what logica-lang.github.io says (and does not say) | done |
| [01-parser.md](01-parser.md) | grammar (EBNF), AST schema, imports, the C++ parser, 33 verified quirks, C# design | done |
| [02-compiler.md](02-compiler.md) | AST → SQL pipeline, annotations, recursion styles (diamond is the DuckDB default), DuckDB SQL surface, three reference defects, IR recommendation | done |
| [03-runtime-types.md](03-runtime-types.md) | what runs in the Python host vs in SQL (concertina, iteration, stop conditions), single-statement lowering on DuckDB 2.0.1, type inference, the saved-plan JSON | done |
| [04-extensions.md](04-extensions.md) | neural Logica, Socrates, TKP, Clingo, extension toolchain: port now / defer / never, and the seams | done |
| [05-fabricator.md](05-fabricator.md) | Fabricator plugin model, `bind_replace` in the Fluid plugin, host queries; integration options ranked, measured on DuckDB 2.0.1 | done |
| [06-duckdb-recursion-teal.md](06-duckdb-recursion-teal.md) | DuckDB 2.0.1 recursive CTEs (delta semantics, `recurring`, `USING KEY … UNION`, non-linear and mutual recursion, memory), Teal as later host | done |
| [07-incremental.md](07-incremental.md) | DbspNet and OpenIVM as incremental backends; the IR boundary (Rule IR → relational algebra IR with a Fixpoint node) | done |
| [08-types.md](08-types.md) | type inference (`type_inference/research/`): cells and unification, built-ins, the walk, how unfolded recursion is typed and a schedule that reproduces it without unfolding, output and preamble, errors, the per-rule pass, determinism, cost, twelve defects, the C# design and the correspondence oracle | done |
| [09-conjunctive-queries.md](09-conjunctive-queries.md) | rung 5: `ExtractRuleStructure`, injection, variable elimination, combines, head aggregation, the nil check, the second type pass on the structure, recursion per phase, fresh names, errors, defects, the C# design and the correspondence oracle | done |
| [10-relational-algebra.md](10-relational-algebra.md) | rung 6: placement of predicates (injected, CTE, stored, inline, external), rule unions, `@OrderBy`/`@Limit`, the plan and its order, the semantics of every loop style (stop, cadence, overshoot, fixpoint detection), the operator set and the Fixpoint node, the oracle for rung 6 and the results oracle for rung 7, defects R1–R20 | done |
| [12-one-statement.md](12-one-statement.md) | F2 of the review: a plan of several statements as one SELECT, each loop a recursive CTE with `USING KEY` and its tables as lists, the column types asked of DuckDB; checked against the host loop on all 178 corpus goals that fit, cost, limits | done |
| [11-duckdb-sql.md](11-duckdb-sql.md) | rung 7: how every term, function and statement prints on DuckDB and which printings change results, broken built-ins S1–S26, the plan as a host loop, hosts for tests (DuckDB.NET, Teal, the CLI), the results oracle and how rows compare, the C# design of the SQL tree, printer and plan | done |
| [13-dbspnet.md](13-dbspnet.md) | F13 of the review: DbspNet (`600edee`) against the corpus's recursion; 60 components classified, the faithful bound against convergence on DuckDB, DbspNet's recursion probed with inserts and deletes (two silent defects: non-linear rules, branches with two inputs), the gaps in types and aggregates, three lowerings, the work in DbspNet and in Logicanet | done |
| [synthesis.md](synthesis.md) | the combined conclusions: the reference as a machine, semantics to pin down, the design (a ladder of representations with a Fixpoint node), recursion in DuckDB 2.0.1, integration, scope, testing, DbspNet requirements, questions | done |

`probes/` holds the scripts the agents ran (Fabricator SQL probes; sample ASTs behind 01; programs, generated SQL and profiling drivers behind 02; traces, plan JSONs and DuckDB 2.0.1 SQL behind 03; the recursion cases behind 06 (`h.py` is the harness); the Logica programs and
generated SQL behind 07; the dump driver, experiments and 82 small programs behind 08; the oracle prototype and 31 programs behind 09; the plan and loop probes, an independent loop executor and 43 programs behind 10; the SQL probes, the C# host prototypes and the oracle's logs behind 11; `hashseed/`, every dump under a given
`PYTHONHASHSEED` and the comparison of two runs, behind T3 of `docs/deferred.md`; `dbspnet/`, DbspNet's recursion probes and the corpus classifier behind 13). Reports cite them under their original scratchpad paths; the copies here are the durable ones.
