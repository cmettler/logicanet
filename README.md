# Logicanet

A C# port of [Logica](https://logica-lang.github.io/), a logic programming language in the Datalog family that
compiles to SQL. Logicanet targets the DuckDB SQL dialect only and is meant to run inside DuckDB as an
extension, so that a Logica program can be queried like a view.

Status: the parser is ported ([`docs/parser.md`](docs/parser.md)) and matches the reference on all of Logica's
`.l` files; the compiler is next. The analysis of the reference implementation and of the integration targets
is in [`docs/analysis/`](docs/analysis/README.md).

## License

Logicanet is licensed under the [Apache License 2.0](LICENSE). It is a port of Logica, Copyright Google LLC,
also Apache-2.0; see [NOTICE](NOTICE). Files derived from Logica keep their original license header.
