# The program model: `Logicanet.Compiler.Model`

Rung 3 (`docs/analysis/synthesis.md` §3, report 02 §8): what the whole program says about each predicate, read by the
rungs that compile single rules. Built from the core program (`docs/core.md`) by `ProgramModel.Build`.

## What it holds

| part | is | reference |
|---|---|---|
| `Annotations` | every annotation clause evaluated to constants (`Annotation`: name, subject, arguments, text), the flag values, and typed accessors: `Engine`, `Dataset`, `Limit`, `OrderBy`, `Ground`, `NoInject`, `With`, `OkInjection`, `CompileAsUdf`, `Recursive` (`RecursionSpec`), `Iterations` (`IterationSpec`), `AttachedDatabases`, `Extensions` | `universe.Annotations` |
| `Dependencies` | what each predicate mentions (`Direct`), transitively (`Closure`), its strongly connected components in dependency order, `IsRecursive`; with the orbits of `@Recursive` (below) | `functors.Functors.direct_args_of`, `args_of` after `InscribeOrbits` |
| `Recursion`, `RecursionOf(p)` | the recursive components and the reference's decisions about each (`RecursiveComponent`): members, representative, style, depth, main predicate, order of a round, what each member reads, stop, stop cadence, fixpoint detection, ignition, repetitions | `Functors.RecursiveAnalysis`, the arguments `UnfoldRecursions` passes to `recursion_library` |
| `Library` | the DuckDB dialect's library (`DuckDbLibrary`: `ArgMin`, `Array`, `NaturalHash`, ...), parsed once per process and appended to the program | `duckdb_library.library`, appended in `LogicaProgram.__init__` |
| `Predicates`, `PredicateOrder` | the defined predicates and their clauses, the program's then the library's; each predicate's clauses agree on `distinct` | `LogicaProgram.rules`, `CheckDistinctConsistency` |
| `IsFunction(name)` | whether a call in an expression is a function (built-in or `@CompileAsUdf`) or the value of a predicate | `NamesAllocator.FunctionExists` |

`ProgramModel.Build` runs in the reference's order: annotations, orbits and dependency graph, recursion, library, then
the predicate index and its `distinct` check, so that a program with two faults reports the same one first.

## Recursion

The reference decides how to evaluate each recursive component and then rewrites the program into text it parses
again (report 02 §3). Logicanet keeps the decision and leaves the evaluation to the backend (synthesis §3: the
Fixpoint node); `RecursiveComponent` is that decision, field by field:

- **Orbits.** `@Recursive(P, ..., satellites: [S], stop: T)` makes `P` mention `S` and `T`, and `S` mention `P`, so
  they fall into `P`'s component (`RecursionAnalysis.Orbits`, the reference's `InscribeOrbits`, including its
  quirk that a predicate that is both annotated and another's satellite mentions only its master, or nothing when its
  own annotation names neither satellites nor a stop).
- **Components** are the strongly connected components with a cycle, seeded by a member whose name does not contain
  `_MultBodyAggAux` (the helpers of multi-body aggregation stay in the component as members). They are listed in the
  reference's order, by their least such member.
- **Representative**: the least member with `@Recursive`, else the least member; its annotation governs the
  component. **Depth**: its depth, `-1`/`∞` → `RecursiveComponent.Unbounded` (10⁹), default 32 on DuckDB and 8
  elsewhere, `-1` for neural and socratic modes; `0` leaves the component as it is.
- **Style**: diamond when the mode (or the engine's default) is diamond, neural or socratic; else iterative when
  asked for, or when `iterative:` is not false and the depth exceeds 20; else vertical when every cycle passes through
  the representative (`IsCutOfCover`, here a depth-first search instead of the reference's path enumeration); else
  horizontal.
- **Reads**: for each visible member, the members one application of its rules reads, a helper's reads counted as
  its own. **Order** of a diamond round: main, stop, then greedily the member with the largest share of its reads
  already computed, ties by name (`DiamondOrder`). **Main** is the representative, or the least visible member when
  the representative is a helper.
- **Stop** must belong to the component (two messages, diamond and the others, as in the reference). A diamond
  without stop and bound detects its **fixpoint** on main. **Ignition** (iterative): members + 3, one more when that
  has the depth's parity, or `ignition:`; **repetitions**: `(depth + 1 - ignition) // 2 + 1` (floor division).


## Differences in method, not in result

- **Annotation arguments** are evaluated by a constant evaluator (`AnnotationEvaluator`). The reference prints them
  as JSON with its SQL translator and reads the text back with `json.loads`; the evaluator accepts what that accepts
  (numbers in JSON syntax, so `1_000`, `+1`, `.5`, `inf` are rejected; strings, booleans, `null`, lists, records,
  predicate literals, `FlagValue("name")`, a field of a record literal) and raises the reference's errors in the
  reference's order: variables, aggregation terms and negations during the walk, "Could not understand arguments of
  annotation." for anything that would not have printed as JSON. Python's types are kept: `IntegerValue` (unbounded)
  for `1`, `FloatValue` for `1.0` and `1e3`.
- **Recursion** comes from strongly connected components (Tarjan, iterative), computed once; the reference squares
  a dense matrix until it is stable. `Direct` keeps the reference's broad notion of "mentions": every predicate name
  in the syntax tree, including built-ins and the `IsNull`, `Combine`, `Min` of a negation; names that no clause
  defines have no edges, so they do not affect recursion.
- **Which calls are functions** comes from a generated table (`Model/BasisFunctions.cs`, 328 names) taken from the
  reference's `QL.BasisFunctions()`. The set does not depend on the engine: a name the DuckDB dialect alone defines
  counts as a predicate value in the reference too.

## How correspondence is checked

`tools/reference/dump_model.py` runs the reference's `Annotations(rules, {})` on every program of both corpora that
parses (351), then what `LogicaProgram.UnfoldRecursion` does: `InscribeOrbits`, `Functors(rules)` and
`UnfoldRecursions`, with the recursion library's entry points replaced by recorders, so it writes the decisions
instead of the generated text. It writes `artifacts/reference/model/`, with the function table and the DuckDB
library's text. `ModelCorrespondenceTests` compares, for each program, the annotations (structurally, with Python's
types), `direct_args_of` and `args_of` with the orbits, every recursive component with every decision above, and the
function table and library text.

The corpora hold 884 annotations of 15 kinds; two quirk programs are rejected by the reference (`order_by(x)` with a
variable) and must be rejected with the same message. 91 programs are recursive, with 108 components: 74 diamond, 22
vertical, 10 iterative, 2 horizontal; one has depth 0; 12 programs have orbits; 10 diamonds have a stop, 2 detect a
fixpoint. Changing one recorded value (the order of a round) makes the test fail with both sides shown.
`ModelTests` checks the styles, errors and orbits on small programs whose expected values came from the reference.

```
python -X utf8 -B tools/reference/dump_model.py --logica D:/repos/logica --out artifacts/reference/model
dotnet test --project test/Logicanet.Compiler.Tests/Logicanet.Compiler.Tests.csproj
```

`ModelTests` covers the typed accessors, flags (`@DefineFlag`, `@ResetFlagValue`, user flags), the error messages and
recursion on small programs.

## Known gaps

- Annotation arguments: a built-in called with the wrong number of arguments gives "Could not understand arguments
  of annotation." here, "Can not understand annotation." in the reference. Field or predicate names containing `"`,
  `\` or control characters are rejected (the reference prints them into JSON text unescaped).
- Accessors follow the reference's intent where it relies on Python accidents: `@Limit(P, true)` is an error here
  (Python counts `True` as an integer); `@Ground` evaluates the default dataset only when no table is given.
- `@Recursive` is typed: a depth, `ignition` or `stop_cadence` that is not an integer, an `iterative` that is not a
  boolean, a `stop` that is not a predicate, `satellites` that are not a list of predicates are errors here; the
  reference crashes on most of them or reads a boolean as the integer 0 or 1. Every `@Recursive` is checked, also one
  that does not govern its component.
- The recursion defaults come from the program's engine, including the user flag `logica_default_engine`; the
  reference reads `@Recursive` with no user flags and so applies DuckDB's defaults even when the flag names another
  engine (a bug, fixed).
- The neural target rewrite (`@NeuralTarget`, out of scope) is not applied before the analysis; the dump leaves it
  out too, so the 16 neural programs compare the rest.
- `@AttachDatabase` without a path is an error here; the reference builds the error and forgets to raise it, then
  fails on a missing key.
- Names compare by UTF-16 code unit (`StringComparer.Ordinal`), the reference by code point: they differ only for
  names with characters beyond the Basic Multilingual Plane next to characters from U+E000 up.
- With an undeclared user flag and a recursion error, Logicanet reports the flag, the reference the recursion error
  (it reads `@Recursive` before it reads the user's flags).
- Not yet here: functor expansion (`@Make`, `R := F(A: V)`): cloning, the call cache, inherited annotations, constant
  arguments, nil pruning. The reference expands functors after unfolding recursion, so a functor over a recursive
  predicate copies the unfolded machinery; Logicanet expands first, so a copy of a recursive component must keep its
  origin's decisions (renamed). That is the last step of rung 3.
