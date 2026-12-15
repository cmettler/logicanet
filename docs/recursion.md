# Recursion in Logicanet: the modes of `@Recursive`

A predicate is recursive when its rules read it, directly or through other predicates; the predicates that read each
other form a **recursive component**. Logicanet computes a component as the reference Logica does, unless the program
asks for something else with `@Recursive`. This page says what each mode means, shows it on a small example with its
result, and says how DuckDB runs it, in particular which modes use **DuckDB's native recursion** (`WITH RECURSIVE`).

Every example below is run by the tests (`DocExampleTests`): the `text` block after a program is its result, one row
per line, the columns joined by `|`.

## At a glance

| you write | meaning | how DuckDB runs it | native recursion |
|---|---|---|---|
| nothing, or `@Recursive(P, N)` | **rounds**: every member recomputed from the round before, in order (later members see this round's earlier ones), at most `N` rounds (default 32), then one final pass; deeper derivations are cut off silently | a loop: by default one SQL statement that carries the state in a recursive CTE, one iteration per round; or statement by statement | no |
| `@Recursive(P, -1)` | rounds **until no member changes** | the same | no |
| `stop: S`, `stop_cadence: k` | rounds until `S` has a row, checked every `k` rounds; the round that sees it is finished and the members before the stop run once more | the same | no |
| `mode: "iterative"` | rounds over two tables per member that take turns, after a few levels computed first | the same | no |
| `mode: null` with a depth up to 20 | **unrolled**: the rules applied `N + 1` times as a chain of plain CTEs | one statement without any recursion | no |
| `mode: "fixpoint"` | the **least fixpoint**: every member a set, until nothing new is derived, no bound | DuckDB's own `WITH RECURSIVE … UNION`, semi-naive; `USING KEY` for `Min=`/`Max=` | **yes** |
| `mode: "socratic"`, `mode: "neural"` | the reference's own engines | not supported: a goal that needs such a component is a compile error | – |

The first five keep the reference's results exactly, its truncation included (the decision "faithful by default").
`mode: "fixpoint"` is Logicanet's opt-in, for programs whose rules are monotone.

## The default: rounds

Without an annotation a component on DuckDB runs at most 32 rounds. Each round recomputes every member's whole table
from the tables as they are; a member later in the round reads what earlier members computed in it. After the last
round one more application gives the result. A closure over a short cycle is complete long before 32 rounds:

```logica
# goal: Reach
Edge(1, 2); Edge(2, 3); Edge(3, 1); Edge(3, 4);
Reach(x, y) distinct :- Edge(x, y);
Reach(x, z) distinct :- Reach(x, y), Edge(y, z);
```

```text
1 | 1
1 | 2
1 | 3
1 | 4
2 | 1
2 | 2
2 | 3
2 | 4
3 | 1
3 | 2
3 | 3
3 | 4
```

## A bound of your own, and `-1`

The depth is the number of rounds. What needs more rounds is cut off without a warning, as in the reference: with one
round and the final pass, the paths of this chain reach two edges far.

```logica
# goal: Reach
Edge(1, 2); Edge(2, 3); Edge(3, 4); Edge(4, 5); Edge(5, 6);
@Recursive(Reach, 1);
Reach(x, y) distinct :- Edge(x, y);
Reach(x, z) distinct :- Reach(x, y), Edge(y, z);
```

```text
1 | 2
1 | 3
2 | 3
2 | 4
3 | 4
3 | 5
4 | 5
4 | 6
5 | 6
```

`-1` (or `∞`) runs rounds until no member changes. Any rule is allowed, aggregation and negation included. This is
also how a sum over a hierarchy of unknown depth is computed (Materialize's "aggregations over a hierarchy", with
`WITH MUTUALLY RECURSIVE`): each round adds the children's totals of the round before, until they no longer change.

```logica
# goal: Total
Parent("b", "a"); Parent("c", "a"); Parent("d", "b");
Own("a", 1); Own("b", 2); Own("c", 3); Own("d", 4);
@Recursive(Total, -1);
Total(x) += v :- Own(x, v);
Total(x) += t :- Parent(c, x), Total(c) = t;
```

```text
"a" | 10
"b" | 6
"c" | 3
"d" | 4
```

A recursion that never settles (a `Max=` around a cycle, a counter without an end) does not stop with `-1`.

## A stop predicate

`stop: S` ends the rounds once `S` has a row. `S` is pulled into the component. The round in which `S` is seen is
finished, and the members before `S` in the round run once more: the reference's overshoot, kept. With
`stop_cadence: k`, `S` is looked at every `k`-th round only. Here `Big` sees 3, and `N` still grows to 5:

```logica
# goal: N
@Recursive(N, -1, stop: Big);
N(0) distinct;
N(x + 1) distinct :- N(x);
Big() distinct :- N(x), x >= 3;
```

```text
0
1
2
3
4
5
```

## `mode: "iterative"`

The same rounds, computed over two tables per member that take turns (each round reads the table the round before
wrote), after a few levels computed once. The reference chose it for deep recursions on engines without a host loop;
on DuckDB it has to be asked for. Its results are those of its own schedule:

```logica
# goal: Reach
Edge(1, 2); Edge(2, 3); Edge(3, 1); Edge(3, 4);
@Recursive(Reach, 25, mode: "iterative");
Reach(x, y) distinct :- Edge(x, y);
Reach(x, z) distinct :- Reach(x, y), Edge(y, z);
```

```text
1 | 1
1 | 2
1 | 3
1 | 4
2 | 1
2 | 2
2 | 3
2 | 4
3 | 1
3 | 2
3 | 3
3 | 4
```

## `mode: null`: unrolled

With `mode: null` and a depth up to 20, the rules are applied `depth + 1` times (here paths of up to three edges), each application a CTE that reads the
one before: one SQL statement, no loop and no recursion. When one member cuts every cycle (the vertical style) only it
is levelled; otherwise every member advances one level at a time (the horizontal style).

```logica
# goal: Reach
Edge(1, 2); Edge(2, 3); Edge(3, 4); Edge(4, 5); Edge(5, 6);
@Recursive(Reach, 2, mode: null);
Reach(x, y) distinct :- Edge(x, y);
Reach(x, z) distinct :- Reach(x, y), Edge(y, z);
```

```text
1 | 2
1 | 3
1 | 4
2 | 3
2 | 4
2 | 5
3 | 4
3 | 5
3 | 6
4 | 5
4 | 6
5 | 6
```

## `mode: "fixpoint"`: the least fixpoint, natively

`@Recursive(P, mode: "fixpoint")` asks for the least fixpoint: every member is a set, derivation continues until
nothing new appears, and there is no bound and no final pass. The depth is ignored. It is computed by **DuckDB's own
recursion**: one `WITH RECURSIVE` CTE for the whole component, a tag column telling the members apart (mutual
recursion), base rules as its anchor, and each recursive rule evaluated **semi-naively**: only on what the iteration
before found new (a rule reading a member twice reads it once new and once whole, through `recurring`). It is the
fastest way to compute recursion in DuckDB and keeps no copy of every round.

```logica
# goal: Pairs
Edge(x, x + 1) :- x in Range(100);
@Recursive(Reach, mode: "fixpoint");
Reach(x, y) distinct :- Edge(x, y);
Reach(x, z) distinct :- Reach(x, y), Edge(y, z);
Pairs() += 1 :- Reach(x, y);
```

```text
5050
```

The same program without the annotation stops after 32 rounds and misses the longer paths:

```logica
# goal: Pairs
Edge(x, x + 1) :- x in Range(100);
Reach(x, y) distinct :- Edge(x, y);
Reach(x, z) distinct :- Reach(x, y), Edge(y, z);
Pairs() += 1 :- Reach(x, y);
```

```text
2772
```

`Min=` and `Max=` are allowed: they become DuckDB's `USING KEY (…, min(…)) UNION`, which keeps one row per key and
continues only with the keys whose value improved. A shortest distance over a cyclic road map:

```logica
# goal: Distance
Road("a", "b", 5); Road("b", "c", 1); Road("a", "c", 9); Road("c", "a", 1); Road("c", "d", 2);
@Recursive(Distance, mode: "fixpoint");
Distance("a") Min= 0;
Distance(y) Min= Distance(x) + km :- Road(x, y, km);
```

```text
"a" | 0
"b" | 5
"c" | 6
"d" | 8
```

**What qualifies.** The rules must be monotone in the members, so that semi-naive evaluation computes them:

- every member is `distinct` (a `_MultBodyAggAux` helper that only feeds its owner's `Min=`/`Max=` excepted);
- a member aggregates its head only with `Min=` or `Max=`;
- no member is read under a negation (`~`), and none inside an aggregation in a body.

Anything else is a compile error that says what and points to `-1`. `Sum=`, `Count=` or `+=` through the recursion
would be wrong natively: semi-naive evaluation would add a contribution again each time it is derived again. They
belong to `-1`, which recomputes every total each round.

```logica
# error
Parent("b", "a"); Own("a", 1); Own("b", 2);
@Recursive(Total, mode: "fixpoint");
Total(x) += v :- Own(x, v);
Total(x) += t :- Parent(c, x), Total(c) = t;
```

```text
a member may aggregate only with Min= or Max=; Total uses +=
```

A `stop:` is an error too: the least fixpoint has no rounds to stop. A recursion that derives without end (a counter
without a bound, a `Max=` around a cycle) does not stop natively either.

## How a call runs in DuckDB

Through the Fabricator adapter (`docs/fabricator.md`), `SELECT * FROM logica(…)` hands DuckDB one SELECT where it can:

| the plan | `run :=` | what DuckDB gets |
|---|---|---|
| no recursion, unrolled recursion (`mode: null`), `mode: "fixpoint"` | – | one SELECT, the native recursion inside it |
| rounds (default, `-1`, `stop:`, `"iterative"`) | `'statement'` (the default where the plan fits) | one SELECT: a recursive CTE that carries the whole state, one iteration per round (report 12) |
| rounds | `'execute'` (the fallback) | the rounds statement by statement on a connection of the adapter's own, when the statement executes; the rows stream back |
| rounds | `'bind'` | the same while the call is bound, the result handed back with `publish()` |

`CALL logica_run(…)` always runs statement by statement in the user's database, keeping `@Ground` tables.

## Which mode to choose

- Results as the reference gives them: no annotation, or a depth.
- Until nothing changes, with any rules (`Sum=`, negation, …): `@Recursive(P, -1)`.
- A closure, a reachability, a shortest or longest path, connected components, over data of any depth:
  `mode: "fixpoint"`, natively.
- A known small depth and no loop in the plan at all: `mode: null`.
