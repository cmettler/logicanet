# The core program: `Logicanet.Compiler.Core`

Rung 2 of the representation ladder (`docs/analysis/synthesis.md` §3, report 02 §8). The parser's tree is the
reference's tree: negation, implication and aggregation arrive in the reference's encodings, and a body element is
just "a proposition". The core program says what each thing is. Everything downstream (program model, types,
conjunctive queries, relational algebra) reads the core program, not the syntax tree.

## Vocabulary

| core | is | from the syntax tree |
|---|---|---|
| `CoreProgram` | the clauses in the parser's order | `ParsedFile.Rules` |
| `Clause` | a rule; an annotation if its predicate starts with `@` (`IsAnnotation`) | `Rule` |
| `Body` | a conjunction of goals | `ConjunctionProposition` |
| `Arguments`, `Argument` | arguments of an atom, call or head; fields of a record | `Record`, `FieldValue` |
| `Aggregate` | a head aggregation `n? += x`, `F(k) Max= v` | `Aggregation` |
| `AtomGoal` | a predicate read as a table | `PredicateProposition`, name not a condition |
| `ConstraintGoal` | a condition: `<= < > >= != && \|\| ! IsNull Like Constraint is` `is not ~` | `PredicateProposition` with one of those names (`rule_translate.py:592-596`) |
| `NotGoal` | `~P`; `A => B` is `~(A, ~B)` | `IsNull(combine Min= 1 :- P)` as a proposition |
| `UnifyGoal` | `a == b`, and the concise combine `x Op= (t :- b)` | `UnificationProposition` |
| `InGoal` | `x in list` | `InclusionProposition` |
| `AndGoal`, `OrGoal` | a nested conjunction or a disjunction: only inside aggregation and negation bodies, where the reference cannot compile them | `ConjunctionProposition`, `DisjunctionProposition` |
| `VariableTerm`, `NumberTerm`, `StringTerm`, `BoolTerm`, `NullTerm`, `ListTerm`, `PredicateTerm` | variables and literals | `VariableExpression`, `LiteralExpression` |
| `CallTerm` | an operator, a built-in function, or a predicate's value: the program model decides which | `CallExpression` |
| `RecordTerm`, `SubscriptTerm`, `IfTerm` | `{a: 1}`, `r.a`, `if … then … else …` | `RecordExpression`, `SubscriptExpression`, `ImplicationExpression` |
| `AggregateTerm` | `combine Op= t :- b`, `x Op= (t :- b)`, `Op{t :- b}` | `CombineExpression` |
| `NotTerm` | `~P` used as a value | `IsNull(combine Min= 1 :- P)` as an expression |

Every node keeps the source text of the syntax node it came from (`Heritage`, `Text`, `FullText`), null where the
parser synthesised it.

## Recovering negation exactly

The parser writes `~P` as `IsNull(0: combine)` where the combine is the distinct rule
`Combine(logica_value? Min= 1) :- P` carrying the negation's text. That combine and its literal `1` are the only
nodes the parser creates without source text. So `CoreLowering` recognises exactly the parser's negations: an
`IsNull(Min{1 :- P})` written by the user has text and stays a `ConstraintGoal` over an `AggregateTerm`. The two
mean the same, but only the parser's form is the language's `~`, and later rungs may lower `NotGoal` to an anti
join where the reference uses a correlated scalar subquery.

## Conservation

`CoreRaising` turns a core program back into the reference's encodings. For every program of both corpora (the
304 parsing files of the Logica checkout and 47 of the quirk corpus), raising the lowering gives the parser's tree
again, compared as the reference's JSON byte for byte (`CoreConservationTests`). The same tests check that no
aggregate without source text survives lowering (every negation was recovered) and that the corpora exercise every
kind of goal and term: 57 `NotGoal`, 21 `NotTerm`, 281 `AggregateTerm`, 2 `OrGoal`, 2,266 atoms, 299 conditions.

## Not here

Deliberately left to the program model (rung 3), which knows the whole program and the function table:

- which `CallTerm`s are built-ins and which are predicate values (the reference's `InlinePredicateValues` turns the
  latter into atoms with a fresh variable);
- what annotations mean (`@Engine`, `@Ground`, `@Recursive`, `@OrderBy`, …), as typed records;
- functor expansion (`@Make`), recursion analysis, the dialect library, dependency graph and strata.

`AndGoal` and `OrGoal` are kept so that conservation holds; the conjunctive-query rung rejects them with the
reference's message.
