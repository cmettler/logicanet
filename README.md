# Logicanet

A C# port of [Logica](https://logica-lang.github.io/), a logic programming language in the Datalog family that
compiles to SQL. Logicanet targets the DuckDB SQL dialect only (DuckDB 2.0.1) and runs inside DuckDB as an
extension, so that a Logica program can be queried like a view.

## What it does

- **Parser** (`src/Logicanet.Syntax`): a faithful port of Logica's parser, whose syntax trees equal the reference's
  byte for byte on all of Logica's `.l` files, errors included; and an opt-in grammar parser (a tokenizer and a Pratt
  parser) that gives the same trees, accepts forms the reference rejects only because it splits text, and reports
  errors with line and column ([`docs/parser.md`](docs/parser.md), [`docs/grammar.md`](docs/grammar.md)).
- **Compiler** (`src/Logicanet.Compiler`): a ladder of representations from the program to DuckDB SQL: the core
  program, the program model, types, conjunctive queries, relational algebra and SQL with an execution plan
  ([`docs/core.md`](docs/core.md) to [`docs/sql.md`](docs/sql.md)). Every goal the reference runs on DuckDB gives the
  reference's header, column types and rows; defects of the reference are fixed and listed.
- **Recursion**: Logica's bounded iteration reproduced exactly by default, and an opt-in least fixpoint that runs as
  DuckDB's native recursion ([`docs/recursion.md`](docs/recursion.md)).
- **DuckDB extension** (`src/Logicanet.Fabricator`): a plugin of the Fabricator extension that offers
  `logica(...)`, `logica_file(...)` and `CALL logica_run(...)`; a plan becomes one SELECT where it fits
  ([`docs/fabricator.md`](docs/fabricator.md)). DuckDB's own functions, macros and table functions can be called
  from Logica ([`docs/duckdb-functions.md`](docs/duckdb-functions.md)).
- **Incremental** (work in progress): a goal as a program of [DbspNet](https://github.com/clast-project/dbsp-net), an
  incremental engine after DBSP, checked against the same rows over random changes of the facts
  ([`docs/dbsp.md`](docs/dbsp.md)).

The analysis of the reference implementation and of the integration targets is in
[`docs/analysis/`](docs/analysis/README.md).

## Building and testing

.NET SDK 11 (see `global.json`); the libraries target `net10.0` and `net11.0`.

```
dotnet build Logicanet.slnx
dotnet test --project test/Logicanet.Syntax.Tests/Logicanet.Syntax.Tests.csproj
dotnet test --project test/Logicanet.Compiler.Tests/Logicanet.Compiler.Tests.csproj
```

The tests compare against outputs of the reference implementation, generated into `artifacts/reference/` by the
Python drivers in `tools/reference/` from a checkout of [Logica](https://github.com/EvgSkv/logica) (Python 3.12,
duckdb). The compiler's tests run the SQL on DuckDB 2.0.1 through DuckDB.NET. The Fabricator adapter's tests need a
Fabricator build (`FABRICATOR_BUILD`). `test/Logicanet.Dbsp.Tests` builds DbspNet from the submodule
`external/dbsp-net` (the branch `recursion-correctness` of the fork
[cmettler/dbsp-net](https://github.com/cmettler/dbsp-net), pinned to the commit its expected results were made
with): clone with `git clone --recurse-submodules`, or run `git submodule update --init` after cloning. To test
against another DbspNet checkout, set `DbspNetRoot` to it, in the environment or in a `Directory.Build.local.props`
at the root (git-ignored).

## License

Logicanet is licensed under the [Apache License 2.0](LICENSE). It is a port of Logica, Copyright Google LLC,
also Apache-2.0; see [NOTICE](NOTICE). Files derived from Logica keep their original license header, and
`corpus/logica/` holds a copy of the reference's programs, tests, tutorials and examples.
