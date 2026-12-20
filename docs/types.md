# Types: `Logicanet.Compiler.Types`

Rung 4 of the ladder: what the reference's type inference (`type_inference/research/`, `RunTypechecker`) makes of a
program, for DuckDB. Its input is the program model (rung 3, `docs/model.md`), and optionally the column types of
tables of the database (below); its consumers are rung 5 (list literal casts, `Cast` to a record, the seeds of
recursion) and the preamble of `create type` statements. The analysis behind it is report 08
(`docs/analysis/08-types.md`); section numbers below are that report's.

## What it holds

| part | is | reference |
|---|---|---|
| `ProgramTypes.Infer(model, tables)` | types a program; throws `LogicaCompileException` with the reference's message on a type error; `tables` optionally gives the column types of tables of the database (below) | `LogicaProgram.RunTypechecker` |
| `IsTyped` | false unless the engine is DuckDB and `@Engine(..., type_checking:)` does not turn checking off | `Annotations.ShouldTypecheck` |
| `Signatures` | `PredicateSignature` of every predicate with rules (the program's, functor copies, the library's): columns in the order of the first rule's head, `Render()` as `type Q(Num, c: Bool) = Num;`; also of every table given types | `predicate_signatures`, `RenderPredicateSignature` |
| `Typings`, `TypingsOf(clause)` | `RuleTyping`: the type of every expression of one clause in one phase (`TypeOf(term)`, `TypeOf(aggregate)`); `Phase` is `Rule` outside recursion, else `Template`, `Step`, `Level` (with `Level`), `Final` (below) | `node['type']` on each typed copy of a rule |
| `Definitions`, `Preamble` | the record types of the program with their DuckDB statements, simpler types first, and the statements joined | `required_type_definitions`, `typing_preamble` |
| `LogicaType` | resolved types: `AtomType` (`Any`, `Singular`, `Sequential`, `Num`, `Str`, `Bool`, `Time`), `ListType`, `RecordType` (open or closed, fields in insertion order), `BadType` (a conflict), `MessageType` (a complete error); `Render()` is `RenderType`, `IsFullyDefined` | `reference_algebra` |
| `TypeNames` | `RecordTypeName` (`logicarecord` and the first 8 bytes of the MD5 of the rendering, modulo 10⁹), `SqlType` (`text`, `double`, `bool`, `timestamp`, a record's name, `[]`) | `RecordTypeName`, `PsqlType` |
| `TypedRuleJson.Write(typing)` | a typed clause as the reference's syntax tree in JSON, each expression with its `"type"` (used by the tests, and to inspect a typing) | `json.dumps` of a typed rule |
| `FieldKeyOrder` | the order of record fields: positions as three digits, then names, by code point | `StrIntKey` |

## How it works

**Cells** (`Cells.cs`). A type during inference is a mutable cell that holds a value or links to another cell; values
nest cells. `Unification.Unify` is the reference's `Unify` with its asymmetries (§3): ranks `Any` < `Singular` <
`Sequential` < atoms < list < open record < closed record; `Singular` with `Sequential` is `Str`; equal atoms and
unified lists stay separate cells; a list conflict is reported with its elements already bad; closed records with
different fields nest the first conflict in the second. A conflict turns both cells into `Conflict`s that are never
unified again, so the first conflict on a cell is the one reported. `TypeCopier` copies a structure keeping its
sharing: a call unifies with a copy of the callee's signature as it is at that moment, which is the whole of the
polymorphism. `Resolver` turns cells into `LogicaType`s, once, after all inference.

**Built-ins** (`Builtins.cs`). The 65 signatures of `types_of_builtins.py`, built once per process and never unified
with (every use copies); a call of a name without a signature constrains nothing.

**A clause** (`RuleShape.cs`, `RuleInference.cs`). The reference walks a rule's JSON many times, each walk acting on one
kind of dictionary, in pre-order with keys in the parser's insertion order; which conflict is found first, and which
node an error names, depend on that order (§5.4, §9.4). `RuleShape` lays a core clause out as that walk sees it: its
expression nodes (with the parser's encodings of negation, `IsNull(combine Min= 1 :- body)`, and aggregation,
`combine Agg= e :- body`, whose dictionaries walk the body before the head for a negation) and the visited
dictionaries in order, built once per clause. Variables get one cell per name and scope; an aggregation or negation
is a scope. `RuleInference.Infer` then does what `PerformInference` does: fresh cells, literals, the head and every
call and atom against a copy of its signature (`"is not a function"`, `"does not have argument"` as complete
messages), then predicate literals (`x ~ Num`), record literals (opened, given their fields, closed), `==`, field
access, list literals (`[]` is `[Singular]`), `in`, aggregations, `if`. Conditions of `if` are not constrained.

**Predicates** (`TypeInference.cs`). Clauses are typed in the reference's order: stably sorted by the "complexity" of
their predicate (0 without rules, else 1 plus the complexities of what it mentions, counted as `BigInteger`: it
counts paths), so every callee before its callers and the rules of a predicate in program order; a recursive
component has one complexity from what it mentions outside itself. After each clause its head is unified into its
predicate's signature (`UpdateTypes`): the first rule fixes the columns; rules of a predicate are unified with each
other through the signature, in both directions; a caller sees a snapshot. Then `TypeRepr("P", "f")` takes a copy of
the column's type; then everything is resolved, the record types are collected and named, and the first conflict is
looked for.

**Recursion without unfolding** (§7, §13.4). The reference types recursion after unfolding it: each recursive rule is
typed once per copy the unfolding made, each copy against the signatures of the copies it reads, which is two
applications of the rules to unknown columns, not a fixpoint. Logicanet keeps recursion whole and types each clause
of a component once per phase, against the same environments; the decisions come from rung 3's
`RecursiveComponent`:

| style | phases, in order |
|---|---|
| diamond | `Template` of every member (`P_ROne`: recursive mentions unconstrained; a helper `_MultBodyAggAux` under its own name); `Step` in the round's order, reading the portals (one `Any` per column of the member's first head); `Final` in the round's order, reading the final of a member earlier in the round, else its step |
| iterative (horizontal) | `Template`; `Level` 0 … ignition − 1 (depth for horizontal), level *i* reading level *i* − 1 and level 0 reading nil; `Final`, a copy of the last level, reading the level before it |
| vertical | `Template`; `Level` 0 … depth of the main predicate, the other members typed afresh inside each level; `Final` of the main predicate, then of the others reading it |

A helper is typed with each member that reads it, before it, in its environment (`Reader`). A level whose every rule
mentions nil (or a level proven empty) outside aggregations and predicate literals is proven empty, as the
reference's `RemoveRulesProvenToBeNil` does, and the next level reads nil from it; a member's final proven empty is the
reference's "was proven to be empty" error. Socratic recursion's final is a copy of the step. A component of depth 0
is typed as it stands, in program order. The final phase's signature is the predicate's: what every other rule sees.

**Output.** `Definitions` collect every fully defined record type of every typing in typing order, name it, and sort
the statements by the length of the type's text (a type after the types it contains). Positional fields are `colN`,
a field named `cast` is quoted. The empty record (`logicarecord893574736`) is left out: the engine's preamble creates
it. On DuckDB the four types of the library (`RecordAsJson`, `Epoch`, `Clingo`) are in every program's preamble.

## Tables with given types

A predicate without rules is a table of the database. The reference knows nothing of its columns: an atom or a call of
it constrains nothing, so its columns have only the types the rules that read them give (`Any` where they give none),
and a rule that needs more does not compile: a list literal, whose element type is printed (rung 6's "Type is needed,
but not determined for [a, b]" for two columns of a table), or a record given to `Cast`. A program that has the
table's rows as facts compiles, since the facts give the types.

`ProgramTypes.Infer(model, tables)` takes those types: each table a `PredicateSignature`, the predicate's name and its
columns in order, a `LogicaType` each (`logica_value` for a functional value: `Limit() = …` read as `Limit()`). A table
the program has rules for keeps the types of its rules. Every other one is published before any clause is typed, as
the signature its facts would have: each reader (an atom, a call, `TypeRepr`) unifies with a copy of it, nothing
unifies into it, a record keeps whether it is closed (so a field it lacks is an error), and in the order of typing it
counts 1, as a predicate of facts does. So the program is typed as the reference types it with facts of those types in
place of the table. `TableTypesTests` checks this on the corpus: every predicate made of facts (rows: no variable, no
aggregation) left out of the program and given as a table with the signature its facts had, every other signature
and every typing of every other clause, in every phase, is the one the facts gave; and on small programs, a list of
two columns, a record and a list column, a hint against a column's type (the error the facts would give), a functional
table, a table the program has rules for.

The table's signature is in `Signatures`, and rung 5's second type pass reads it where it reads a predicate's (the
published cells); the list and record types rung 6 checks and rung 7 prints come from those two passes, so they follow
without a change of their own. A column whose type is a conflict, or a table given twice, is an `ArgumentException`.
Without tables nothing changes, and only a caller that asks passes them: the incremental tests of `Logicanet.Dbsp.Tests`
give each predicate of facts they make a table the signature its facts had (`docs/dbsp.md`); the Fabricator adapter
gives none yet.

**How a host would use it** (U2, as it asks `duckdb_functions()` at bind). At bind a host has the calling database:
the tables a program reads are the predicates without rules it mentions that are not DuckDB's functions, and
`information_schema.columns` (or `DESCRIBE`) gives their columns. A column's name is its field: `col0`, `col1`, … for
positional arguments (an argument at position *i* finds `colN`), `logica_value` for a functional value, any other name
as written. A column's type maps as the function list maps return types (`DuckDbCatalog.LogicaType`: the integers,
`FLOAT`, `DOUBLE` and `DECIMAL` to `Num`, `VARCHAR` to `Str`, `BOOLEAN` to `Bool`), and beyond it `TIMESTAMP` to `Time`,
a `LIST` to a `ListType` of its element's type and a `STRUCT` to a closed `RecordType` of its fields; anything Logica has
no type for (a list of lists, `MAP`, `UNION`, `BLOB`, `DATE`) to `Any`, which leaves that column as the reference
leaves it. A table the catalog does not have stays unknown, as now.

## Choices

Report 08 §13.6 left three questions; the answers follow from the decisions in `CLAUDE.md`.

- **Error messages name the predicate**, not the reference's machinery (`P_ROne`, `P_portal`): Logicanet has no
  machinery to name (D7).
- **Only DuckDB programs are typed** (`IsTyped` is false for the other engines); the tests type all 351 programs by
  rewriting `@Engine` to DuckDB, as the dump does.
- **Columns the reference leaves `Any` stay `Any`** (D11): in `A(x) :- B(x); B(x) :- C(x); C(x) :- A(x); C(1);` the
  reference gives `A(Any)`, `B(Num)`, `C(Num)`, because the diamond types a member two applications deep and the round
  starts with `A`. This is the golden behaviour ("faithful by default") and decides what compiles; a fixpoint typing
  would be a mode of its own, with the true-fixpoint recursion.

## Deliberate differences

Defects of the reference, fixed (§14; "keep quirks, fix bugs"). Each changes the outcome only of programs that the
reference crashes on or accepts wrongly.

- **D1**: sibling aggregations get scopes of their own; the reference shares the locals of the second and later ones,
  so three `List{x :- x in [...]}` of different element types are a false type error there.
- **D2**: a conflict between fields of two records that meet is an error (`{a: (Num != Str)} and simultaneously {a:
  (Str != Num)}`); the reference overwrites it with the merged record and accepts the program.
- **D3**: the built-in table is never unified with; a predicate named like a built-in starts from a copy of the
  built-in's signature. In the reference `Greatest(a, b) = a + b` makes `==`, `<`, `Min`, `Max`, ... numeric for the
  rest of the program.
- **D4**: an aggregating head named like a built-in (`Count(x) += 1`) is typed; a combine's head is never looked up.
  The reference fails with `KeyError: 'expression'`.
- **D5**: unifying a cell with a type that contains it is a conflict, "is implied to contain itself"; the reference
  builds a cyclic type, accepts `x == {a: x}` and crashes in a caller. The copier and the resolver also stop on a cycle.
- **D8**: a conflict on a node the parser made (no text) is reported with the rule's text; the reference fails with
  `KeyError: 'expression_heritage'`.
- **D10**: the fields of two merged records keep the first record's order, then the second's new fields; the reference
  iterates a Python set, so the field named in "does not have field" depends on the hash seed. A component of depth 0
  is typed in program order (the reference's order there depends on the hash seed too).
- **D12**: a later rule with fewer fields than the first is "inconsistent" too (the reference checks one direction and
  compiles a `UNION ALL` of selects with different numbers of columns). Rules are compared with each other, not with a
  built-in's signature, so a predicate named `Num` without a value is not caught by it.
- `BadType.__str__` would assert on a positional field in "does not have field"; it prints the number here.
- **Window functions** (F6): the partition and order lists of `CumulativeSum`, `WindowMax` and the others list
  columns, so their elements are not unified with each other; the reference unifies them, which makes
  `CumulativeSum(y, [n], [n, x])` with a string `n` and a number `x` a type error, and so the corpus's
  `analytic_test.l` cannot run on DuckDB. The six functions have signatures (the reference has none, so their value is
  `Any` there): `Sum` ones a number, `Max` and `Min` ones the type of their argument. The correspondence test expects Logicanet to
  type that program where the reference reports the error (`FixedDefects.CallsAnalytic`).
- **C3** (report 09, fixed by F3 of the review, `docs/deferred.md`): in `T(a:, ..r)` the row `r` leaves out the fields
  written before it (`colN` for a positional one); the reference types it as the whole row. Its signatures, rule types
  and record definitions differ on the three corpus programs that read so (`nontrivial_restof_test.l`,
  `composite_functor_test.l`, the quirk `rec_rest_of.l`), which the correspondence test leaves out for those
  predicates and what depends on them (`FixedDefects`).

Not here yet, because they belong to rung 5: the per-rule pass after injection (`TypeInferenceForStructure`, §10)
with its defect D6, and D9 (`Cast` to a record that is not fully typed).

## How correspondence is checked

`tools/reference/dump_types.py` builds every program of both corpora that parses (351) as `LogicaProgram` does, with
every `@Engine` rewritten to DuckDB (recursion unfolded, functors expanded, the library appended, `RunTypechecker`),
and writes `artifacts/reference/types/`: the outcome and message; every signature (open and closed records told
apart); every typed rule as the parser dump writes rules, with each node's `type` (`the_type`, `rendered_type`,
`type_name`, `element_type_name`, `combine_psql_type`; the orbits `InscribeOrbits` wrote into bodies are taken out);
the library's typed rules once (`library_duckdb.json`); the definitions and the preamble; and for unfolded recursion,
every machinery rule under the member it is a copy of and the phase it belongs to, with machinery names mapped back
(`by_origin`). Its prototype and the experiments behind the schedule are in `docs/analysis/probes/types/`.

`TypesCorrespondenceTests` compares, for every program: the outcome, with the message of every type error; every
signature, by name; every typed rule outside recursion, per predicate as a multiset of JSON texts (written by
`TypedRuleJson`), and the library's; every phase of every recursive member (template, step, levels, final), as a
multiset with predicate names left out (the reference's level 0 reads `nil` where Logicanet keeps the member); the
definitions as a set, and the preamble text where there is no recursion.

The reference types 327 programs, finds 7 type errors (all with equal messages here), crashes on 5 (D4, D8, and three
before typing), fails 8 earlier and leaves 4 untyped (`type_checking: false`). 86 typed programs unfold recursion; every typed program types the library as an empty program does.
Known divergences the test names: socratic recursion (out of scope: its final rule, and one program whose unfolded
`Num` the reference checks for `distinct` against the library's); the predicates a `@NeuralTarget` learns (the
reference rewrites their rules); functor copies in programs with recursion (the reference expands functors after
unfolding and numbers the copies of its machinery with the user's, `E_f16` for `E_f1`, so copies are not compared by
name there and a member's phases must be among the reference's); and the record types of the reference's fixpoint
detection rules (`P_before`, `P_fixpoint`), which Logicanet does in the backend. Changing one recorded type in a rule,
in a phase, or the order of a signature's fields makes the tests fail with both sides shown. `TypesTests` checks the
behaviour report 08 verified (recursion, polymorphism, snapshots, `..rest`, `colN`, messages, record names, the
preamble) and each fixed defect on small programs.

```
python -X utf8 -B tools/reference/dump_types.py --logica D:/repos/logica --out artifacts/reference/types
dotnet test --project test/Logicanet.Compiler.Tests/Logicanet.Compiler.Tests.csproj
```

## Cost

Typing all 346 programs of the corpora that build a model takes about 0.2 s here once warm (343 typed as written,
10,994 typings), against 6.6 s for the reference's `RunTypechecker` (report 08 §12; the reference also walks the
copies its unfolding made). One shape per clause replaces the reference's 17 walks of every copy; the walks over a
shape's event list are cheap. Not done yet: the library's 40 rules are typed again for every program, though they type the same in
every program, and cells are objects rather than an arena.

## Known gaps

- Vertical and horizontal recursion do not occur in the corpora typed as DuckDB programs; two probes (a vertical
  component with a second member, a horizontal ring) give the reference's signatures and messages.
- A final proven empty whose name has `_` makes its readers outside the component read nil in the reference (and may
  prove them empty in turn); here they read its signature.
- The portal's signature after `TypeRepr` (the final's, copied) is not kept; rung 5 re-types the step against the
  final signatures (§10.3).
- The first error across phases follows "clauses in program order, a recursive one as its template, then the other
  phases"; only "user rules before every copy" was verified (report 08 §15).
- Errors raised during inference (inconsistent rules, `TypeRepr` of an unknown predicate) come in Logicanet's order of
  components where the reference's order of unfolded rules differs.
