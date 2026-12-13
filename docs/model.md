# The program model: `Logicanet.Compiler.Model`

Rung 3 (`docs/analysis/synthesis.md` §3, report 02 §8): what the whole program says about each predicate, read by the
rungs that compile single rules. Built from the core program (`docs/core.md`) by `ProgramModel.Build`.

## What it holds

| part | is | reference |
|---|---|---|
| `Annotations` | every annotation clause evaluated to constants (`Annotation`: name, subject, arguments, text), the flag values, and typed accessors: `Engine`, `Dataset`, `Limit`, `OrderBy`, `Ground`, `NoInject`, `With`, `OkInjection`, `CompileAsUdf` | `universe.Annotations` |
| `Predicates`, `PredicateOrder` | the defined predicates and their clauses, in program order; each predicate's clauses agree on `distinct` | `LogicaProgram.rules`, `CheckDistinctConsistency` |
| `DependencyGraph` | what each predicate mentions (`Direct`), transitively (`Closure`), its strongly connected components in dependency order, `IsRecursive` | `functors.Functors.direct_args_of`, `args_of` |
| `IsFunction(name)` | whether a call in an expression is a function (built-in or `@CompileAsUdf`) or the value of a predicate | `NamesAllocator.FunctionExists` |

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

`tools/reference/dump_model.py` runs the reference's `Annotations(rules, {})` and `Functors(rules)` on every program
of both corpora that parses (351) and writes `artifacts/reference/model/`. `ModelCorrespondenceTests` compares, for
each program, the annotations (structurally, with Python's types), `direct_args_of` and `args_of`, and the function
table. The corpora hold 884 annotations of 15 kinds; two quirk programs are rejected by the reference
(`order_by(x)` with a variable) and must be rejected with the same message.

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
- Not yet here: typed `@Recursive`, `@Iteration`, `@AttachDatabase`, `@Extension`; functor expansion (`@Make`);
  the recursion strategy (unrolling, iteration, fixpoint); the DuckDB dialect library the reference appends to every
  program. These are the next steps of rung 3.
