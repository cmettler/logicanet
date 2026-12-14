# DuckDB's functions in Logica

A Logica program in Logicanet can call what DuckDB has and Logica does not: its scalar functions, aggregates and
macros in expressions, its table functions and table macros as predicates in a body. That includes the functions of
loaded extensions and the macros of the database the program runs in. This page says how a program names them, which
name wins when Logica and DuckDB both have one, how arguments are passed, and what is not possible.

Every example below is run by the tests (`DocExampleTests`): the `text` block after a program is its result, one row
per line, the columns joined by `|`. A line `# setup:` runs its SQL in the database first.

## Calling a function

A function is called by its exact DuckDB name, which is lowercase:

```logica
# goal: Test
Test(levenshtein("kitten", "sitting"));
```

```text
3
```

or by the same name in Logica's CamelCase style: a word per capital letter, joined by `_`. `JaroWinklerSimilarity` is
DuckDB's `jaro_winkler_similarity`, `DamerauLevenshtein` is `damerau_levenshtein`, and `Log2` is `log2` (digits stay
with the word before them):

```logica
# goal: Test
Test(JaroWinklerSimilarity("dwayne", "duane") > 0.8, DamerauLevenshtein("ab", "ba"), Log2(1024));
```

```text
true | 1 | 10.0
```

Logica's own catalogue maps CamelCase names the same way for many functions already (`RegexpExtract` is
`REGEXP_EXTRACT`); with DuckDB's functions every function DuckDB has is reachable.

## Which name wins

Three kinds of name meet in a call:

1. **Logica's own functions**: the built-in functions and operators (`Range`, `Upper`, `Size`, …), Logica's mapped
   names and functions compiled with `@CompileAsUdf`. They keep their meaning in Logica, as in the reference.
2. **A predicate of the program**: `F(x)` is the value of predicate `F`, as always in Logica.
3. **DuckDB's functions**, only where the name is neither of the above.

A lowercase name never meets one of Logica's names (those are capitalized), so it is also the way to reach DuckDB's
version of a function Logica has too. `Range(3)` is Logica's `Range`, a list; in a body, `range(3, range: x)` is
DuckDB's table function, a row per number:

```logica
# goal: Test
Test(Range(3));
```

```text
[0,1,2]
```

A call of a lowercase name that is neither Logica's, nor the program's, nor DuckDB's is an error (an example's
`# error` program fails to compile its predicate `Test`):

```logica
# error
Test(levenshtien("kitten", "sitting"));
```

```text
Function levenshtien is neither one of Logica's nor one of DuckDB's
```

A capitalized name that is none of the three is what it always was in Logica: the value of a table of the database
(`Rating(movie)` reads table `Rating`, column `logica_value`).

## Arguments

Positional arguments are passed by position. A named argument `name: value` is passed as DuckDB's `name := value`,
which DuckDB allows for **macros** and **table functions** only:

```logica
# goal: Test
# setup: CREATE MACRO score(a, b := 1) AS a * 10 + b;
Test(score(2, b: 3));
Test(Score(4));
```

```text
23
41
```

DuckDB's scalar functions and aggregates take no named arguments; Logicanet says so when it compiles:

```logica
# error
Test(levenshtein("kitten", s2: "sitting"));
```

```text
DuckDB's scalar function levenshtein takes no named arguments
```

## Aggregates

An aggregate of DuckDB aggregates in a head like Logica's own, by its exact name or in CamelCase:

```logica
# goal: Test
Word("apple", 3); Word("banana", 2); Word("cherry", 4); Word("banana", 5);
Test(kinds? approx_count_distinct= w, most? Mode= w, all? Product= n) distinct :- Word(w, n);
```

```text
3 | "banana" | 120.0
```

An aggregation in Logica has one value, so an aggregate of DuckDB is called with one argument; one of two
(`arg_max(x, y)`, `string_agg(s, sep)`) has Logica's own form where Logica has it (`ArgMax= x -> y`).

## Table functions

A table function or table macro is a predicate in a body. Its positional arguments, and its named arguments that are
parameters of the function, go into the call; every other named argument is a column of its result:

```logica
# goal: Test
Test(x) :- range(3, range: x);
```

```text
0
1
2
```

The arguments may use the other predicates of the body: DuckDB calls the function once per row (a lateral call),
whatever the order the body is written in:

```logica
# goal: Test
Upto(2); Upto(3);
Test(n, x) :- GenerateSeries(1, n, generate_series: x), Upto(n);
```

```text
2 | 1
2 | 2
3 | 1
3 | 2
3 | 3
```

A file is read the same way, its options as named arguments, its columns by name:

```
Sales(region:, amount:) :- read_csv("sales.csv", header: true, region:, amount:);
```

Table macros of the database are called alike:

```logica
# goal: Test
# setup: CREATE MACRO squares(n) AS TABLE SELECT i, i * i AS sq FROM range(n) AS r(i);
Test(i, s) :- squares(4, i:, sq: s), i > 1;
```

```text
2 | 4
3 | 9
```

## Where the list of functions comes from

- **In DuckDB** (the Fabricator adapter, `docs/fabricator.md`): the calling database's `duckdb_functions()`: DuckDB's
  own functions, those of the extensions loaded, and the database's macros. The first call of a program reads it
  (about 20 ms); a later call reads it again only if the program uses something beyond DuckDB's own functions (a
  macro, an extension's function, a table of the database), so that a macro created since is seen, and compiles the
  program again if the answer changed.
- **Without a host** (the compiler on its own, the tests): DuckDB 2.0.1's own functions, a list shipped with the
  compiler (`src/Logicanet.Compiler/Model/DuckDbFunctions.tsv`; a test keeps it equal to DuckDB.NET's).

## What is not possible

- **Temporary macros** (`CREATE TEMP MACRO`) belong to the connection that made them; the adapter reads the
  functions on a connection of its own and does not see them. Create the macro without `TEMP`.
- **Window functions** (`row_number`, `lag`, …) need `OVER (…)`, which Logica has no syntax for.
- **A column named like a parameter** of a table function cannot be read: `read_csv(…, filename: f)` passes
  `filename := f`, it does not read the column `filename` (that one is turned on with `filename: true` and has to be
  read under another name, e.g. by a view).
- **Types**: Logica's type checker knows a DuckDB function's result where it is a number, a string or a boolean, and
  takes it as any type otherwise; it does not check the arguments' types, DuckDB does.
- **The value of a predicate** is never a table function: `x = ReadJson(f)` reads table `ReadJson`'s column
  `logica_value`, as in Logica.
