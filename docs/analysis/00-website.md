# 00 — What logica-lang.github.io says

Read on 2026-12-13: the home page, `/start/`, `/usrguide/` (landing page), `/usrguide/recursion.html`,
`/usrguide/query-engine.html`, `/usrguide/value-types.html`. The site documents the language for users; it says
almost nothing about how the compiler works. The source (reports 01–04) is the specification.

## What it states

- Logica is "Logic with Aggregation", in the Datalog family, a successor to Yedalog (Google). It compiles rules
  to SQL.
- Rules use `:-` and end with `;`. Facts are bare atoms (`Human("Socrates");`). Named arguments
  (`Person(name: "Victoria")`), record field access (`record.field`).
- Aggregation is written as a functional value: `D(x, y) Min= 1 :- E(x, y);`.
- Predicates whose names start with `@` are "imperatives" that command the engine (`@Engine("sqlite");`,
  `@Recursive(N, 20);`).
- **Recursion**: "Recursive predicates are computed iteratively, starting from an empty predicate and applying
  the rules for a fixed number of steps, which defaults to 8." `N(0); N(n + 1) :- N(n);` yields 0..8.
  `@Recursive(N, 20);` raises the bound. The guide advises `distinct` on recursive predicates; recursion needs a
  non-recursive disjunct; aggregation inside recursion is allowed when all rules share a signature
  (`D(x, z) Min= D(x, y) + D(y, z);`).
- **Engines**: "As of January 2025, Logica runs on DuckDB, Google BigQuery, SQLite, and PostgreSQL." (The home
  page lists only SQLite, PostgreSQL and BigQuery.)
- **Values**: numbers, strings, booleans (`true`/`false`); arrays `[a, b]` (iterated with `x in [...]`) and
  records `{field: value}`. Every value may be `null`, including elements of arrays and records.
- CLI: `logica <file.l> run <Predicate>`; notebook integration is mentioned.

## What it does not state

- How recursion is compiled (unrolled CTE chain, host loop, or recursive CTE). The source answers this.
- Type inference.
- Anything about neural Logica, Socrates or C++ (a "Logica+AI Preview" page exists at `/logica-ai/`, not read).
- `@OrderBy`, `@Limit`, `@Ground`, `@Dataset`, imports: documented on pages not read (`imperatives.html` and
  others); report 02 lists every annotation from the source.

## Consequence for the port

The fixed-depth semantics (default 8 steps) is the documented meaning of recursion. A true fixpoint (a
recursive CTE run to convergence) returns the full closure where depth 8 can return a partial one. Where
Logicanet uses native recursion, that difference must be a stated, deliberate choice.
