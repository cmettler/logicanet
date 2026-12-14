# The program model: `Logicanet.Compiler.Model`

Rung 3 (`docs/analysis/synthesis.md` §3, report 02 §8): what the whole program says about each predicate, read by the
rungs that compile single rules. Built from the core program (`docs/core.md`) by `ProgramModel.Build`.

## What it holds

| part | is | reference |
|---|---|---|
| `Program`, `Expanded`, `OriginOf(p)` | the core program as written; the program after functor expansion (below); for a copy, the predicate of the program as written it was copied from | `LogicaProgram.preparsed_rules`, `Functors.extended_rules` |
| `Annotations` | every annotation clause of the expanded program evaluated to constants (copies carry what they inherit) (`Annotation`: name, subject, arguments, text), the flag values, and typed accessors: `Engine`, `Dataset`, `Limit`, `OrderBy`, `Ground`, `NoInject`, `With`, `OkInjection`, `CompileAsUdf`, `Recursive` (`RecursionSpec`), `Iterations` (`IterationSpec`), `AttachedDatabases`, `Extensions` | `universe.Annotations` |
| `Dependencies` | for the expanded program: what each predicate mentions (`Direct`), transitively (`Closure`), its strongly connected components in dependency order, `IsRecursive`; with the orbits of `@Recursive` (below) | `functors.Functors.direct_args_of`, `args_of` after `InscribeOrbits` |
| `Recursion`, `RecursionOf(p)` | the recursive components and the reference's decisions about each (`RecursiveComponent`): members, representative, style, depth, main predicate, order of a round, what each member reads, stop, stop cadence, fixpoint detection, ignition, repetitions; copies of components carry their origin's | `Functors.RecursiveAnalysis`, the arguments `UnfoldRecursions` passes to `recursion_library` |
| `Library` | the DuckDB dialect's library (`DuckDbLibrary`: `ArgMin`, `Array`, `NaturalHash`, ...), parsed once per process and appended to the program | `duckdb_library.library`, appended in `LogicaProgram.__init__` |
| `Predicates`, `PredicateOrder` | the defined predicates and their clauses, the program's then the library's; each predicate's clauses agree on `distinct` | `LogicaProgram.rules`, `CheckDistinctConsistency` |
| `IsFunction(name)` | whether a call in an expression is a function (built-in or `@CompileAsUdf`) or the value of a predicate | `NamesAllocator.FunctionExists` |

`ProgramModel.Build` runs in the reference's order, so that a program with two faults reports the same one first:
annotations; orbits, dependency graph and recursion decisions, on the program as written; functor expansion; the
library; the predicate index and its `distinct` check; the annotations of the expanded program; its dependency graph,
with the recursion decisions carried over to copies.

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
- **Style**: **fixpoint** for `mode: "fixpoint"`, Logicanet's opt-in least fixpoint (F1, decision of 2026-12-14; the
  depth is ignored, a `stop:` is an error, and `FixpointCheck` refuses a component that is not monotone: a member not
  `distinct` except a `_MultBodyAggAux` helper, a head aggregation other than `Min=`/`Max=`, a member read under a
  negation or inside a body's aggregation; the user's guide is `docs/recursion.md`); diamond when the mode (or the
  engine's default) is diamond, neural or socratic; else iterative when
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


## Functors

`R := F(A: V)` (the parser writes it `@Make(R, F, {A: V})`) makes `R` a copy of `F` in which the predicate `A` is
replaced by `V`. `Functors` ports the reference's `MakeAll`:

- **Order.** Instructions run in name order, in passes; one waits while its functor, anything the functor depends on,
  or one of its arguments is still to be made. A pass that makes nothing is "Could not resolve Make order."
- **What is copied.** The functor's clauses, and those of every predicate it depends on that itself depends on an
  argument; a predicate that does not is shared. Every predicate name in the copies is renamed: the arguments to their
  values, the functor to `R`, a copied dependency `X` to `X_fN`, `N` counting functor calls. A dependency already
  copied by an earlier call with the same relevant arguments (`CallKey`) is reused, not copied again.
- **Annotations.** The copies inherit `@Limit`, `@OrderBy`, `@Ground`, `@NoInject` and `@Iteration` of their originals,
  renamed the same way; the arguments' annotations are not inherited.
- **Constants.** A number or string argument becomes a predicate `LogicaCompilerConstantN() = value`, numbered in
  program order, appended at the end; `true` and `false` are the numbers 1 and 0, as in Python.
- **Nil.** Then, on every program (the reference runs this pass whether or not there is a `@Make`): a predicate all of
  whose clauses mention `nil` or a predicate already proven empty, outside predicate literals and aggregation and
  negation bodies, is proven empty. Its clauses' heads become `Nullified…`, mentions of it in other rules become `nil`;
  a proven-empty predicate whose name has no `_` is an error.
- **Recursion.** The reference unfolds recursion before it expands functors, so it only ever copies the unfolded,
  non-recursive machinery, and a recursive functor is "Failed to eliminate recursion". Logicanet expands first and
  keeps recursion whole: a recursive functor is copied with its entire component, fresh (not from or into the call
  cache), so that the copy is the same recursion, even when the call has no arguments (`Again := Friends()`); a
  recursive dependency is copied whole anyway, since all its members depend on the same arguments. A component of the
  expanded program is either one of the program as written or a copy of one (`OriginOf` maps its members back
  one-to-one), and takes that component's decisions with its members renamed (`RecursionAnalysis.Carry`). A component
  that is neither, made recursive by the expansion itself (`S := P(R: U); U(x) :- S(x);`), is an error; the reference
  fails on it later, when it compiles the rule ("Recursion in this rule is too deep").

Cost: the dependency graph is rebuilt after each functor call, O(calls × program); the reference patches its maps.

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
instead of the generated text; then `RunMakes`' `MakeAll`, on the rules as written (orbits inscribed, recursion not
unfolded, as Logicanet does it), writing each resulting rule as the parser dump writes rules. It writes
`artifacts/reference/model/`, with the function table and the DuckDB library's text. `ModelCorrespondenceTests`
compares, for each program, the annotations (structurally, with Python's types), `direct_args_of` and `args_of` with
the orbits, every recursive component with every decision above, the expanded rules (raised from the core program and
written as JSON, compared as a multiset), and the function table and library text.

The corpora hold 884 annotations of 15 kinds; two quirk programs are rejected by the reference (`order_by(x)` with a
variable) and must be rejected with the same message. 91 programs are recursive, with 108 components: 74 diamond, 22
vertical, 10 iterative, 2 horizontal; one has depth 0; 12 programs have orbits; 10 diamonds have a stop, 2 detect a
fixpoint. Functor expansion runs on all 349 programs whose annotations the reference accepts: 335 expand identically
(47 of them with functor calls or constants, up to 96 copies in one program), 11 have recursive functors (the
reference rejects them here; the test checks that Logicanet's copy is a component with its origin's style, depth and
order), 3 crash the reference (an undefined functor, two programs without rules) and here give an error or nothing.
Changing one recorded value (the order of a round; the name of a copy) makes the tests fail with both sides shown.
`ModelTests` checks the styles, errors, orbits and functors on small programs whose expected values came from the
reference.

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
- Functors: the copies of one call come in program order, the made predicate's first; the reference sorts them by
  their Python text, so the clauses of a copy may be in another order (a union, so not in its results). "Bad functor
  call (aka @Make instruction)" shows the instruction's text, not the reference's Python dictionary; several bad
  arguments are listed in their written order, not in Python's set order. An undefined functor is an error here, a
  `KeyError` in the reference; an empty program is no error here, an `UnboundLocalError` there. A functor argument
  named `IsNull`, `Combine` or `Min` can not rename the names a negation or an aggregation uses implicitly here (an
  error); the reference renames them.
