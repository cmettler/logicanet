# The reference's extensions in Logicanet: timeline, TKP, MergeKV

The reference ships three example DuckDB extensions under `examples/extensions/` (copied to
`corpus/logica/examples/extensions/`): **timeline** (intervals and pulses), **tkp** (top-k proofs, probabilistic logic)
and **mergekv** (adding key-value lists). Their functions are written in typed Python, which the reference compiles to
C++ and loads into DuckDB with `@Extension("name")`. Logicanet ports them to C# (`src/Logicanet.Functions`) and the
Fabricator adapter registers them as DuckDB functions of its plugin (F9, decision of 2026-12-14). A program uses them
as in the reference: `@Extension("tkp")` and the extension's Logica header, imported from the examples.

## The functions

| extension | function | kind | what it does |
|---|---|---|---|
| timeline | `TimelineUnion(a, b)` | scalar | the intervals where `a` or `b` has one |
| | `TimelineIntersect(a, b)` | scalar | where both have one |
| | `TimelineRender(a)` | scalar | `1->3, 7->10`, numbers as C++ prints them (`%g`) |
| | `PulseMult(a, s)`, `PulseSum(a)`, `Threshold(a, t)` | scalar | a pulse (changes `at -> delta`) scaled, summed up, cut at a level |
| | `TimelineUnionAgg=`, `TimelineIntersectAgg=`, `PulseAdd=` | aggregate | the union, the intersection, the sum of a group's timelines or pulses |
| tkp | `TkpProbConjunction(a, b)` | scalar | every proof of `a` with every proof of `b`, canonical |
| | `TkpTop(proofs, k)` | scalar | duplicates and absorbed proofs dropped, likeliest first, cut to `k` |
| | `TkpProbability(v)` | scalar | the probability that one of the proofs holds (inclusion and exclusion, exponential in the number of proofs) |
| mergekv | `MergeKV=` | aggregate | key-value lists added key by key |

A timeline or pulse is a list of `{arg, value}` (`[1 -> 3, 7 -> 10]` in Logica; `STRUCT(arg DOUBLE, value
DOUBLE)[]` in DuckDB), proofs are `[{facts: [{predicate, args, probability}]}]`. As the reference's compiled functions:
a NULL argument gives NULL, an aggregate skips NULL rows, a group without a value aggregates to NULL.

## Using them

```
import examples.extensions.timeline.TimelineUnion;
import examples.extensions.timeline.TimelineRender;

A() = [1 -> 3, 7 -> 10, 13 -> 14, 17 -> 19];
B() = [2 -> 4, 15 -> 18];
Test(TimelineRender(TimelineUnion(A(), B())));
```

gives `1->4, 7->10, 13->14, 15->19`. The header (`examples/extensions/timeline.l`) says `@Extension("timeline")` and
defines each function as a Logica function over `SqlExpr`; the import root must be the directory that holds
`examples/` (for the copy in this repository, `corpus/logica`):

```sql
SELECT * FROM logica_file('prog.l', 'Test', import_root := 'D:/repos/logicanet/corpus/logica');
```

The top-k-proof path of the reference's `duckdb_tkp_test.l`, a user-defined aggregation over the extension inside
recursion, runs unchanged:

```
import examples.extensions.tkp.MakeFact;
import examples.extensions.tkp.ProbConjunction;
import examples.extensions.tkp.TKP;
import examples.extensions.tkp.TkpProbability;

Edge(a, b) = MakeFact(predicate: "Edge", args: [a, b], probability: 0.5) :- PotentialEdge(a, b);
T4P(x) = TKP(x, 4);
@Recursive(Path, 10);
Path(x, y) T4P= Edge(x, y);
Path(x, z) T4P= ProbConjunction(Path(x, y), Path(y, z));
Test(y, p: Round(TkpProbability(Path("a", y)), 8)) :- Path("a", y);
```

In DuckDB the functions can also be called directly, by the reference's names (`TimelineRender(...)`; DuckDB's names
are case-insensitive), and from Logica without the header by their lowercase DuckDB name (`timelinerender(a)`,
`docs/duckdb-functions.md`).

## Where they are available

- **In DuckDB with the Fabricator adapter**: always, the plugin registers them; `@Extension("timeline")`,
  `("tkp")` and `("mergekv")` load nothing there.
- **Without that host** (the compiler on its own, DuckDB.NET): `@Extension(name)` is the reference's
  `LOAD 'name.duckdb_extension'`, which fails unless such a file is there.

## How they are checked

- `Logicanet.Functions.Tests` compares every function, wrapper, semigroup and unwrapper with the reference's own
  Python on random inputs (`tools/reference/dump_functions.py`, 4,381 cases): the same results, numbers to the last
  bit, strings in code point order (Python's and C++'s; C#'s ordinal order differs above U+FFFF), `TimelineRender`
  as C++'s `%g`.
- `ExtensionTests` (the adapter, in DuckDB 2.0.1 with Fabricator) runs the reference's `duckdb_timeline_test.l`,
  `duckdb_tkp_test.l` and `duckdb_tkp_parity_test.l` in every run mode: their golden files' rows. The reference's
  oracle could not run them (the extensions were not installed there).

## Differences from the reference

- `MergeKV` reads past the end of its second list when the first has keys left (an `IndexError` in Python, undefined
  in the compiled C++); the port checks each list's end first.
- `TkpProbability` of more than 62 proofs is an error (2^62 subsets); the reference would run for ever or overflow.
- A NULL element of a list, or a NULL field, is an error; the compiled C++ reads whatever the memory holds.
- The learning side of TKP (`compiler/tkp_logica.py`, `@NeuralTarget`) is not ported (neural Logica is out of scope).
