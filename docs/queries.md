# Conjunctive queries: `Logicanet.Compiler.Queries`

Rung 5 of the ladder: each rule as the structure the reference prints SQL from (`RuleStructure` after
`SingleRuleSql`'s passes): tables, unnestings, constraints, select, group keys, with aggregation and negation
subqueries. Its input is the program model (rung 3, `docs/model.md`) and the types (rung 4, `docs/types.md`); its
consumer is rung 6 (relational algebra with a Fixpoint node). The analysis behind it is report 09
(`docs/analysis/09-conjunctive-queries.md`); section numbers below are that report's.

## What it holds

| part | is | reference |
|---|---|---|
| `ConjunctiveQueries(model, types)` | the queries of a program, compiled on demand and memoised per (clause, phase) | `LogicaProgram.SingleRuleSql` |
| `ContextsOf(clause)` | the phases a clause is compiled in: `Rule` outside recursion, else the step, levels and final of its typings (`QueryContext`: clause, phase, level, reader) | the unfolding's copies of a rule |
| `Rule(context)` | a `RuleQuery`: the `ConjunctiveQuery`, or nil, or the error and the stage it was raised in (`extract`, `inject`, `eliminate`, `types`, `sql`, `combine`) | `SingleRuleSql` up to `AsSql` |
| `PredicateError(name)` | a predicate compiled as a whole: a single rule must not be nil, several rules must not be distinct, not all may be nil | `PredicateSql` without printing |
| `ConjunctiveQuery` | `Head`, `Distinct`, `Tables` (`QueryTable`: what it reads, the columns used in binding order), `Unnestings`, `Constraints` (in order, leftover equalities last), `Select` (`SelectColumn`: field, term, `IsAggregated`), `GroupKeys` | `RuleStructure` after elimination |
| `QueryTerm` | `QueryColumn(up, table, field)`, `QueryUnnest(up, index)`, literals, `QueryList`, `QueryCall`, `QueryRecord`, `QueryField`, `QueryIf`, `QuerySubquery` (an aggregation or negation, itself a `RuleQuery`); each with its `Type` after the second type pass | the structure's expressions with `rendered_type` |
| `RelationRef` | what a table reads: `PredicateRelation` (a predicate or an external table), `StateRelation` (a member during the loop), `FinalRelation` (a member after it), `LevelRelation`, `HelperRelation` (a multi-body aggregation's helper in a phase), `NilRelation` | the unfolding's names (`X_portal`, `X_diamond`, `X`, `X_ifr3`, `X_MultBodyAggAux_fN`, `nil`) |

No generated name appears in a query: a column is a position (table number, field), an unnesting a number, a
subquery's correlation a number of levels up. The reference's `x_N`, `t_N_P` and `# disambiguated with` names depend
on the order things were compiled in and reach only the SQL text (§3, finding 2).

## How it works

**Draft** (`Draft.cs`, `Structure.cs`). While a rule is compiled it is a mutable `Structure` of draft terms, the
reference's dictionaries: immutable `DTerm`s with variables (`DVar`), where a substitution rebuilds the nodes it
changes and keeps their identity (the reference changes its dictionaries in place). Equality is the reference's
dictionary equality (§6.3): a variable mention equals another of the same variable in the same spelling; a node the
compiler made compares by structure; a node from source carries its `type` dictionary, so it equals a node of the
same content only with the same `type_id` and type (rung 4's `RuleShape.TypeIds` numbers them as the reference does),
which makes copies of one node equal and, by coincidence, literals of two rules too. Whether a unification is
dropped or left as a WHERE equality depends on it.

**Extraction** (`Extraction.cs`). A clause is copied into a fresh draft rule with its own variables, scoped as the
reference's disambiguation scopes them (a variable first seen inside an aggregation or negation is the combine's own).
Then `ExtractRuleStructure`: predicate values become variables and conjuncts (`InlinePredicateValues`, keys sorted,
body before head, children first); the head becomes the select list (an empty head is `atom: "yes"`); a select
variable gets a fresh variable; conjuncts become tables (each argument a column variable unified with it), conditions,
unifications, unnestings (`x in l` as `x == ValueOfUnnested(u)`). A combine is decorated before it is extracted
(`MagicalEntangle(e, v)` and `v in [0]`, `dialects.py:342-409`).

**Injection.** A table whose predicate has exactly one rule, not `distinct`, without `@OrderBy`, `@Limit`, `@Ground`,
`@NoInject` or `@With`, is replaced by that rule's structure (extracted afresh and eliminated without destructuring);
its columns become unifications with the callee's select, `*` with a record of it. Passes repeat until nothing is
injected. A function-like predicate (`F(x) = x + 1`) has no structure of its own: compiled alone it is "Found no way
to assign variables" (§0.3), which is why rung 5 compiles on demand.

**Elimination** (`Structure.Eliminate`). The reference's sequential substitution, literally: pass after pass, a user
variable takes the other side of its first unification that does not contain it, a made variable only an expression of
columns, unnestings and outer variables; records are destructured. What is left becomes WHERE equalities, in order;
they are part of the meaning (a leftover `r = {a: r.a}` filters NULL records, §6.4). The errors and their messages
are the reference's.

**Recursion** (`ConjunctiveQueries.Resolve`, §11.5). One query per (clause, phase), with no other special case: what a
member's atom reads depends on the phase.

| phase | a member atom reads | injected |
|---|---|---|
| step (diamond) | `State(a)` | no |
| final (diamond) | `Final(a)` if `a` is earlier in the round, else `State(a)` | `Final(a)` by the usual rule |
| level *i* (iterative, horizontal) | `Level(a, i − 1)`; nil at level 0 and where that level is proven empty | no |
| final (iterative, horizontal) | the level below the last | no (the final is grounded) |
| outside the component | `Final(a)` | in the diamond style by the usual rule |

A helper of a multi-body aggregation reads `Helper(h, phase)`, never injected. A combine's atoms are read in the phase
of the clause it is written in, also after that clause was injected into another. A rule that reads nil is nil (it
contributes no row); a subquery that reads nil is an empty subquery. Templates and the reference's portal and fixpoint
rules are not queries here: they are the reference's loop machinery, which rung 6 replaces.

**Subqueries.** An aggregation or negation is compiled when the query is closed, in the order the printer reaches it
(select, unnestings, constraints), with the enclosing structure as its outer scope: an outer variable is a column of
an enclosing query, the correlation. A variable bound to an aggregation and used *n* times gives *n* subqueries, as in
the reference (§7.2). A combine inside a `~` constraint is not compiled (the reference never prints those).

**The second type pass** (`StructureTyping.cs`, report 08 §10). For a typed program the closed structure is typed
again as the reference's `TypeInferenceForStructure` does: an atom per table against the signature the table has in
the rule's phase (a step reads the portal, which is the final's signature; a diamond's final reads the step's; a level
the level's; a helper its instance's), the select list, the unnestings, the constraints; then each node is unified
with the type it had before, made open. Rung 4 keeps every instance's signature for this. A combine's own pass starts
from the types the enclosing pass gave its nodes. This is what gives an injected list literal its element type.

## Choices

Report 09 §16 asked six questions; these are the answers taken, following the decisions in `CLAUDE.md`.

1. **Correspondence is structural at rung 5** (the canonical structure of §15.4) and on results at rung 7; Logicanet
   does not reproduce the reference's aliases, CTE names or the FROM order of independent unnestings, which follow
   its allocator. "Faithful by default" is about results; the user confirmed this reading on 2026-12-14
   (`CLAUDE.md`, Decisions).
2. **`..rest` after other fields** (`T(a:, ..r)`, C3) is the row without those fields; the reference prints BigQuery's
   `SELECT AS STRUCT … EXCEPT`, which DuckDB does not have. First rejected with a message; built by the review of the
   deferred items (F3, `docs/deferred.md`): the column of the row carries the fields left out (`QueryColumn.Except`),
   an injected predicate gives its head's record without them, and rung 7 prints `t.* EXCLUDE (…)` or, as a value,
   `struct_pack(*COLUMNS(t.* EXCLUDE (…)))`. Reading a predicate whose head has `..rest` of its own this way cannot be
   injected and is an error that asks for `@NoInject`.
3. **C1 is fixed** (below).
4. **A nested conjunction inside a negation or aggregation is flattened** (C7).
5. **Aggregation subqueries are kept per use**; sharing them is an optimisation for rung 6, off in faithful mode.
6. **Types are compared on every node.**

## Deliberate differences

Defects of report 09 §17, fixed ("keep quirks, fix bugs"):

- **C1**: a record destructuring counts as progress of elimination; in the reference it does not (`global done`), so
  `Bad(y) :- y == x + 1, T(q, s), {a: x} == F(q)` fails while the same body in another order compiles. No corpus rule
  changes.
- **C2**: no name-based aliases, so a predicate named like a numbered alias (`t_0_T`) cannot collide with one.
- **C3**: `..rest` after other fields is the row without them (choice 2); rung 4 types it so too (the reference types
  it as the whole row).
- **C5**: the variables in "While compiling predicate P there was found no way to assign variables: …" are sorted.
- **C7**: a nested conjunction inside a negation or aggregation is flattened.
- The "too deep" error for runaway injection or nesting of subqueries is raised after 1,000 injection passes or 64
  levels of subqueries; the reference reaches it through Python's recursion limit.

Kept: C4 (`x in Container(…)` stays the constraint `In`, which rung 7 rejects), C8 (nil inside an aggregation is a
NULL aggregate), C9 (a typed program keeps `3 == 3` as a constraint). C11 (`@OrderBy(P, "col0", "DESC")` taken for a
column) belongs to rung 6, where `@OrderBy` is printed.

## How correspondence is checked

`tools/reference/dump_cq.py` (from the prototype in `docs/analysis/probes/cq/`) builds every program of both corpora
that parses, typed as a DuckDB program, and compiles every rule of every predicate by itself with the reference's
own `SingleRuleSql`, its printer replaced by a writer of the canonical structure (§15.4): positions instead of names,
`"t"` the second pass's type on every node; plus each predicate's outcome as a whole, the library's predicates once
(`library_duckdb.json`), and for unfolded recursion the map from the machinery's names to (member, phase). It writes
`artifacts/reference/cq/` (29 MiB, 3.5 minutes): 5,324 rules, 4,723 structures, 17 nil, 579 elimination errors, 3
type errors and 2 errors in a subquery.

`QueriesCorrespondenceTests` compares, for every program, every predicate outside recursion rule by rule (structure,
types, error and its stage), its outcome as a whole, and for every recursive member and helper every phase (step,
final, levels) as a multiset with the reference's machinery names mapped to Logicanet's relations; and the library.
Known divergences it names: socratic recursion, neural recursion and neural targets (out of scope: the reference
rewrites or grounds what they read); functor copies in a program with recursion (the reference numbers them
differently, so tables are compared by the predicate a copy copies, and a member's phases by inclusion); the
predicates that read `..rest` after other fields and those that depend on them (C3 fixed, `FixedDefects`); the
`@OrderBy` columns check (rung 6). In flat recursion the reference's final and last level
read one copy of a helper, which its dump names after the final; the test maps Logicanet's last-level helper to that
name. Swapping two constraints, changing a column, a table or one type in the reference's file makes the test fail
with both sides shown. `QueriesTests` checks injection, the messages, the fixed defects, recursion per phase, nil and
the second type pass on small programs.

```
python -X utf8 -B tools/reference/dump_cq.py --logica D:/repos/logica --out artifacts/reference/cq
dotnet test --project test/Logicanet.Compiler.Tests/Logicanet.Compiler.Tests.csproj
```

## Cost

Compiling every rule of every program of the corpora that builds a model (343 as written, 12,361 rule queries)
takes about 0.45 s once warm; the reference's dump spends 177 s compiling the same rules (report 09 §14). Elimination
is still the reference's algorithm: each substitution rebuilds every term that mentions the variable, and each pass
compares every unification's sides. The report's better data structure (a binding table read through a resolver)
can replace it under the same oracle.

## Known gaps

- Vertical and horizontal recursion do not occur in the corpora typed as DuckDB. Their tables follow §11.5, except
  that in the vertical style only the representative is levelled: the other members (helpers included) are computed
  inside each level from the representative's level below, and their finals read the finals (the reference's
  `C_recursive_head` copies, report 02 §3.2; found by F4 of the review). Ten probe programs check both styles on
  results (`docs/sql.md`). A vertical component's final is not injected, where the reference injects a single-rule
  member into each level: the rows are the same.
- A final proven empty whose name has `_` is read as nil by the reference outside its component; here it is read as
  the final (as in rung 4).
- Error locations: the reference raises with the rule's text; so does Logicanet, but a second-pass type error on a
  column of an injected table has no location in either.
