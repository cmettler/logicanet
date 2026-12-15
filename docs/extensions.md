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
| | `PulseMult(a, s)`, `PulseSum(a)`, `Threshold(a, t)` | scalar | a pulse (changes `at -> delta`) scaled; its level after each change; where the level is `t` or more, as a pulse |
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

A pulse is a step function written as its changes: `[8 -> 1, 12 -> -1]` is one from 8 to 12. Pulses add up with
`PulseAdd=`, `PulseSum` gives the level after each change, `PulseMult` scales it, and `Threshold(p, t)` gives, again as a
pulse, where the level is `t` or more: `+1` where it reaches `t`, `-1` where it falls below. A shift plan (run by
`ExtensionTests` with the import root `corpus/logica`; the rows in any order):

```logica
# goal: Test
import examples.extensions.timeline.PulseAdd;
import examples.extensions.timeline.PulseMult;
import examples.extensions.timeline.PulseSum;
import examples.extensions.timeline.Threshold;
import examples.extensions.timeline.TimelineUnionAgg;
import examples.extensions.timeline.TimelineRender;

Shift(who: "anna", from: 8, to: 12);
Shift(who: "ben", from: 10, to: 16);
Shift(who: "cara", from: 11, to: 13);
Shift(who: "dora", from: 18, to: 22);

# Each shift is +1 at its start and -1 at its end; the sum over all shifts.
Staff() PulseAdd= [{arg: from, value: 1}, {arg: to, value: -1}] :- Shift(from:, to:);
# The hours someone is there.
Covered() TimelineUnionAgg= [{arg: from, value: to}] :- Shift(from:, to:);
# The opening hours 8 to 22 less the staff: where one is left, no one is there.
Open([{arg: 8, value: 1}, {arg: 22, value: -1}]);
Open([{arg: from, value: -1}, {arg: to, value: 1}]) :- Shift(from:, to:);
Uncovered() PulseAdd= p :- Open(p);

Test("level", TimelineRender(PulseSum(Staff())));
Test("cost", TimelineRender(PulseSum(PulseMult(Staff(), 30))));
Test("two or more", TimelineRender(Threshold(Staff(), 2)));
Test("covered", TimelineRender(Covered()));
Test("uncovered", TimelineRender(Threshold(Uncovered(), 1)));
```

```text
cost|8->30, 10->60, 11->90, 12->60, 13->30, 16->0, 18->30, 22->0
covered|8->16, 18->22
level|8->1, 10->2, 11->3, 12->2, 13->1, 16->0, 18->1, 22->0
two or more|10->1, 13->-1
uncovered|16->1, 18->-1
```

Two or more are there from 10 to 13, no one from 16 to 18. Two things to know, the reference's behaviour, kept:

- `Threshold` returns a pulse, not a timeline: `10->1, 13->-1` is the interval from 10 to 13. The extension exports no
  function that turns one into the other (its `PulseToTimeline` is internal).
- `Threshold` starts below the level: the time before the first change never counts, even for a level of 0 or less
  (`Threshold([8 -> 1, 12 -> -1], 0)` is `8->1`). "No staff" as `Threshold(PulseMult(Staff(), -1), 0)` is
  `16->1, 18->-1, 22->1`: the gap from 16 to 18 and everything after 22, but not the hours before 8. To ask within the
  opening hours, subtract the staff from them and ask for 1, as above.

`MergeKV=` adds key-value lists key by key: each row brings a list of `{arg: key, value: number}`, the group gets each
key once with the sum of its values, sorted by key, like adding sparse vectors or histograms. The reference ships no
Logica header for it, so a program declares it in two lines. The stock of shops, by region and in all (run by
`ExtensionTests` like the example above):

```logica
# goal: Stock
@Extension("mergekv");
MergeKV(a) = SqlExpr("MergeKV({a})", {a:});

Shop(name: "Zurich", region: "east", items: [{arg: "apple", value: 3}, {arg: "pear", value: 1}]);
Shop(name: "Winterthur", region: "east", items: [{arg: "apple", value: 2}, {arg: "kiwi", value: 5}]);
Shop(name: "Bern", region: "west", items: [{arg: "pear", value: 4}]);
Shop(name: "Geneva", region: "west", items: [{arg: "apple", value: 1}, {arg: "pear", value: 2}, {arg: "lemon", value: 7}]);

# The stock of each region, and of all shops.
Stock(region:, total? MergeKV= items) distinct :- Shop(region:, items:);
Stock(region: "all", total? MergeKV= items) distinct :- Shop(items:);
```

```text
all|[{'arg': apple, 'value': 6.0}, {'arg': kiwi, 'value': 5.0}, {'arg': lemon, 'value': 7.0}, {'arg': pear, 'value': 7.0}]
east|[{'arg': apple, 'value': 5.0}, {'arg': kiwi, 'value': 5.0}, {'arg': pear, 'value': 1.0}]
west|[{'arg': apple, 'value': 1.0}, {'arg': lemon, 'value': 7.0}, {'arg': pear, 'value': 6.0}]
```

The values are DOUBLE. As in the reference, each list is taken to hold a key once: two entries of one key in a list are
not added (`[a:1, a:2]` and `[b:1]` give `[a:1, a:2, b:1]`), and a group of one row is its list as it is, unsorted. The
reference's own `MergeKV` reads past the end of its second list when the first has larger keys left, which in this
example depends on the order of the rows (see the differences below); this one does not.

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
  oracle could not run them (the extensions were not installed there). It runs the reference's two programs without a
  golden file, `examples/extensions/timeline_tests/timeline_test.l` and `timeline_agg_test.l` (import root
  `examples/extensions`), in every run mode: each goal gives the value its comment names. Likewise the forward-only
  TKP program `examples/extensions/tkp_tests/tkp_graph_test.l` (import root `corpus/logica`): no pair has more than
  three proofs, so its top 3 keep them all and its probabilities are exact, those of reaching one node from another
  when each of the five edges is there with probability 0.5, counted over all 32 graphs. And it runs every
  `` ```logica `` example of this document whose first line is `# goal: P` in every run mode: its rows, in any order, are
  the `` ```text `` block after it (cells joined by `|`, as DuckDB's list mode prints them). With these, each of the
  nine timeline functions and `MergeKV=` runs in a program. A program that learns (`duckdb_tkp_hop_test.l`) is an
  error, see below.

## Differences from the reference

- `MergeKV` reads past the end of its second list when the first has keys left (an `IndexError` in Python, undefined
  in the compiled C++); the port checks each list's end first.
- `TkpProbability` of more than 62 proofs is an error (2^62 subsets); the reference would run for ever or overflow.
- A NULL element of a list, or a NULL field, is an error; the compiled C++ reads whatever the memory holds.
- The learning side of TKP (`compiler/tkp_logica.py`, `@NeuralTarget`) is not ported (neural Logica is out of scope).
  A goal that needs a predicate a `@NeuralTarget` learns is a compile error ("The goal Report needs W, learned by
  @NeuralTarget(Loss); neural Logica is not supported."): the reference's seven TKP programs that learn
  (`duckdb_tkp_learn_test`, `_grid_test`, `_hop_test`, `_grid_jax_test`, `_parity_neural_test`, `tkp_tests/tkp_k5`,
  `tkp_tests/tkp_learn_test`). Until 2026-12-15 the annotation was ignored and such a goal ran with the unlearned
  weights (`duckdb_tkp_hop_test`: a to c 0.4375, the golden after learning 0.9761).
