# Analysis

Source analysis of the Logica reference implementation (`D:\repos\logica` at commit `dd47d30`, 2026-12-07) and
of the systems Logicanet will run in. Each report cites the reference as `file:line` at that commit. Reports
were written on 2026-12-13; the Logica reports by agents on the Fable model, the integration reports on Opus.

| report | scope | status |
|---|---|---|
| [00-website.md](00-website.md) | what logica-lang.github.io says (and does not say) | done |
| [01-parser.md](01-parser.md) | grammar (EBNF), AST schema, imports, the C++ parser, 33 verified quirks, C# design | done |
| 02-compiler.md | AST → SQL pipeline, annotations, recursion compilation, DuckDB SQL surface | pending |
| 03-runtime-types.md | what runs in the Python host vs in SQL (concertina, iteration, stop conditions), type inference | pending |
| [04-extensions.md](04-extensions.md) | neural Logica, Socrates, TKP, Clingo, extension toolchain: port now / defer / never, and the seams | done |
| [05-fabricator.md](05-fabricator.md) | Fabricator plugin model, `bind_replace` in the Fluid plugin, host queries; integration options ranked, measured on DuckDB 2.0.1 | done |
| 06-duckdb-recursion-teal.md | DuckDB 2.0.1 recursive CTEs (`USING KEY`, non-linear and mutual recursion), Teal | pending |
| [07-incremental.md](07-incremental.md) | DbspNet and OpenIVM as incremental backends; the IR boundary (Rule IR → relational algebra IR with a Fixpoint node) | done |
| synthesis.md | the combined conclusions and the questions for the user | pending |

`probes/` holds the scripts the agents ran (Fabricator SQL probes; sample ASTs behind 01; the Logica programs and
generated SQL behind 07). Reports cite them under their original scratchpad paths; the copies here are the durable ones.
