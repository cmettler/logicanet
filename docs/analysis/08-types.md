# 08 — Logica type inference, analysis for the Logicanet C# port

Source: `D:\repos\logica` at `dd47d3089332cceaec2168a5497b08e6386d307a`; line numbers are from that commit (the
checkout has CRLF line ends; lines are as `cat -n` counts them). Files are cited by name: `infer.py`,
`reference_algebra.py`, `types_of_builtins.py` are in `type_inference/research/`; `universe.py`, `functors.py`,
`expr_translate.py`, `rule_translate.py`, `dialects.py`, `neural_logica.py` in `compiler/`; `recursion_library.py`
in `compiler/dialect_libraries/`; `parse.py` in `parser_py/`. A line range without a file continues the file
named last before it.
Reference runs: Python 3.12.12, `python -X utf8 -B`, importing `parser_py.parse` and `compiler.universe` directly
(`logica.py` does not start on Windows). Probe scripts, small programs and outputs: `probes/types/`
(`progs/`, `out/`); the report cites them by file name. Written in the session scratchpad and copied here; the
large outputs (`corpus_*.json`, `recursion_*.json`, `tc_dump.json` and the 34 MiB prototype oracle
`out/dump_duckdb/`) were not copied: the scripts regenerate them.

This is the specification for rung 4 (Types) of Logicanet. It does not repeat report 03 §5 (which modules are
production, what DuckDB compilation needs types for) or report 02 §1 (B13, C3f: where the two hooks sit); it goes
below them.

Legend: **[V]** verified by running the reference (the probe is named in the brackets); **[R]** read from source
only.

## 0. Findings that shape the port

1. **The algorithm is one pass of destructive unification per rule, with no fixpoint anywhere.** Predicates are
   typed callees first; a call unifies with a **copy** of the callee's signature as it is at that moment
   (`infer.py:202-208`, `298-330`). Types flow between the rules of one predicate through shared signature
   cells, and from callee to caller through copies. Nothing flows from caller to callee. (§5, §6)
2. **Recursive predicates are typed by typing each of their rules several times**, once per copy the unfolding
   made, each copy against the signatures of the copies it reads. For the DuckDB default (diamond) that is three
   typings: `P_ROne` (recursive calls unconstrained), `P_diamond` (recursive calls see columns of type `Any`),
   `P` (recursive calls see `P_diamond`, or `P` of a member earlier in the round). The signature of the original
   `P` is therefore *two applications* of its rules to `Any`, not a fixpoint. (§7)
3. **So the reference leaves columns `Any` that a fixpoint would type.** `A(x) :- B(x); B(x) :- C(x);
   C(x) :- A(x); C(1);` gives `A(Any)`, `B(Num)`, `C(Num)` **[V]**; the corpus has it once its sqlite programs
   are typed as DuckDB programs (`rec_small_cycle_test.l`, `rec_cycle_test.l`). The seed of `A`'s table is then
   `NULL AS col0` **[V]**. (§7.3)
4. **One pass with shared signature cells inside a component does *not* reproduce the reference.** It differs in
   three ways: it types more (finding 3), it rejects programs the reference accepts (a hidden conflict two
   rounds away; a column of unknown type used once as a number and once as a string), and it is monomorphic
   where the reference copies. Measured on the corpora in §7.5.
5. **Typing each rule of a component once per "phase", against a fixed schedule of signature environments,
   reproduces the reference exactly without unfolding.** Implemented as an experiment on top of the reference's
   own unifier and compared with the unfolded result on both corpora: every predicate signature and every
   expression type of every copy agree, for all recursive programs that are in scope (§7.5). This is the
   recommended design (§13.4).
6. **A second pass runs on every compiled rule after injection** (`TypeInferenceForStructure`). It is not
   redundant: it is what gives list literals of injected predicates their element type, and it is what makes
   the iterated copy of a recursive rule compile at all, because by then the portal's signature has been
   resolved to `P`'s **[V]**. It can also raise type errors the whole-program pass did not. (§10)
7. **For DuckDB only four things read types**: the element type of a list literal (`[..]::t[]`), the type name
   in `Cast`/`TryCast` to a record, the `TypeRepr` seed literal, and the `@OrderBy` column check; plus the
   preamble of `create type` statements. (§8.6)
8. **Twelve defects** were found and verified, among them: a scoping leak between sibling aggregations, a field
   conflict between two records that is silently accepted, a user predicate named like a built-in corrupting
   every comparison in the program, and three results that depend on `PYTHONHASHSEED`. (§14)
9. **Cost is tree walks, not unification**: about 17 full walks of every rule and of every copy of every rule;
   6,393 `Unify` calls against 432,929 `Walk` calls on the heaviest program. (§12)

---

## 1. Where it sits

### 1.1 Modules

| module | on the compile path | holds |
|---|---|---|
| `type_inference/research/infer.py` (858 lines) | yes (`compiler/universe.py:40`) | the walk, the engine, the per-rule pass, the error checker, the type collector, the preamble |
| `type_inference/research/reference_algebra.py` (415) | yes (`infer.py:22`; also `neural_logica.py:74`, `socratic_logica.py:46`) | cells, type values, `Unify`, rendering, copying |
| `type_inference/research/types_of_builtins.py` (293) | yes (`infer.py:23`) | signatures of 65 built-ins |
| `type_inference/research/algebra.py` (134) | **no**: nothing imports it | an earlier value-based `Intersect` without cells |
| `type_inference/research/meta_types.py` (118) | **no**: only its own test imports it | an experiment |
| `type_inference/*.py` outside `research/` | no (report 03 §5.1) | legacy checker, schema retrieval |

[R] by `grep` over the checkout for imports.

### 1.2 Order in `LogicaProgram.__init__`

`compiler/universe.py:598-686`:

1. `UnfoldRecursion(rules)` (`608`, `731-757`): recursion is rewritten into non-recursive machinery (§7.1).
2. `RunMakes` (`637`, `822-828`): functor expansion; it also instantiates the machinery, which the unfolding
   expressed as `@Make` instructions.
3. The dialect library is parsed and appended (`640-642`).
4. `CheckDistinctConsistency`, annotations of the extended program (`663-666`).
5. **`RunTypechecker()`** if `annotations.ShouldTypecheck()` (`674-675`, `805-820`):
   `TypesInferenceEngine(rules, dialect=Engine()).InferTypes()`, then `TypeErrorChecker(rules).CheckForError('raise')`,
   then `predicate_signatures`, `required_type_definitions`, `typing_preamble` are stored.
6. Later, per compiled rule: `TypeInferenceForStructure` in `SingleRuleSql` (`1292-1302`), §10.

`rules` in step 5 is `[r for _, r in self.rules]` (`811`): user rules as rewritten by the unfolding, then the
machinery's rules, then functor copies, then the library, in that order. The engine sorts a **copy** of this
list for inference (`infer.py:158`); the error checker walks the list in its original order (`universe.py:816`).

### 1.3 When it runs

`ShouldTypecheck` (`universe.py:372-384`): on by default for `psql`, `duckdb`, `clickhouse` (`369-370`); the
first `@Engine` annotation's `type_checking:` argument overrides it either way. The default engine is `duckdb`
(`universe.py:168-171`). On the two corpora, as written: 231 programs typed, 106 not (engines sqlite, bigquery,
presto, trino), 3 type errors, 5 crashes (2 inside the checker: D4 and D8 of §14; 3 before it), 6 errors before
it **[V: `corpus_types.py --mode native`]**. With every `@Engine` rewritten to `"duckdb"`: 327 typed, 7 type
errors, 5 crashes, 8 earlier errors, 4 with `type_checking: false` **[V: `--mode duckdb`]**.

`logica.py <file> infer_types` (`logica.py:322-332`) runs the engine on the parsed rules directly, with no
unfolding, no functors and no library. It is not what compilation does; `dump_types.py --raw` reproduces it.

---

## 2. Data model

### 2.1 Cells

`TypeReference` (`reference_algebra.py:85-124`) is a mutable cell with one field, `target`: either another
`TypeReference` (a link) or a type value. `Target()` follows links to the value (`92-96`). There is no rank or
size on cells; `Unify` points only the two cells it was given at the ends of their chains (`236-239`). `TypeReference.To(x)` wraps a
value in a new cell and returns a cell unchanged (`102-106`). `CloseRecord()` replaces the record at the end of
the chain by a `ClosedRecord` with the same fields, and does nothing on a `BadType` (`117-124`).

Type values nest cells: a list is a Python list of one element, a record a dict from field to element, where an
element is a cell or (in built-in signatures and after concretisation) a bare value.

### 2.2 Values

| value | Python | meaning | `Rank` (`196-221`) |
|---|---|---|---|
| bad | `BadType`, a 2-tuple `(mine, other)` (`40-83`) | a conflict; never unified again | −1 |
| `Any` | `'Any'` | nothing known | 0 |
| `Singular` | `'Singular'` | not a list (an element of a list) | 1 |
| `Sequential` | `'Sequential'` | a string or a list (an operand of `++`) | 2 |
| `Num`, `Str`, `Bool`, `Time` | the strings | atoms | 3, 4, 5, 6 |
| list | `[element]` | exactly one element type | 7 |
| open record | `OpenRecord(dict)` (`26-30`) | has at least these fields | 8 |
| closed record | `ClosedRecord(dict)` (`33-37`) | has exactly these fields | 9 |

Field keys are `str` for named fields and `int` for positional ones (`0`, `1`, …; the parser's `field` values),
plus `'*'` for a `..rest` argument and `'logica_value'` for the value of a functional predicate.

There is no integer/float distinction, no null type (`null` is `Any`), no type variable other than a cell
holding `Any`, `Singular` or `Sequential`, and no function type (a predicate literal is `Any`, §5.3).

`IsFullyDefined(t)` (`177-193`): false for `Any`, `Singular`, `Sequential` and bad types; true for atoms; for
lists and records (open or closed) when every part is. The empty record is fully defined.

### 2.3 Concretisation and rendering

- `VeryConcreteType(t)` (`155-174`) replaces every cell by its value, recursively, keeping the record class and
  the dict's insertion order. A cell met again on its own path becomes `BadType(('...', '...'))` (`157-158`):
  the only cycle handling in the module.
- `RenderType(t)` (`134-144`) **[V: `record_names.py`]**:
  - a string renders as itself (`Any`, `Singular`, `Sequential`, `Num`, `Str`, `Bool`, `Time`);
  - a list as `[` element `]`;
  - a record as `{` `k: v` joined by `, ` `}`, fields sorted by `StrIntKey` (`126-132`): a `str` key sorts as
    itself, an `int` key as `'%03d' % k`, compared as Python strings (code points). So `0, 1, 2, 10` come first
    (as `000 … 010`), then upper case, `_`, lower case. An `int` key is *printed* as its decimal (`0: Num`).
    **Open and closed records render the same.** The empty record is `{}`;
  - a bad type as `(a != b)`.

---

## 3. Unification

`Unify(a, b)` (`reference_algebra.py:228-334`). Follow both chains to their last cells `a`, `b`; point the two
given cells straight at them; if they are the same cell, stop. If either value is bad, **do nothing**
(`247-248`). Order the pair so that `Rank(a) ≤ Rank(b)` (`250-252`). Then:

| lower-ranked `a` | `b` | effect | lines |
|---|---|---|---|
| `Any` | anything | `a → b` (link) | `254-256` |
| `Singular` | list | **conflict** | `259-263` |
| `Singular` | `Sequential` | `a → b`, and `b` becomes **`Str`** | `264-267` |
| `Singular` | anything else | `a → b` | `268-269` |
| `Sequential` | `Str`, `Sequential`, list | `a → b` | `272-274` |
| `Sequential` | `Num`, `Bool`, `Time`, record | conflict | `275-279` |
| atom | the same atom | nothing; the cells stay **separate** | `281-283` |
| atom | anything else | conflict | `284-288` |
| list | list | unify the two elements (each wrapped in a new cell if bare); if the **first** list's element is now bad, conflict; else each cell gets a new list holding its own element cell; the list cells are **not** linked | `290-304` |
| list | record | conflict | `305-309` |
| open | open | merge (below), result open | `312-314` |
| open | closed | if the open record's fields ⊆ the closed one's: merge, result closed; else conflict | `315-322` |
| closed | closed | if the field sets are equal: merge, result closed; else conflict, assigned one after the other | `326-332` |

**Conflict** means `a.target, b.target = BadType((a.target, b.target)), BadType((b.target, a.target))`: each cell
holds "(what I was, what the other was)" (`224-225`). Only these two cells (and whatever already links to them)
become bad. A cell later unified with a bad cell is left as it was, not even linked **[V: `unify_table.py`]**.

**Merge** (`UnifyFriendlyRecords`, `337-353`): for each field of either record, a new `Any` cell is unified with
that field in `a` and in `b`; `a` and `b` then both point to **one new cell** holding the merged record. The
fields are visited in the iteration order of a Python `set` (`342`), which also becomes the insertion order of
the merged dict (§11).

Derived operations:

- `UnifyListElement(list, element)` (`356-360`): `Unify(element, Singular)`, then `Unify(list, [element])`.
- `UnifyRecordField(record, name, value)` (`363-366`): `Unify(record, OpenRecord({name: value}))`.

The whole table, both argument orders, generated by running `Unify`: `probes/unify_table.py` **[V]**. Quirks it
shows, all **[V]**:

| quirk | example |
|---|---|
| direction: `Unify(a, b)` of two `Any` cells makes `a` point to `b` | matters only for which cell survives |
| equal atoms and unified lists stay separate cells | harmless: nothing can change them |
| `Singular` with `Sequential` is `Str` | `y == x ++ x, x in [1, 2]` → "Variable x is implied to be Str and simultaneously Num" **[V: `e8_concat_singular.l`]** |
| a list conflict is reported with the elements already bad | `x == [1], x == ["a"]` → "is implied to be [(Num != Str)] and simultaneously [(Str != Num)]" **[V: `u3_list_mismatch.l`]** |
| lists: only the first list's element is tested for badness | `Unify([bad], [Num])` makes both lists bad; `Unify([Num], [bad])` changes nothing |
| **a field conflict inside a merge is not an error of the record** | `337-353`: lines `349-350` mark `a` and `b` bad, lines `352-353` overwrite that with the merged record, whose field is bad. No expression node may own that field cell, and then nothing reports it. `P({a: 1}); Q({a: "s"}); R() :- P(r), Q(r);` is accepted; `r` has type `{a: (Num != Str)}` **[V: `s3_record_field_error_swallowed.l`]** |
| closed/closed with different fields: the second cell's error nests the first | `b` reads "is implied to be {b: Str} and simultaneously ({a: Num} != {b: Str})" |
| **no occurs check** | `T(x) :- x == {a: x};` is accepted with signature `T({a: {a: (... != ...)}})` **[V: `u1_cyclic_record.l`]**; a caller of `T` then dies in `CopyTypeReference` with `RecursionError` **[V: `u2_cyclic_caller.l`]** |
| a closed record absorbs an open one, also when the open one is a *literal with fewer fields* | §5.4, record literals |

---

## 4. Built-in signatures

`TypesOfBultins()` (`types_of_builtins.py:22-293`) returns a fresh table on every call: name → field → cell
(`289-293` wrap every field value in a new cell). 65 names **[V: `builtin_table.py`]**:

| names | signature |
|---|---|
| `Aggr` `Min` `Max` `ValueOfUnnested` `AnyValue` `1` | `(x) = x` |
| `==` `~` `>` `<` `<=` `>=` | `(left: x, right: x) = Bool` |
| `=` | `(left: x, right: x) = x` |
| `++` | `(left: s, right: s) = s`, `s` one `Sequential` cell |
| `+` `*` `^` `%` `/` | `(left: Num, right: Num) = Num` |
| `-` | `(Num, left: Num, right: Num) = Num` (field `0` for the unary form) |
| `Num` `Agg+` `Sum` `Avg` `Abs` `Sin` `Cos` `Log` `Exp` `Sqrt` `Floor` | `(Num) = Num` |
| `Str` | `(Str) = Str` |
| `Time` `CurrentTimestamp` | `() = Time` |
| `List` `Set` | `(e) = [e]`, `e` one `Singular` cell |
| `->` | `(left: x, right: y) = {arg: x, value: y}` (closed) |
| `ArgMin` `ArgMax` | `({arg: u, value: y}) = u` (closed) |
| `ArgMinK` `ArgMaxK` | `({arg: e, value: y}, Num) = [e]` |
| `Array` | `({arg: x, value: e}) = [e]` |
| `ArrayConcat` | `([e], [e]) = [e]` |
| `Element` | `([e], Num) = e` |
| `Range` | `(Num) = [Num]` |
| `Size` | `([Singular]) = Num` |
| `Length` `Fingerprint` | `(Str) = Num` |
| `Substr` | `(Str, Num, Num) = Str` |
| `Split` | `(Str, Str) = [Str]` |
| `RecordAsJson` | `({...}) = Str` (an open record without fields) |
| `!` | `(Bool) = Bool` |
| `\|\|` `&&` | `(left: Bool, right: Bool) = Bool` |
| `IsNull` | `(Any) = Bool` |
| `ToString` | `(Any) = Str` |
| `Join` | `(Any, Any) = Str` |
| `ToInt64` `ToFloat64` `Count` | `(Any) = Num` |
| `Format` | `(Str, Any ×6) = Str` |
| `MagicalEntangle` | `(x, Any) = x` |
| `Least` `Greatest` | `(x ×8) = x` |
| `Coalesce` | `(x ×4) = x` |

Notes:

- `x`, `y`, `u`, `e`, `s` are cells created once at the top of the function (`23-30`) and reused: **`x` is one
  cell shared by 19 built-ins**. Inside one signature the sharing is the polymorphism (`left` and `right` of
  `==` have one type). Between built-ins it is an accident that is invisible as long as every use copies (§5.2),
  and a defect when something unifies with the table's own cells (§14, D3).
- A `!=` is not in the table; `1 != "a"` is accepted **[V: `w5_not_equal.l`]**. Neither are `Lower`, `Upper`, `Like`, `SqlExpr`, `Cast`,
  `Agg++`, `StringAgg`, `DateAddDay`, …: a call of a name that has no signature has type `Any` and constrains no
  argument **[V: `w4_unknown_function.l`, `a1_aggregations.l`]**.
- The table is the *initial content of the predicate signature table* (`infer.py:159`): built-ins and user
  predicates live in one dictionary and are looked up the same way.
- The DuckDB library defines 11 predicates whose names are in the table (`->`, `=`, `ArgMin`, `ArgMax`,
  `ArgMinK`, `ArgMaxK`, `Array`, `Fingerprint`, `Num`, `RecordAsJson`, `Str`). Their rules are typed and their
  heads unified with the built-in cells, but the rules add no constraint: after the library is typed, the texts
  of all 65 signatures and the sharing between their fields are unchanged **[V: `builtins_after_library.py`]**.
  A port can keep the table immutable and still type the library rules.

---

## 5. The walk over one rule

`TypeInferenceForRule(rule, signatures).PerformInference()` (`infer.py:264-276`) is four steps: `InitTypes`,
`MindPodLiterals`, `MindBuiltinFieldTypes`, `IterateInference`. Each is one or more complete traversals of the
rule's JSON by `Walk` (`113-122`): pre-order, a dictionary's keys in **insertion order**, never into a `'type'`
key. `IterateInference` (`501-509`) does not iterate: it is eight walks in a fixed order.

**What is an expression.** Types live in `node['type'] = {'the_type': cell, 'type_id': n}`. A node gets one when
it is a variable, or when `ExpressionsIterator` (`93-110`) yields it from its parent: the value of a key
`expression`, `left_hand_side`, `right_hand_side`, `condition`, `consequence`, `otherwise`; the elements of
`constraints` (structures only, §10); `record` when it is the record of a field access (it has no
`field_value`); the elements of a list literal; `element` and `list` of an inclusion. In the parser's tree that
covers every expression: field values of heads, calls, atoms and record literals; the call under an
`aggregation` (`{'aggregation': {'expression': call}}`); both sides of `==`; the parts of `if`.

### 5.1 Variables and their scope

`WalkInitializingVariables` (`665-695`), then `ActInitializingTypes` (`283-288`).

- Every node with a `variable` key gets `node['type'] = type_of_variable[name]`: **the same dictionary object**
  for all occurrences of a name in a scope (`674-680`). Later writes to it (`rendered_type`, …) are therefore
  shared too.
- Scope: the rule is walked without entering `combine` nodes; they are collected (`683-686`). Then each
  collected combine is walked the same way, recursively (`687-695`). A name already seen outside is the same
  variable inside; a name first seen in a combine is local to it. A negation is a combine
  (`IsNull(Combine Min= 1 :- …)`, `parser_py/parse.py:1120-1140`), so the same rule holds for it.
- **Defect D1 (scope leak between sibling aggregations)** `infer.py:691-694`: the outer table is saved once
  (`backed_up_types`, a copy) and "restored" after each combine by assigning that same object. The first combine
  writes its locals into the original table; from the second combine on, locals are written into the backup
  itself and are still there for the third. So siblings 1 and 2 are separate, and siblings 2, 3, 4, … share
  their local names. `T(a, b, c) :- a = List{x :- x in [1]}, b = List{x :- x in ["s"]}, c = List{x :- x in [true]};`
  → "Variable x is implied to be Str and simultaneously Bool"; with two aggregations it types as
  `T([Num], [Str])` **[V: `s1_combine_scope_leak.l`, `s1b_combine_scope_two.l`]**.
- All other expression nodes get a fresh `Any` cell (`286-288`). `type_id` numbers the cells of one rule in the
  order they are created (variables first); nothing reads it.

### 5.2 Calls: instilling a signature

`ActMindingBuiltinFieldTypes` (`297-387`), one walk. Three kinds of node are looked up in the signature table,
each only **if the name is in the table at that moment** (`373`, `379`, `385`):

| node | looked-up name | value position |
|---|---|---|
| an expression `{'call': …}` | the called name | the expression itself |
| a body atom `{'predicate': …}` | the predicate | none |
| a rule or a combine (`'head' in node`) | the head's predicate (`Combine` for a combine) | none |

`InstillTypes` (`298-368`) makes **one `TypeStructureCopier` per node** (`300`) and unifies with copies:

- The copier copies cell by cell, memoised by the identity of each cell (`reference_algebra.py:368-395`), so
  cells shared inside the signature stay shared inside the copy, and two call sites never share anything. This
  is the whole of the polymorphism: `Same(x, x) :- Ext(x); R(a, b) :- Same(a, b), a == 1;` gives `R(Num, Num)`,
  and `P(x) :- Ext(x); Q() :- P(a), P(b), a + 1 == 2, b ++ "s" == "t";` is accepted
  **[V: `x2_any_polymorphism.l`]**.
- Value position (`infer.py:302-319`): unify the expression with the copy of `logica_value`. If the signature has none,
  the expression's cell becomes a bad type carrying a complete message: *"Predicate P is not a function, but was
  called as such."* **[V: `s9_not_a_function.l`]**.
- Each argument `field: expr` (`321-368`), by the first rule that applies:
  1. a positional field `n` missing from the signature, when the signature has `col<n>`: use `col<n>` (`323-326`)
     **[V: `w6_col_names.l`: `P(col0: 1, col1: "s"); Q(x, y) :- P(x, y);` gives `Q(Num, Str)`]**;
  2. the field is in the signature: unify the argument with the copy of that field (`327-330`);
  3. the field is `'*'` (the caller wrote `..r`): unify the argument with a copy of a **closed record of all the
     signature's fields**, `logica_value` and the fields named beside `..r` included (`331-335`)
     **[V: `w1_rest.l`: `A(r) :- Q(x, ..r)` with `Q(Num, Str, c: Bool) = Num` gives `{0: Num, 1: Str, c: Bool, logica_value: Num}`]**;
  4. the signature has `'*'` (the callee's head is `P(..r)`): look the field up in the copy of that record with
     `UnifyRecordField`; a bad result is the error below (`336-354`) **[V: `w1_rest.l`, `w2_rest_missing.l`]**;
  5. otherwise the argument's cell becomes a bad type with the message *"Predicate P does not have argument f, but
     it was addressed."* (`355-368`) **[V: `s10_no_argument.l`, `s10b_no_argument_positional.l`: the positional
     case prints the number, "argument 1"]**.
- Fields of the signature the call does not mention are not checked: there is no arity check.
- For a head the lookup succeeds from the predicate's second rule on (and always for a library predicate named
  like a built-in). It unifies the head with a *copy* of the signature so far; `UpdateTypes` then unifies with
  the real cells (§6.2). The copy step only decides where an error lands: `T(1); T("a");` reports the second
  rule, and the first rule's literal stays `Num` **[V: `e1_num_str.l`]**.
- **Defect D4**: lines `329`, `334`, `340` read `fv['value']['expression']`. A head field that aggregates has
  `fv['value']['aggregation']` instead, so a head lookup of an aggregating rule raises `KeyError: 'expression'`.
  The parser folds a multi-rule aggregating predicate into one aggregating rule, which hides this, but it is
  reached by an aggregating predicate named like a built-in, `Count(x) += 1 :- T(x);`, and, once a program
  defines a predicate named `Combine`, by every aggregation in the program
  **[V: `s6_agg_named_builtin.l`, `s6b_user_combine.l`; in the corpus: `Quirks/head_aggregating_value.l`]**.

### 5.3 What each node kind contributes

| node (parser shape) | contribution | where |
|---|---|---|
| number, string, boolean literal | `Num`, `Str`, `Bool` | `125-133` |
| `null` | nothing (`Any`) | — |
| predicate literal `Num`, `Str`, `Bool`, `Time` | that type (this is how `x ~ Num` works: `~` is `(left: x, right: x)`) | `423-428` |
| any other predicate literal | nothing (`Any`) | — |
| variable | the cell of its scope (§5.1) | `665-695` |
| call of a name with a signature | §5.2 | `370-375` |
| call of any other name (`SqlExpr`, `Lower`, an undefined or not yet typed predicate) | nothing | `373` |
| predicate value `F(x)` in an expression | a call like any other: arguments from `F`'s signature, the expression from its `logica_value` | `302-307` |
| body atom `P(…)` | §5.2 without a value | `377-381` |
| operators (`+`, `==` inside an expression, `&&`, `->`, `++`, unary `-`, …) | calls of the built-in of that name | §4 |
| conjunct `a == b` (`{'unification': …}`) | `Unify(left, right)` | `393-397` |
| conjunct `a = b`, `a < b`, `a ~ T`, … (`{'predicate': {'predicate_name': '=' …}}`) | a body atom of the built-in | §4 |
| field access `r.f` | `UnifyRecordField(r, f, this)`: `r` is an open record with `f` | `399-405` |
| record literal `{a: x, …}` | unify with an empty open record; `UnifyRecordField` per field; then **close** the record at the end of the chain | `407-421` |
| list literal `[a, b]` | `UnifyListElement(this, e)` per element, then once more with a fresh `Any` (the `for … else`): so `[]` is `[Singular]` | `430-438` |
| inclusion `x in l` | `UnifyListElement(l, x)` | `440-446` |
| aggregation expression `Agg{e :- body}` (`combine`) | unify the combine with the type of its head's aggregating call (`Sum(e)` etc.) | `448-457` |
| negation `~P(x)` | a body atom `IsNull(combine)` whose combine is `Min= 1`: the combine is `Num`, `IsNull`'s argument is `Any`; the atoms inside are typed as body atoms, in the rule's scope (§5.1) | parser; `448-457` |
| `if c then a else b` | unify the expression with every consequence and with `otherwise`; **conditions are not constrained** | `459-469` |
| head field `f: e` | §6.2 | `170-199` |
| head field `f? Agg= e`, `P(..) Agg= e`, `+=` | the field's type is the type of the call `Agg(e)` (`Agg+` for `+=`); the aggregated expression is its argument 0 | `187`, §4 |
| `distinct`, `@OrderBy`/`@Limit` denotations, `couldbe`/`cantbe` | nothing | — |
| `TypeRepr("P", "f")` | nothing in the rule's own inference; resolved after all predicates are typed (§6.4) | `471-499` |

Verified shapes and results: `probes/out/shapes.txt` (a rule with every construct), `q1_unify_kinds.l`,
`a1_aggregations.l` (`Min`, `Max`, `Count`, `Avg`, `List`, `Set`, `ArgMin`, `ArgMax`, `Array`, `AnyValue`,
`ArgMaxK` type as the table says; `++=` and `StringAgg=` are `Any`), `e6_if_condition.l` (`if 1 then "a" else "b"`
is accepted: the error the file reports is the next rule's), `e7_concat.l` (`C(x, y, z) :- z == x ++ y` gives
three `Sequential` columns).

### 5.4 Order inside the rule, and what depends on it

The fixed order is: variables; fresh cells; literals; calls and atoms (§5.2); then typing predicate literals,
record literals, `==` conjuncts, field accesses, list literals, inclusions, combines, `if` (`501-509`). Since
every step only unifies cells, the order matters only where unification is not order-independent:

- **Records are closed before anything unifies with them, except signatures.** Calls are instilled first, so a
  record literal passed to a predicate whose column is a closed record meets that record while still `Any`,
  takes its type, and is then "closed" with fields it does not have: `P({a: 1, b: "x"}); Q() :- P({a: 2});` is
  accepted and the literal `{a: 2}` has type `{a: Num, b: Str}` **[V: `s2_record_missing_field.l`]**. Everywhere
  else a literal is closed first and a missing or extra field is a conflict
  **[V: `s4c_literal_literal_mismatch.l`]**.
- **The first conflict wins.** A bad cell is never unified again, so which of several conflicting constraints
  on one cell is reported depends on the order above.

---

## 6. Predicates

### 6.1 Order of predicates

`TypesInferenceEngine.__init__` (`153-162`):

- `BuildDependencies` (`235-248`): for each rule, every `predicate_name` anywhere in it (calls, atoms, predicate
  literals, annotations' arguments, the `satellites` that `InscribeOrbits` wrote), minus the head's own name;
  united over the rules of a head. Annotation rules (`@Ground`, `@Make`, …) are "predicates" here.
- `BuildComplexities` (`250-261`): `complexity(p) = 0` if no rule defines `p`, else `1 + Σ complexity(d)` over
  its dependencies, memoised, with the value 1 standing in for a predicate met again while it is being computed.
  It counts paths, so it can grow exponentially; the largest on the corpora is 29 bits
  **[V: `complexity_bits.py`]**. Python integers do not overflow; a port needs `BigInteger` or another order
  (§13.3).
- The rules are **stably sorted by the complexity of their head** (`158`).

Without cycles a caller's complexity is strictly greater than each callee's, so *all rules of a callee are typed
before any rule of a caller*, and rules of one predicate keep their program order. That is the only property of
the order the results depend on (apart from the defects of §14). With cycles (a component left in the program
by `@Recursive(P, 0)`) the stand-in value makes the order depend on the iteration order of a Python set (§11).

### 6.2 The loop, and how a signature is formed

`InferTypes` (`202-208`): for each rule in that order, skipping heads that start with `@`:
`PerformInference()` (§5), then `UpdateTypes(rule)` (`170-199`):

1. If the head's predicate has no signature yet, create one: **a fresh `Any` cell per field of this rule's head**
   (`174-179`). The first rule in inference order fixes the set of fields.
2. For each head field, take the type of its expression (or of the aggregating call) and unify **the signature's
   own cell** with it (`181-199`).
3. A head field that the signature lacks raises at once (not through the checker):
   *"Predicate P has inconcistent rules, some include field f while others do not."* (`189-196`). The converse
   is not checked: a later rule with **fewer** fields is accepted
   **[V: `s8_inconsistent_rules.l`, `s8b_fewer_fields.l`]**.

Consequences:

- **Rules of one predicate are unified with each other** through the signature cells, in both directions: a
  later rule's type reaches the variables of an earlier rule. `T(x, [x]) :- Ext(x); T(1, l) :- l == [];` types
  the first rule's `x` as `Num` and `[x]` as `[Num]` **[V: `a2_flow_back.l`]**.
- **A caller gets a snapshot.** Nothing a caller does reaches the callee or another caller:
  `L([]); M(x) :- L(x), x == [1];` gives `L([Singular])` and `M([Num])`, and compiling `L` fails with "Type is
  needed, but not determined for []" **[V: `x4_empty_list.l`]**.
- **There is no iteration**: each rule is inferred exactly once (per copy).

### 6.3 Predicates without rules, and the library

- A predicate no rule defines (an external table, `nil`, an `_RZero` nobody bound) is not in the table: its
  atoms and calls constrain nothing, each use independently, and nothing is checked (no "does not have
  argument", no "is not a function") **[V: `x1_external.l`: `A(x, y) :- Ext(x, y), x == 1; B(x, y) :- Ext(x, y),
  x == "s";` gives `A(Num, Any)`, `B(Str, Any)`]**. Nothing is read from the database.
- The user's only tool is a hint: `x ~ Num`, `x ~ [Str]`, `x ~ {a: Num, b: [Time]}` **[V: `q1_unify_kinds.l`]**.
- Library predicates are ordinary rules appended to the program (`universe.py:640-642`) and typed like any
  others, sorted among the user's predicates by complexity. Their signatures in an empty program:
  `probes/dump_types.py --library`.

### 6.4 After the loop

`InferTypes` (`infer.py:210-219`):

1. **`TypeRepr`** (`211-215`, `471-499`), one more walk of every rule: for each call
   `TypeRepr("P", "f")`, the field is read as an integer if it parses as one, or after a `col` prefix
   (`"col0"` → `0`); an unknown predicate or field raises `TypeErrorCaughtException` directly (*"TypeRepr
   references unknown predicate P."*, *"TypeRepr references unknown field f of predicate P."*, without the
   "Type analysis" frame **[V: `w7_typerepr_unknown.l`, `w8_typerepr_field.l`]**); else the expression is unified
   with a copy of `P`'s field. This runs after every predicate is typed, so a `TypeRepr`
   never influences any other rule's inference: only the expression itself and, when it is a head field, the
   signature it is linked to (§7.2).
2. **Concretisation** (`217-218`, `228-232`): `the_type` of every node becomes a plain value.
3. **Collection** (`219`, `164-168`): §8.

---

## 7. Recursion

### 7.1 What the checker sees

`UnfoldRecursions` (`compiler/functors.py:644-707`) rewrites each recursive component before anything is typed.
Styles and when they arise are in report 02 §3 and `docs/model.md`; on DuckDB the default is **diamond**, and
`mode: "iterative"` gives **iterative**; **vertical** and **horizontal** arise only for other engines. `C` is the
component ("cover"), `V` its members without the `_MultBodyAggAux` helpers, `reads(p)` the members of `V` that
`p`'s rules mention, a helper's mentions counted as its reader's (`functors.py:515-527`).

**Diamond** (`functors.py:502-585`, `recursion_library.py:150-282`):

| what | text | typed as |
|---|---|---|
| template | every rule of `p ∈ V` with head `p_ROne` and every mention of `c ∈ V` replaced by `c_RZero`; helper rules keep their head | `p_ROne`: recursive calls name `c_RZero`, which nothing defines |
| portal | `p_portal(f: TypeRepr("p", "f"), …) :- 1 = 0;` with the fields of the head of the **first** rule of `p` (`functors.py:567-572`, `recursion_library.py:129-147`) | all columns `Any` until §6.4 step 1 |
| step | `p_diamond := p_ROne(a_RZero: a_portal, …)` for `a ∈ reads(p)` | a copy of `p`'s rules (and of its helpers, as `h_fN`) reading the portals |
| final | `p := p_ROne(a_RZero: a, …)` if `a` is before `p` in the round's order, else `a_RZero: a_diamond` (`recursion_library.py:247-253`) | a copy reading `a` or `a_diamond` |
| fixpoint detection (unbounded, no stop) | `main_before(..r) :- main_portal(..r);` `main_fixpoint() :- Array{…main_before…} == Array{…main_diamond…};` | ordinary rules |

**Iterative** (`functors.py:456-499`, `recursion_library.py:285-365`): `p_ifr<i> := p_ROne(a_RZero: a_ifr<i-1>)`
for `i` below the ignition count, `a_RZero: nil` at `i = 0`; `p := p_ifr<last>()`. **Horizontal**
(`recursion_library.py:64-101`): the same with `_fr<i>` for `i = 0 … depth`. **Vertical** (`functors.py:588-636`,
`recursion_library.py:19-62`): the main predicate's rules become `P_recursive_head` reading `P_recursive`; every
other member `c` becomes `c_recursive_head`; `P_r0 := P_recursive_head(P_recursive: nil)`,
`P_r<i+1> := P_recursive_head(P_recursive: P_r<i>)`, `P := P_r<depth>()`, `c := c_recursive_head(P_recursive: P)`.

A functor call copies the applicant's rules and those of everything it depends on that depends on an argument
(`functors.py:388-454`), so the helpers and, in the vertical style, the other members are copied per instance.
`P := P_r<depth>()` and `p := p_ifr<last>()` have no arguments and copy only the applicant's own rules, which
still read the level below.

`nil`: a predicate all of whose rules mention `nil` (or a predicate already proven empty) outside aggregations
and predicate literals has its heads renamed `Nullified…` and its mentions replaced by `nil`
(`functors.py:709-765`). For typing, `nil` is a predicate without rules.

### 7.2 How the machinery is typed, as a formula

No special case exists in the checker: the machinery is typed by §5 and §6 in complexity order, which here is
a dependency order. Write `F_p(env)` for "type the rules of `p` (and the helpers it reads) by §5–§6.2, where a
mention of member `a` is looked up in the signature `env(a)`", and `⊥` for "no signature" (no constraint, no
check). Then, by reading §7.1 against §6:

| style | signatures |
|---|---|
| diamond | `T_p = F_p(⊥)` (`p_ROne`); `Π_p` = one `Any` per field of the first rule's head (`p_portal`); `D_p = F_p(a ↦ Π_a)` (`p_diamond`); in the round's order `S_p = F_p(a ↦ S_a if a is before p, else D_a)` (`p`). Afterwards `Π_p := copy(S_p)` by `TypeRepr` |
| iterative | `L⁰_p = F_p(⊥)`, `Lⁱ_p = F_p(a ↦ Lⁱ⁻¹_a)` for `i < ignition`; `S_p = F_p(a ↦ L^{ignition−2}_a)`, the same as the last level |
| horizontal | the same with levels `0 … depth` |
| vertical | `L⁰ = F_P(P ↦ ⊥)`, `Lⁱ = F_P(P ↦ Lⁱ⁻¹)` for `i ≤ depth`, the other members typed afresh inside each level against the same environment; `S_P` = the last level; `S_c = F_c(P ↦ S_P)` |

`S_p` is the signature of the original predicate name, the one every rule outside the component sees.

Differences between `Π` and `⊥`: a portal has the fields of one head, so a recursive call that names another
field, or uses a predicate without value as a function, is an error against the portal and silent against `⊥`.
The messages name the machinery: *"Predicate P_portal does not have argument b, but it was addressed."*,
*"Predicate P_portal is not a function, but was called as such."*, *"Predicate P_ROne has inconcistent rules,
some include field b while others do not."* **[V: `re2_no_argument_recursive.l`, `re3_not_function_recursive.l`,
`re1_inconsistent_recursive.l`]**.

A level whose instance is proven empty is read as `nil` by the next level, so its signature is not used:
`A_ifr1` reads `nil` instead of `NullifiedB_ifr0(Num)` in **[V: `r14_iterative_nil.l`]**. This only delays types
by a level; with at least four levels no case was found where it changes `S`.

### 7.3 What the reference infers for the original names

All **[V]**, by `probes/dump_types.py` on the named program (DuckDB, diamond unless said).

| program | reference | a fixpoint would give |
|---|---|---|
| `tc.l`: `TC(x, y) :- E(x, y); TC(x, y) :- TC(x, z), E(z, y);` | `TC(Num, Num)` (also `TC_ROne`, `TC_portal`, `TC_diamond`) | same |
| `r2_min_path.l`: `D(x) Min= 0 :- x == "a"; D(y) Min= D(x) + w :- E(x, y, w);` | `D(Str) = Num` | same |
| `r3_counter.l`: `N() = 0; N() = N() + 1 :- N() < 10;` | `N() = Num` | same |
| `r4_mutual.l`: `Even(0); Even(n + 1) :- Odd(n), …; Odd(n + 1) :- Even(n), …;` | `Even(Num)`, `Odd(Num)` | same |
| `r5_records_lists.l`: `Path(x, y, {hops: 1, via: [x]}) :- E(x, y); Path(x, z, {hops: p.hops + 1, via: ArrayConcat(p.via, [y])}) :- Path(x, y, p), E(y, z), …;` | `Path(Str, Str, {hops: Num, via: [Str]})` | same |
| `r6_two_steps.l`: `P(null, "s"); P(y, x) :- P(x, y);` | `P(Str, Str)` | same |
| `r1_ring3.l`: `A(x) :- B(x); B(x) :- C(x); C(x) :- A(x); C(1);` (order `A, C, B`) | **`A(Any)`**, `B(Num)`, `C(Num)`; `A_diamond(Any)`, `B_diamond(Any)`, `C_diamond(Num)` | `A(Num)` |
| `r7_three_steps.l`: `P(null, null, "s"); P(c, a, b) :- P(a, b, c);` | **`P(Str, Any, Str)`** | `P(Str, Str, Str)` |
| `r8_four_steps.l`: four columns rotating | **`P(Str, Any, Any, Str)`** | all `Str` |
| `r9_hidden_error.l`: the same and `Q(b + 1) :- P(a, b, c, d);` | accepted, `Q(Num)` | type error |
| `r10_any_poly.l`: `P(x) :- Ext(x); P(x) :- P(a), P(b), a + 1 == 2, b ++ "s" == "t", Ext(x);` | accepted, `P(Any)` | accepted by a fixpoint with copies; **rejected** with shared cells |
| `r11_iterative.l`: the ring with `@Recursive(A, 10, mode: "iterative")` (7 levels) | `A(Num)`, `B(Num)`, `C(Num)` | same |
| `r13_vertical_psql.l`, `r12_horizontal_psql.l` (psql, depth 3) | all `Num` | same |

The ring shows the mechanism: `A_diamond` and `B_diamond` read portals (`Any`); `A` is first in the round and
reads `B_diamond`: `Any`. `C` reads `A` and has the fact: `Num`. `B` reads `C`: `Num`. The round's order
(`DiamondOrder`) therefore decides which members get the type. Observable consequences of `A(Any)`:

- the portal's seed is `CREATE OR REPLACE TABLE logica_home.A_portal AS SELECT NULL AS col0 …` instead of
  `0 AS col0` **[V: `r1_ring3.l --pred A`]**;
- a rule that needs `A`'s column type does not compile: `L([x]) :- A(x)` is "Type is needed, but not
  determined for [x]" **[V: `r16_ring_list.l --pred L`]**;
- a conflict on that column is not found (`r9`).

In the corpus: `integration_tests/rec_small_cycle_test.l` (`A(Any)`, and its `Test(Any)`) and
`integration_tests/rec_cycle_test.l` (`A(Any)`), both sqlite programs, when typed as DuckDB programs; as
written, `integration_tests/socratic/rec_small_cycle_test.l` **[V: `shared_scc.py --corpus`, §7.5]**.

### 7.4 The copies of one rule have different types

For 107 predicates with a diamond in the corpora (63 programs, socratic ones excluded, every engine rewritten to
DuckDB) **[V: `phase_differences.py`, `out/phase_differences_duckdb.txt`]**:

| compared | equal | different |
|---|---|---|
| signature of `P_ROne` and of `P_diamond` | 107 | 0 |
| signature of `P_diamond` and of `P` | 97 | 10 |
| expression types of the rules of `P_ROne` and of `P_diamond` | 106 | 1 |
| expression types of the rules of `P_diamond` and of `P` | 93 | 14 |

So a port that keeps one typing per rule must say which one. §10.3 shows that the reference itself re-types the
step copy when it compiles it.

### 7.5 The experiment: typing without unfolding

`probes/recursion_experiment.py` builds the program the way Logicanet's rung 3 holds it (recursion whole,
functors expanded by the reference's `MakeAll`, library appended), takes the reference's *decisions* (style,
depth, cover, order of a round, ignition) and types it in three ways with the reference's own
`TypeInferenceForRule`, `UpdateTypes` and `Unify`:

- **RAW**: `TypesInferenceEngine` unchanged. What the reference's algorithm does when nobody unfolds.
- **SHARED**: components in dependency order; inside a recursive component every member's signature cells exist
  before the first rule is typed, and a mention of a member unifies with those cells instead of a copy
  (`probes/shared_scc.py`). One pass of destructive unification, the question asked.
- **PHASES**: each rule of a component typed once per instance of §7.1, against the environment of §7.2
  (`Schedule` in the script, about 120 lines, nothing taken from `functors.py` or `recursion_library.py`).

Compared with the reference: the signatures of all predicates of the program as written (and of made
predicates); for PHASES also, name by name, the signature of every instance the reference has (`P_ROne`,
`P_diamond`, `P_ifr3`, …) and the types of every expression node of its rules, as a multiset of rules.

Results, every `@Engine` rewritten to `"duckdb"` (351 programs)
**[V: `out/recursion_duckdb.txt`, `out/shared_scc_duckdb.txt`]**:

Of the 351 programs, 322 enter the comparison: 247 without recursion and 75 with. (Left out: 11 with a
recursive functor, see below; 5 on which the reference crashes; 9 it rejects before typing; 4 with
`type_checking: false`.)

| variant | 247 programs without recursion | 75 programs with recursion |
|---|---|---|
| RAW | 240 same, 7 type errors in both | 63 same, **12 different** |
| SHARED in the reference's order (`recursion_experiment.py`) | 240 same, 7 type errors in both | 71 same, **4 different** |
| SHARED in component order (`shared_scc.py`) | — | 72 same, **3 different**: `rec_small_cycle_test.l` (`A`, `Test`: `Any` against `Num`), `rec_cycle_test.l` (`A`: `Any` against `Str`), `socratic/rec_small_cycle_test.l` (`A`, `B`, `Test`) |
| PHASES | 240 same, 7 type errors in both | **60 same, 0 different**; 14 skipped (socratic), 1 skipped (depth 0) |

For PHASES "same" includes the instances: in the 60 recursive programs, 62 diamond and 5 iterative components,
3,232 predicate instances compared by name (signature and the type of every expression node); over all 300
programs 14,636.

As written (the programs whose engine type-checks) **[V: `out/recursion_native.txt`, `out/shared_scc_native.txt`]**:

Of the 351 programs, 106 are not typed and 225 enter the comparison: 162 without recursion and 63 with.

| variant | 162 programs without recursion | 63 programs with recursion |
|---|---|---|
| RAW | 159 same, 3 type errors in both | 57 same, **6 different** |
| SHARED in the reference's order | 159 same, 3 type errors in both | 62 same, **1 different** |
| SHARED in component order | — | 62 same, **1 different**: `socratic/rec_small_cycle_test.l` |
| PHASES | 159 same, 3 type errors in both | **48 same, 0 different**; 14 skipped (socratic), 1 skipped (depth 0) |

The 48 hold 41 diamond, 7 iterative, 4 vertical and 1 horizontal components (psql programs keep their own
styles here), 2,590 instances. The two cycle tests are sqlite programs, not typed as written: among the
programs the reference types by itself, only the socratic one shows the difference of §7.3.

Reading:

- **PHASES reproduces the reference**: no difference in any signature, any instance or any expression type.
  What it does not cover is listed as skipped: socratic recursion (its final `P` is a copy rule
  `P(…) :- P_diamond(…)`, `recursion_library.py:233-246`; out of scope), a component of depth 0 (not unfolded,
  §11), and the 11 programs with a recursive functor, where the reference's `MakeAll` cannot expand the program
  as written ("Failed to eliminate recursion", `functors.py:286-295`) so the experiment has no input; Logicanet
  has (`docs/model.md`, Functors). For those the schedule is the origin's with the names of the copy, by §7.1.
- **SHARED differs** exactly where §7.3 predicts, and on small probes it also rejects accepted programs
  (`r9`, `r10`: "shared fails, REF does not").
- **RAW differs more**, and in both directions: with a multi-body aggregation the helper and the predicate form
  a cycle, the complexity order breaks, and a caller is typed before the callee (`D(Any) = Any` for
  `r2_min_path.l`).

### 7.6 What not unfolding changes for the port

| in the reference | in Logicanet |
|---|---|
| the typed program contains 3 (diamond) to depth+2 copies of each recursive rule, under generated names | one rule; the copies are *typings* of it, keyed by (rule, phase) |
| order of inference: complexity | components in dependency order; inside a component the schedule of §7.2 |
| `predicate_signature` has `P_ROne`, `P_portal`, `P_diamond`, `P_ifrN`, `X_fN` | only the phases a consumer needs need a name: `S_p` (everyone outside; the seed), `D_p` and `S_p` as environments of the final typing, `Π`→`S` for the step's second pass (§10.3) |
| the seed's column types come from `TypeRepr` | `SqlLiteralForType(S_p.f)` (§8.6) on the Fixpoint node's `Init` |
| error messages name `P_ROne`, `P_portal` | a choice: reproduce the names (a table per style) or say `P` and document it (§13.6) |
| the first error in program order is found in the template copy, where recursive calls are unconstrained | check the phases in the same order: all template typings and plain rules in program order, then the rest (§9.3) |
| record types of every copy reach the preamble | collect definitions from every phase's typing |
| a component of depth 0 is typed as it stands, order by hash seed | pick the deterministic variant (§11) |

---

## 8. Output

### 8.1 Fields written onto nodes

`node['type']` is a dictionary. For variables it is one object per variable and scope (§5.1).

| field | written by | value | DuckDB |
|---|---|---|---|
| `the_type` | `ActInitializingTypes` / `WalkInitializingVariables`; replaced by `ConcretizeTypes` (`infer.py:228-232`) | first a cell, finally a plain value (§2.3) with open/closed kept as the dict's class | always |
| `type_id` | the same | cell number in creation order within the rule | always; nobody reads it |
| `rendered_type` | `ActPopulatingTypeMap` (`748`) | `RenderType(the_type)` | always |
| `type_name` | `757` | only if the type is a record (open or closed) and fully defined: `logicarecord<n>` (§8.2) | yes |
| `element_type_name` | `758-763` | only if the type is a list and fully defined: `PsqlType(element)` (§8.3) | yes |
| `combine_psql_type` | `749-750` | only on combine nodes with a fully defined type: `PsqlType(type)` | written; read only for PostgreSQL |
| `remembered_type` (on the node, beside `type`) | `ActRememberingTypes` (`139-141`) | JSON text of `the_type`; only on nodes of a compiled structure (§10) | per-rule pass only |

`type_name` for ClickHouse is a `Tuple(…)` text instead (`714-741`, `754-755`, `760-761`); not DuckDB.

### 8.2 Record type names

`RecordTypeName(rendered)` (`697-701`) **[V: `record_names.py`]**:

```
n = int(md5(rendered.encode('utf-8')).hexdigest()[:16], 16) % 1_000_000_000
name = 'logicarecord' + str(n)          # no zero padding
```

`rendered` is §2.3's text of the record type: the first 16 hex digits of the MD5 (its first 8 bytes, big-endian,
as an unsigned 64-bit number) modulo 10⁹. `{}` → `logicarecord893574736`, `{a: Num, b: Str}` →
`logicarecord897399178`, `{é: Num}` → `logicarecord993913275`. Open and closed records with the same fields
have the same name.

### 8.3 SQL type names

`PsqlType(t)` (`775-791`) with dialect `duckdb`: `Str` → `text`, `Num` → `double` (`numeric` for the other
dialects), `Bool` → `bool`, `Time` → `timestamp`, a record → its `logicarecord<n>`, a list → element + `[]`. It
asserts on anything else; it is only called on fully defined types.

### 8.4 Definitions and the preamble

`TypeCollector.CollectTypes` (`765-773`) walks all rules **in the engine's sorted order**:

- `type_map[rendered] = the_type` for every typed node (`746-747`): a dict keyed by rendering, so its order is the
  order of first occurrence in that walk.
- Every fully defined record in `type_map` gets a statement (`802-817`):
  `create type <name> as struct(<fields>);` with the fields in `StrIntKey` order, each `<column> <PsqlType>`,
  joined by `, `; the column is `col<n>` for a positional field, `"cast"` for a field named `cast` (the only
  name that is quoted), else the name as it is.
- Wrapped for DuckDB (`824-828`): `-- Logica type: <name>\ndrop type if exists <name> cascade; <statement>\n`.
- `definitions` (`832-835`): rendering → wrapped statement, **sorted by the length of the rendering** (stable),
  without `logicarecord893574736` (the empty record, which the engine preamble creates as
  `struct(nirvana numeric)`, `universe.py:203-204`).
- `BuildPreamble(definitions, 'duckdb')` (`infer.py:838-850`): the statements sorted again by length of rendering, joined
  by `\n`. Since each already ends in `\n`, there is an empty line between them. The length order puts a type
  after the types it contains.

Which definitions: **all record types of the whole program**, the library's included, whether or not the
compiled predicate uses them. `LogicaProgram.required_type_definitions` starts as the whole-program pass's
definitions (`universe.py:819`) and grows with every rule compiled (`1300`, §10); the preamble is rebuilt from
it each time (`1301-1302`). `UpdateExecutionWithTyping` (`1086-1088`) appends `'\n' + typing_preamble` to the
execution preamble for dialects with `IsPostgreSQLish()` (PostgreSQL and DuckDB, `dialects.py:201`, `519-520`),
at the end of `FormattedPredicateSql` (`universe.py:1130`).

**The four types every DuckDB program emits** come from the library **[V: `library_types.py`]**:

| name | type | library rule |
|---|---|---|
| `logicarecord481217614` | `{r: {}}` → `struct(r logicarecord893574736)` | `RecordAsJson(r) = SqlExpr("ROW_TO_JSON({r})", {r:})` |
| `logicarecord383307722` | `{a: Time}` → `struct(a timestamp)` | `Epoch`: `{a:}` with `a ~ Time` |
| `logicarecord519939597` | `{args: [Str], predicate: Str}` → `struct(args text[], predicate text)` | `Clingo`, `CompileClingo`: the `~` hint |
| `logicarecord943788025` | `{model: [{args: [Str], predicate: Str}], model_id: Num}` → `struct(model logicarecord519939597[], model_id double)` | `Clingo`: the `~` hint |

in this order (lengths 7, 9, 29, 55). The typing preamble of a program without record types of its own is
exactly this text (each statement ends in a newline, the join adds another, and the last has none after it):

```
-- Logica type: logicarecord481217614
drop type if exists logicarecord481217614 cascade; create type logicarecord481217614 as struct(r logicarecord893574736);

-- Logica type: logicarecord383307722
drop type if exists logicarecord383307722 cascade; create type logicarecord383307722 as struct(a timestamp);

-- Logica type: logicarecord519939597
drop type if exists logicarecord519939597 cascade; create type logicarecord519939597 as struct(args text[], predicate text);

-- Logica type: logicarecord943788025
drop type if exists logicarecord943788025 cascade; create type logicarecord943788025 as struct(model logicarecord519939597[], model_id double);
```

Report 03 §5.3's remark stands: every run drops and recreates them.

A definition exists only for a record type that some node has. A list literal's cast can name a record type
that no node has by itself (`element_type_name` is computed from the list's type), and then no `create type` is
emitted for it **[V: `record_names.py`, last case; not seen in a program]**.

### 8.5 The predicate signature

`predicate_signature` (`infer.py:159`, `universe.py:818`): name → `{field: cell}` in the field order of the first
rule's head, for the 65 built-ins and every predicate with rules. The cells are still cells (not concretised).

`RenderPredicateSignature` (`infer.py:511-528`), used by `logica.py … show_signatures`:
`type <name>(<fields>)<value>;` where the fields other than `logica_value` are joined by `, `, a positional
field printing only its type and a named one `name: type`; `<value>` is ` = <type>` if there is a
`logica_value`. Types by `RenderType`. A `..rest` head prints as `*: {…}`. Examples **[V]**:
`type Q(Num, Str, c: Bool) = Num;`, `type P(*: {0: Num, 1: Str, c: Bool, logica_value: Num});`, `type N() = Num;`.

`ArgumentNames(signature)` (`852-859`): the keys with positional ones as `col<n>`.

### 8.6 Who reads what

| consumer | reads | DuckDB effect | lines |
|---|---|---|---|
| list literal | `type.element_type_name` | `[…]::<name>[]`; missing → "Type is needed, but not determined for …. Please give hints with ~ operator!" | `expr_translate.py:571-579`, `270-294` |
| `Cast(x, {record})`, `TryCast` | `type.type_name` of the **second argument** | `(x::<name>)`, `TRY_CAST(x AS <name>)` **[V: `t2_cast.l`]**; missing → `KeyError: 'type_name'` (D9) **[V: `t3_cast_untyped.l`]** | `expr_translate.py:597-609` |
| `TypeRepr(…)` | `type.the_type` | a literal of that type, below | `expr_translate.py:595-596`, `308-333` |
| `@OrderBy` check | `predicate_signatures[name]` | "Predicate P is ordered by columns … which it lacks." Skipped if the predicate has no signature or has `*` **[V: `o1_orderby.l`, `o2_orderby_value.l`]** | `universe.py:861-884` |
| preamble | `typing_preamble` | §8.4 | `universe.py:1086-1088` |
| record literal | `type.type_name`, `rendered_type` | **not read for DuckDB** (`{a: 1}` needs no name); PostgreSQL and ClickHouse only | `expr_translate.py:703-726`, `386-424` |
| combine | `type.combine_psql_type` | PostgreSQL only | `expr_translate.py:728-746` |
| variable | `type.the_type` | SQLite only (row → record) | `expr_translate.py:559-562`, `335-357` |
| psql UDF | `collector.psql_type_cache[rendered_type]` | PostgreSQL only | `universe.py:1040-1053` |
| neural, socratic | `predicate_signatures`, `rendered_type` | out of scope | `neural_logica.py:1364`, `socratic_logica.py:280` |

`InlinePredicateValuesRecursively` skips `'type'` keys when it rewrites a rule (`rule_translate.py:762`); no other
compiler pass looks at them.

`SqlLiteralForType` (`expr_translate.py:308-327`) **[V: `t1_typerepr_seed.l --pred P_portal`]**: `Num` → `0`,
`Str` → `E'a'` on DuckDB, `Bool` → `true`, `Time` → `CAST('2000-01-01' AS TIMESTAMP)`, a list → `[<element>]`, a
record → `{f: <v>, …}` in `StrIntKey` order with `col<n>` for positional fields, everything else (`Any`,
`Singular`, `Sequential`) → `NULL`. So `[Singular]` is `[NULL]`.

---

## 9. Errors

### 9.1 Two channels

- **Bad types found afterwards.** `TypeErrorChecker(rules).CheckForError('raise')` (`infer.py:623-662`) raises
  `infer.TypeErrorCaughtException` (`613-620`; an `Exception` with `ShowMessage(stream)`) for the first rule, **in
  program order**, that has a node whose concretised type is a `BadType`. A record with a bad *field* is not a
  `BadType` and is not found (§3).
- **Raised during inference**, as the same exception: inconsistent rules (§6.2), unknown `TypeRepr` target (§6.4).

`CheckForError`'s other mode, `'print'`, is the default and is not used by the compiler.

### 9.2 Which node of the rule

Within the first bad rule, `Walk` visits the nodes in pre-order (§9.4) and `ReplaceIfMoreUseful` (`47-58`) keeps
one. The rule, checked against the code for every sequence of up to three bad nodes **[V: `error_choice.py`]**:

> Take the first bad node. For each later one, replace the choice when the current choice has no location
> (no `expression_heritage`), **or** it is not a variable and the new node is a variable, **or** it is a literal.

So: the first variable with a location wins; without one, the first non-literal expression; among literals only,
the last. Examples **[V]**:

| program | message (after "Type analysis:", the rule's text, an empty line, `[ Error ] `) |
|---|---|
| `T(1); T("a");` (`e1`) | context `T("a")`: `Expression "a" is implied to be Str and simultaneously Num, which is impossible.` |
| `T(x, y) :- x == "a" + 1, y == 1, y == "s";` (`e3`) | `Variable y is implied to be Num and simultaneously Str, which is impossible.` (the literal `"a"` came first) |
| `T() :- 1 == "a", true == Length(5);` (`e5`) | `Expression Length(5) is implied to be Num and simultaneously Bool, which is impossible.` (three bad literals before it, one after) |
| `B(x) :- x == 1 + "b"; A(x) :- x == true + 1;` (`e4`) | the error of `B`, the first rule in the program |
| `T(x) :- x == [[1]];` (`e2`) | `Expression [1] belongs to a list, but is implied to be [Num]. Logica has to follow existing DB practice (Posgres, BigQuery) and disallow lists to be elements of lists. This includes ArgMaxK and ArgMinK aggregations, as they build lists. Kindly wrap your inner list into a single field record.` |
| `P({a: 1}); R(r.b) :- P(r);` (`s4b`) | `Variable r is a record {a: Num} and it does not have field b, which is addressed.` |
| `D(x) :- x == 1 ++ 2;` (`e9`) | `Expression 1 ++ 2 is implied to be Sequential and simultaneously Num, which is impossible.` |

### 9.3 The message

`NiceMessage` (`68-73`):

- If the bad type's first component is a string starting with `VERBATIM:`, the rest of that string is the whole
  message. These are the two messages of §5.2, built with the *expression's* `expression_heritage.Display()` as
  context.
- Otherwise `BuildNiceMessage(context, text)` (`60-66`): the four lines `Type analysis:` (underlined),
  `<context>`, an empty line, `[ Error ] <text>` (`Error` coloured), joined by `\n`. `<context>` is
  `expression_heritage.Display()` of the chosen node: the statement's full text, with the expression
  highlighted by ANSI colours. `<text>` is `Variable <name> ` or `Expression <heritage> ` followed by the bad
  type's `__str__` (`reference_algebra.py:41-81`), names and types coloured (`color.Format('{warning}…{end}')`).

`BadType.__str__` chooses among three sentences:

| condition (after ordering the pair: closed record first if both are records; the list first if the other is `Singular`) | sentence |
|---|---|
| `a` closed, `b` open, and the **first key of `b`** is not in `a` | `is a record <a> and it does not have field <key>, which is addressed.` |
| one side is `Singular` | `belongs to a list, but is implied to be <list>. Logica has to follow … record.` |
| otherwise | `is implied to be <a> and simultaneously <b>, which is impossible.` |

Order of rules for the first error: `LogicaProgram.rules` (§1.2). In a recursive program a rule of the user is
there as its template copy (`P_ROne`), so its error is found there if the error does not need the recursive
call's type; an error that does is found in a functor copy, after every user rule and every machinery rule:
in `P(1); P(x) :- P(y), x == 2, Length(y) > 0; Z(x) :- x == 1 + "z";` the conflict on `y` exists only in the
final copy of `P`'s rule, and the error reported is `Z`'s, although `P`'s rule comes first
**[V: `re4_error_in_recursive_rule.l`, `re6_error_only_final.l`]**.

### 9.4 Walk order

Because the choice of §9.2 depends on it, the insertion order of the parser's dictionaries is part of the
behaviour **[V: `key_orders.py` over 141 programs]**:

| node | key order |
|---|---|
| rule | `head`, [`distinct_denoted`, other denotations], `body`, `full_text` (`parse.py:1345-1372`) |
| aggregation combine | `head`, `distinct_denoted`, `full_text`, `body` (`parse.py:702-713`) |
| negation combine | **`body`**, `distinct_denoted`, `full_text`, `head` (`parse.py:1126-1140`) |
| aggregating rule of a multi-body aggregation | `head`, `body`, `full_text`, `distinct_denoted` (`parse.py:1547-1568`) |
| expression | its kind (`call`, `literal`, `variable`, `record`, `subscript`, `combine`, `implication`), `expression_heritage`, `type` |
| field value | `field`, `value` [, `except`] |
| `unification` | `left_hand_side`, `right_hand_side` |
| `inclusion` | **`list`**, `element` |
| `implication` | `if_then` (each `condition`, `consequence`), `otherwise` |
| `subscript` | `record`, `subscript` |
| call, atom, head | `predicate_name`, `record` |

Nodes without `expression_heritage`: the combine expression of a negation and the literal `1` inside it; nodes
the compiler makes. If the chosen node has none and is not a variable, `HelpfulErrorMessage` raises
`KeyError: 'expression_heritage'` (`infer.py:85`) instead of reporting (D8)
**[V: `Quirks/sub_array.l`, `Q(a[0], a[0, 1], b[i]) :- T(a, b, i);`]**.

---

## 10. The per-rule pass: `TypeInferenceForStructure`

### 10.1 What it does

`SingleRuleSql` (`universe.py:1274-1329`) builds a `RuleStructure` from a **deep copy** of the rule
(`rule_translate.py:856`), injects the predicates that can be injected, eliminates internal variables and turns
unifications into constraints (`universe.py:1288-1290`). Then, if type checking is on (`1292-1302`):

1. `BuildQuazyRule` (`infer.py:557-611`) lays the structure out as one dictionary:
   - `quazy_body`: one atom per table of the structure, with a variable for every column the rule uses
     (`vars_map`), carrying the heritage of the original argument;
   - `select`: a record of the output columns' expressions;
   - `unnestings`: an inclusion per unnested list;
   - `constraints`: the structure's constraint expressions (a list that `ExpressionsIterator` knows, `99-101`).
2. Every node's type is saved as JSON text in `remembered_type` and the `type` is deleted (`542-543`).
3. `TypeInferenceForRule(quazy_rule, predicate_signatures).PerformInference()` (`544-545`): §5 again, on the
   structure. Variables are shared by name across the whole structure. Atoms are typed from the signatures of
   the tables that are left (the ones not injected), as they are **now**.
4. `ActRecallingTypes` (`143-150`, `546`): each remembered type is revived (`reference_algebra.py:397-415`) and
   unified with the new one. `Revive` makes every record **open**, and turns the keys `"0"` … `"9"` back into
   integers.
5. Concretise; `TypeCollector([quazy_rule])` writes `rendered_type`, `type_name`, `element_type_name` onto the
   structure's nodes (the ones SQL is generated from) and builds definitions (`infer.py:548-551`).
6. Back in `SingleRuleSql`: `TypeErrorChecker([quazy_rule]).CheckForError('raise')`; the definitions are added to
   `required_type_definitions`; the preamble is rebuilt (`universe.py:1296-1302`).

It runs once per compiled rule, and again for every combine of it (`SingleRuleSql(…, is_combine=True)` through
the subquery translator), each time on that rule's own structure. The program's rules are not changed by it
**[V: `compile_mutation.py`]**.

### 10.2 Why it is needed

The whole-program pass types every rule *in its own text*. What is compiled is different text: the bodies of
injected predicates have been substituted, with the caller's expressions in place of their variables, and the
compiler has added nodes of its own (`MagicalEntangle`, record-of-select, subscripts for `..r`).

- **Injection specialises.** `Wrap(x) = [x]; Rec(x) = [{a: x}]; T(Wrap(1), Rec("s"));` In the whole-program pass
  `Wrap`'s list is `[Singular]` and `Rec`'s record `{a: Any}`: no `element_type_name`. Compiling `T` gives
  `[1]::double[]` and `[{a: E's'}]::logicarecord973267234[]`, and the definition of `{a: Str}` appears in the
  preamble only then **[V: `i1_injection_specialises.l --pred T --preamble`]**. This is the comment at
  `universe.py:1298-1299`. Compiling `Wrap` by itself fails.
- **Remembered types carry what the structure cannot re-derive**: what the rule's variables got from the other
  rules of its predicate through the signature (§6.2), which the structure of one rule does not see.
- On `integration_tests/duckdb_*.l`: of 16 programs whose `Test` compiles in the probe, 5 get definitions from
  this pass that the whole-program pass did not have **[V: `structure_pass_corpus.py`]**.

### 10.3 It changes results

- **It types the step copy of a recursive rule against the final signatures.** In the whole-program pass
  `P_diamond`'s rules read `P_portal` while its columns are `Any` (§7.2). By the time `P_diamond` is compiled,
  `TypeRepr` has made `P_portal`'s signature a copy of `P`'s, and step 3 reads it. `P(1); P(b) :- P(a),
  Size([a]) > 0, b == 2;`: the node `[a]` is `[Singular]` in `P_ROne` and `P_diamond` and `[Num]` in `P` after the
  whole-program pass, and the compiled step is `LEN([P_portal.col0]::double[])`
  **[V: `r15_step_retyped.l --pred P`]**. Without this pass no diamond whose step needs a recursive column's
  type would compile.
  So the types that reach SQL are: step rule = `F_p(a ↦ S_a)` joined with the remembered `D` typing; final rule
  = `F_p(a ↦ S_a or D_a)` again.
- **It can reject what the whole-program pass accepted.** The literal of §5.4 (`Q() :- P({a: 2})` typed
  `{a: Num, b: Str}`) is re-inferred after `P` is injected as the closed `{a: Num}`, then unified with the
  remembered open `{a: Num, b: Str}`: *"Expression {a: 2} is a record {a: Num} and it does not have field b,
  which is addressed."*, raised when `Q` is compiled **[V: `s2_record_missing_field.l --pred Q`]**.
- **Defect D6**: `Revive` restores integer keys only for one digit (`reference_algebra.py:401-404`). A record with
  a positional field `10` or more comes back with the string key `'10'` and conflicts with itself:
  `P(0, …, 10)` twice, `Q(r.c) :- r == {c: s}, P(..s);` → *"Variable x_0 is implied to be {0: Num, …, 10: Num} and
  simultaneously {0: Num, …, 10: Num}, which is impossible."* at compile time; with ten columns it compiles
  **[V: `s7_rest_eleven.l`, `s7d_rest_ten.l`]**.
- Remembering loses the difference between open and closed and keeps bad types as two-element lists; a
  whole-program type with a bad field (§3) comes back as a bad type.

---

## 11. Determinism

### 11.1 Depends on the hash seed (`PYTHONHASHSEED`)

| what | where | effect | verified |
|---|---|---|---|
| order of record fields in a merge | `reference_algebra.py:342` iterates `set(a) \| set(b)`; the merged dict keeps that order | invisible in rendering (sorted), **visible in the "does not have field" message**, which names `list(b)[0]` (`61-63`): `P({a: 1}); S(r) :- x == r.bb, y == r.cc, z == r.dd; T() :- P(r), S(r);` says `bb` for 7 of 8 seeds and `cc` for 1 | **[V: `d1_hashseed_message.l`]** |
| inference order on a cycle | `infer.py:247` makes the dependency list from a `set`; `BuildComplexities` gives a predicate on a cycle a value that depends on which neighbour is visited first | only when a cycle is left in the program: `@Recursive(A, 0)`. `A(x) :- B(x), C(x); B(x) :- C(x); B("s"); C(x) :- B(x), A(x);` gives `C(Str)` for 5 of 12 seeds and `C(Any)` for 7 | **[V: `d2_hashseed_depth0.l`]** |
| the `@OrderBy` message | `universe.py:877` joins a `set` | "columns zz, yy" or "columns yy, zz" | **[V: `o1_orderby.l`]** |

Everything else in the checker is ordered by lists and by dict insertion: the order of rules, of `type_map`, of
definitions and of the preamble are deterministic for a program without a left-over cycle. Stop-file names with
`time.time()` are string literals in annotations and do not reach types; they do make the text of the generated
`@Ground` and `@Iteration` rules differ from run to run.

### 11.2 Depends on the engine

| what | duckdb | others |
|---|---|---|
| whether it runs | default on | psql, clickhouse on; the rest off (`universe.py:369-370`) |
| what is typed | recursion as diamond, depth 32; the DuckDB library | vertical/horizontal/iterative, depth 8; that dialect's library |
| `PsqlType(Num)` | `double` | `numeric` (`infer.py:778-781`) |
| definition | `create type n as struct(…);` wrapped with `drop type if exists n cascade;` | `create type n as (…);` in a `DO $$ … if not exists … $$` block (`819-823`, `845-846`) |
| `type_name`, `element_type_name` | `logicarecord<n>`, `PsqlType` | ClickHouse: `Tuple(…)`, `Array(…)` texts; no preamble (`797-800`) |
| unknown dialect (presto, trino, databricks) with type checking forced on | — | `assert False, 'Unknown psql dialect'` (`830`) |

The inference itself (§2–§7) does not look at the dialect. The comment at `logica.py:325-326` says the same.

### 11.3 State

`TypesOfBultins()` is rebuilt per engine, so programs do not affect each other. Within one `LogicaProgram`,
`required_type_definitions` and `typing_preamble` accumulate over the predicates compiled so far
(`universe.py:1300-1302`): the preamble of the second predicate compiled contains the first one's types.

---

## 12. Cost

Measured on `integration_tests/psql_flow_test.l` (77 lines of source; 465 rules after unfolding and the library,
281 of them typed) **[V: `profile_types.py`]**, under cProfile:

| | calls | seconds |
|---|---|---|
| `LogicaProgram(rules)` | | 4.85 |
| `RunTypechecker` | 1 | 1.24 |
| — `PerformInference` | 281 | 0.78 (of which `IterateInference` 0.46, `MindBuiltinFieldTypes` 0.15, `InitTypes` 0.10) |
| — `CollectTypes` | 1 | 0.11 |
| — `SearchTypeErrors` | 1 | 0.09 |
| — `BuildDependencies` | 1 | 0.07 |
| `Walk` | 432,929 | |
| `Unify` | 6,393 | |
| `CopyTypeReference` | 7,416 | |
| `VeryConcreteType` / `RenderType` | 10,088 / 8,540 | |
| compiling `Test`: `TypeInferenceForStructure` | 279 | 0.39 of 1.24 (another 524,236 `Walk` calls) |

Over the corpora the whole-program pass takes 6.6 s for 351 programs as written and 9.7 s with every program
typed as DuckDB, 15.6 and 23.1 million `Walk` calls **[V: `corpus_types.py`]**. On the program above it is a
quarter of program construction, not the largest part (`ParseFile` 1.70 s, `RunMakes` 1.51 s and
`UnfoldRecursion` 1.35 s, most of it `deepcopy`; report 02).

Where the time goes:

1. **Seventeen traversals of every rule.** Per rule: 1 for dependencies, 1 for variables, 1 for fresh cells, 1
   for literals, 1 for calls, 8 in `IterateInference`, 1 for `TypeRepr`, 1 to concretise, 1 to collect, 1 to
   look for errors. Each visits every dictionary and list of the JSON, including the `expression_heritage`
   strings' parents, and dispatches by testing for keys. `Unify` is called 23 times per rule on average: the
   work is the walking.
2. **Every copy of a rule is walked.** Unfolding and functors turned 77 lines into 281 typed rules.
3. **`VeryConcreteType` and `RenderType` per node**, with a set of ids allocated per call (`reference_algebra.py:156-160`) and no
   sharing: a type that 200 nodes have is concretised and rendered 200 times.
4. **The per-rule pass repeats all of it** on every compiled rule and combine, plus a JSON round trip per node.
5. Chains of cells grow without compression except at the two ends given to `Unify`.

What a port should do differently:

- One traversal per rule that emits constraints (or unifies on the way down, since §5.4's order is the only
  thing to preserve: literals and call signatures before record literals, record literals closed before `==`,
  field accesses, lists, inclusions, combines, `if`). Dispatch on the node's kind.
- Union-find cells with path compression and union by rank, in a pooled array; types interned so that equal
  concrete types are one object and are rendered and named once (hash-consing after resolution).
- Type a recursive rule once per phase by re-running the *unification* over a recorded constraint list with a
  different signature environment, not by copying the rule.
- Resolve to concrete types once per rule typing; keep `rendered` and `name` on the interned type, not per node.

---

## 13. Recommendation for the C# port

### 13.1 Representation

- **Type terms**, immutable after resolution: `Any`, `Singular`, `Sequential`, `Num`, `Str`, `Bool`, `Time`,
  `List(element)`, `Record(fields, isOpen)`, `Bad(mine, other)` and, for the two call errors, `Bad(message)`.
  Field keys: a struct of (int position | string name), with `*` and `logica_value` as names; one comparer that
  implements `StrIntKey` (`D3` formatting of positions, ordinal comparison by code point, see `docs/model.md` on
  UTF-16 versus code points).
- **Cells during inference**: a union-find over ints in an arena per rule typing; a cell's payload is a
  constructor plus child cells. `Unify` exactly as §3, including its asymmetries. Keep the quirks that are
  behaviour (the table of §3) behind named functions so that each fix of §14 is one switch.
- **Side tables, not node mutation**: `RuleTyping` = for one (rule, phase): expression node → resolved type, plus
  the head's signature contribution. The syntax tree gives nodes identity already (rung 1); key by node
  reference or by a dense per-rule index.
- **`ProgramTypes`** (rung 4's value): predicate → signature (ordered fields → type); (rule, phase) →
  `RuleTyping`; the definitions; the first error, if any. Immutable.
- Rendering, naming and `PsqlType` are functions of the resolved type, memoised on the interned type.

### 13.2 What to keep and what to fix

Keep (observable behaviour): the unification table including `Singular`/`Sequential`; copies per call site;
snapshot order; fields fixed by the first rule and the one-sided consistency check; no arity check; conditions
of `if` unconstrained; `[]` as `[Singular]`; the literal-with-missing-fields acceptance of §5.4 (it is undone by
the per-rule pass in the common case, so keep both or neither); the error-node choice of §9.2; the message
texts; the naming and the preamble format.

Fix and document (§14): D1, D2, D3, D4, D5, D6, D8, D9, D10, D12. Keep D11. D7 is a decision (§13.6).

### 13.3 Order of passes

1. Signature table = the 65 built-ins (immutable; a call instantiates).
2. Components of the model's dependency graph, callees first (rung 3 has them). This replaces the complexity
   order: for a program without cycles it gives the same results, because the only property used is
   callee-before-caller (§6.1) and the rules of one predicate in program order. The library's predicates are in
   the graph like any others. **[V: the PHASES experiment of §7.5 types every predicate in component order, not
   complexity order, and agrees with the reference on all 240 typed programs without recursion, 11,404
   predicate instances, node by node]**
3. A non-recursive predicate: for each rule in program order, infer (§5), then unify the head with the
   signature (§6.2).
4. A recursive component: §13.4.
5. Resolve all typings; collect record types in a deterministic order; build definitions.
6. Find the first error (§9), in the order of §9.3.
7. Rung 5, per compiled rule after injection: the second pass of §10 on the conjunctive query, seeded with the
   types of the nodes it was built from, looking recursive mentions up as §10.3 says.

### 13.4 Typing a recursive component without unfolding

Use the schedule of §7.2 as data: a list of *instances*, each (member, phase, environment), where the
environment maps every member the rules mention to an earlier instance or to "none". The rung-3
`RecursiveComponent` already holds what determines it (style, depth, order of a round, ignition, reads):

| style | instances, in order |
|---|---|
| diamond | `template(p)` for all `p`: env none. `step(p)` in round order: env `a ↦ portal(a)`, a signature of `Any` with the fields of the first rule's head. `final(p)` in round order: env `a ↦ final(a)` if `a` is earlier in the round, else `step(a)`. Then `portal(p) := final(p)` |
| iterative | `template(p)`; `level i (p)` for `i = 0 … ignition−1`, level-major: env `a ↦ level i−1 (a)`, none at 0; `final(p)`: env `a ↦ level ignition−2 (a)` |
| horizontal | the same with `depth + 1` levels |
| vertical | `template` of every member (main unknown, others their templates); `level i` of main for `i = 0 … depth` with fresh typings of the other members inside each level; `final(main)` = the last level's typing; `final(c)`: env `main ↦ final(main)` |
| a functor's copy of a component | its origin's schedule with the copy's names |

A helper (`_MultBodyAggAux`) is typed inside each instance of its reader, before it. To type an instance: run
§5 on each of the member's rules with the environment in place of the signature table for the members'
names, then §6.2 into the instance's own signature. Publish `final(p)` as `p`'s signature.

This is `Schedule` in `probes/recursion_experiment.py`, which matches the reference on every instance (§7.5).
Cost: 3 typings per recursive rule for diamond.

Which typing a consumer uses:

| consumer | typing |
|---|---|
| any rule outside the component; `@OrderBy`; the seed literal | `final(p)`'s signature |
| SQL of the step (what the reference compiles as `P_diamond`) | `step` typing, re-inferred at rung 5 with recursive mentions read from `final` (§10.3) |
| SQL of the final pass (the reference's `P`) | `final` typing, re-inferred at rung 5 in the same environment (`final(a)` or `step(a)`) |
| a true-fixpoint lowering (the opt-in of the 2026-12-13 decision) | `final` typing; it is the most specific the reference has. A fixpoint typing would be a new, separate mode and is not needed for it |
| definitions | all phases |
| errors | all phases, templates first |

Not recommended: one pass with shared cells. It is simpler and types more, but it gives other signatures than
the reference on three corpus programs (one as written, two more when typed as DuckDB programs) and it rejects
programs the reference accepts (§7.3, §7.5). If wanted
later as a "strict" mode, `probes/shared_scc.py` is its specification.

### 13.5 The second pass

Needed (§10.2, §10.3). In Logicanet it belongs to rung 5: after injection and elimination, infer over the
conjunctive query's expressions with (a) the signatures of the remaining atoms, (b) each expression's type from
rung 4 as an additional *open* constraint. Fix D6 by not going through JSON. Keep the possibility that this pass
raises a type error, with the reference's message.

### 13.6 Decisions for the user

1. **Machinery names in messages** (D7): reproduce `P_ROne` / `P_portal` (`P_recursive_head`, `P_r0` for the
   vertical style) for message equality with the reference, or print `P`. Recommended: print `P`, and let the
   correspondence test map the reference's names back before comparing.
2. **Engines other than DuckDB**: whether rung 4 types a program whose `@Engine` is not `duckdb` at all. The
   reference types psql and clickhouse programs with their own libraries, which Logicanet does not have.
   Recommended: type only DuckDB programs, and test on all 351 by rewriting the engine (§13.7).

### 13.7 Testing correspondence on the two corpora

Prototype of the oracle: `probes/dump_types_corpus.py` (proposed as `tools/reference/dump_types.py`, writing
`artifacts/reference/types/`). It reads the manifests of `dump_parse.py`, like `dump_model.py`.

**Which programs.** Two modes, both worth keeping:

- `--mode duckdb`: every `@Engine` annotation's engine string is replaced by `"duckdb"` in the parsed rules
  before `LogicaProgram` is built; the test does the same to its program. All 351 programs are then typed as
  DuckDB programs: 327 typed, 7 type errors, 5 crashes, 8 earlier errors, 4 untyped (`type_checking: false`).
  The type errors are the negative tests (`analytic_test.l`, `sqlite_combine_test.l`, …).
- `--mode native`: the program as written; compare only the programs whose engine is `duckdb` (196 typed).

**What is written per program** (`<out>/<corpus>/<path>.json`):

| key | content | compared how |
|---|---|---|
| `outcome`, `message` | `typed`, `untyped`, `type_error`, `compile_error`, `functor_error`, `crash`; the message with ANSI colours removed | outcome equal; message equal for `type_error`, after mapping machinery names if decision 1 says so. A `crash` of the reference is where Logicanet must report an error or succeed, listed in the test like the three crashes of the model test |
| `signatures` | for every predicate with rules: `[name, [[field, type], …], rendered]`; fields in signature order, positional ones as `#n`; the type as a tree that tells open from closed (`TypeJson`) | for every predicate of the program as written, every made predicate and every library predicate: equal, field order included |
| `rules` | every rule of `LogicaProgram.rules` that is not an annotation and not the library's (annotation rules are never typed, and the generated `@Ground` and `@Iteration` hold a stop-file name made from `time.time()`), as `json.dumps([rule], sort_keys=True, indent=' ')` (the format of `dump_parse.py`) with each `type` = `{the_type, rendered_type, type_name?, element_type_name?}`; `type_id` dropped | per predicate **as a multiset of texts**, for predicates outside recursive components, against the rung-4 typing written into the syntax JSON by the same writer |
| `library` | `"standard"` when the library's typed rules equal those of an empty program (written once, `library_duckdb.json`, 40 rules), else the rules | the standard file once; a program that differs (it defines a library predicate) on its own |
| `preamble`, `definitions` | the text after `RunTypechecker`; `[rendered, statement]` in order | definitions as a **set**; the preamble text equal for programs without recursion; with recursion only the set, since ties of equal length follow the order of the unfolded rules |
| `recursion` | the reference's decision per component (as the model dump has it) | already tested at rung 3; here it labels the next key |
| `by_origin` | for every member of an unfolded component: phase → typed rules, where the machinery's rules (`P_ROne`, `P_diamond`, `P_ifr3`, `P_r2`, `P_MultBodyAggAux_f2`, `NullifiedP_ifr0`) are listed under the predicate they are copies of, **with every machinery name inside them mapped back** to the original name. Phases: `template`, `portal`, `step`, `level<i>`, `final` | for each member and each phase Logicanet keeps (`template`, `step`, `final` for diamond; levels for the others): the multiset of rule texts equals Logicanet's typing of that member's rules in that phase |

The mapping back is mechanical because the generated names are suffixes of member names (`_ROne`, `_RZero`,
`_portal`, `_diamond`, `_ifr<n>`, `_fr<n>`, `_r<n>`, `_recursive_head`, `_recursive`, then `_f<n>` of a functor
call); a helper's copy takes the phase of the rule that reads it. The prototype does this
(`OriginMap`, `ByOrigin`); on `duckdb_diamond_tc_test.l` it yields `TC`, `PrevTC`, `Stop` with one rule in each of
`template`, `portal`, `step`, `final`, and `TC_MultBodyAggAux` with two in each of `template`, `step`, `final`.

The prototype run over both corpora in DuckDB mode **[V: `out/dump_duckdb/`, `check_dump.py`]**: 327 typed
programs with 5,086 rules of their own; **all 327 have the standard typing of the library**, so the 40 library
rules are stored once; 74 programs have `by_origin`, and in every one of them it accounts for all machinery
rules (1,206 rules: 333 template, 128 portal, 316 step, 131 level, 291 final, 7 copies made by user functors).
The dump is 34 MiB, most of it the indentation of the rule texts. Writing a program twice gives identical
files.

A detail for the writer on Logicanet's side: the core program keeps a negation as `Not` (`docs/core.md`), while
the reference's text has `IsNull(combine)`. When the typed rule is raised to the reference's JSON, the nodes of
that lowering have fixed types: the combine and its aggregating call `Min(1)` are `Num` (with
`combine_psql_type: "double"` on the combine), the literal `1` is `Num` (`probes/out/shapes.txt`).

**Programs whose rules differ because of unfolding**, case by case:

| case | programs | handling |
|---|---|---|
| diamond, iterative (DuckDB mode) | 60 compared by the experiment | `by_origin`, all phases |
| vertical, horizontal (native psql only) | none in DuckDB mode | not compared, or compared by `by_origin` levels if rung 4 implements those schedules |
| socratic and neural modes | 14 socratic | signatures only; the final pass is not a copy of the rules |
| depth 0 | 1 (`clingo_recursive_test.l`) | signatures, with Logicanet's deterministic order documented |
| a recursive functor | 11 | signatures of the made predicates and of the written ones; the names of copies (`_fN`) differ because the reference numbers the machinery's functor calls too, so rules are compared after renaming copies to their origin as above, or not at all |
| the fixpoint machinery (`P_before`, `P_fixpoint`) | unbounded diamonds | ignored: backend constructs in Logicanet |

**Second pass** (rung 5): a later dump, per compiled predicate: the SQL is the real oracle there
(`[..]::t[]`, casts, seeds). For rung 4 it is enough to dump, for `Test` (or each predicate of the golden
tests), `required_type_definitions` after compilation, to check the definitions that only the per-rule pass
finds.

**Sensitivity check**, as for the earlier rungs: changing one recorded type (a `Num` to `Str` in one node; the
field order of one signature) must fail the test with both sides shown.

---

## 14. Defects of the reference

All verified by running, unless marked. "Fix" is the recommendation for Logicanet; each fixed one changes an
outcome and needs a line in the port's document. How many corpus programs each fix touches (DuckDB mode, 327
typed programs) **[V: `fix_impact.py`, `scope_fix_experiment.py`]**: D2 and D5 none; D3 and D12 one, the same
(`socratic/sqlite_rec_depth.l`, whose recursive predicate is called `Num`: it is typed into the built-in
`Num(Num) = Num` and its rules have no value); D4 and D8 one each (the two crashes of the checker, both in the
quirk corpus); D1 none: three programs have a third sibling aggregation that reuses a local name, and every
type of all 327 programs stays the same with the scope fixed.

| # | defect | where | evidence | recommendation |
|---|---|---|---|---|
| D1 | Sibling aggregations: from the second on, they share their local variables' types | `infer.py:691-694` | `s1_combine_scope_leak.l`: three `List{x :- x in […]}` with different element types is a type error, two are fine | fix: one scope per combine |
| D2 | A conflict between the fields of two merged records is overwritten; the program is accepted with a type like `{a: (Num != Str)}` | `reference_algebra.py:349-353` | `s3_record_field_error_swallowed.l` | fix: report it (the record is bad) |
| D3 | A user predicate named like a built-in is unified with the built-in table's own cells; `x` is shared by 19 built-ins, so `Greatest(a, b) = a + b;` makes `==`, `<`, `~`, `Min`, `Max`, `Coalesce`, … numeric for every rule typed later; the library's `Epoch` then fails | `infer.py:172-173`, `types_of_builtins.py:23` | `s5_builtin_pollution.l` ("Expression "a" is implied to be Str and simultaneously Num" for `"a" == "b"`), `s5b_builtin_pollution_order.l` (the error lands in the library) | fix: immutable built-ins; a user definition of a built-in's name is typed on its own |
| D4 | `KeyError: 'expression'` for an aggregating head whose predicate already has a signature | `infer.py:329`, `334`, `340` | `s6_agg_named_builtin.l`, `s6b_user_combine.l`, `Quirks/head_aggregating_value.l` | fix |
| D5 | No occurs check: `x == {a: x}` is accepted; a caller of the predicate crashes with `RecursionError` | `reference_algebra.py:228-334`, `390-395` | `u1_cyclic_record.l`, `u2_cyclic_caller.l` | fix: a type error |
| D6 | `Revive` restores positional keys only for `0`–`9`; a record with a field `10` conflicts with itself in the per-rule pass | `reference_algebra.py:401-404` | `s7_rest_eleven.l` | fix (no JSON round trip) |
| D7 | Error messages name recursion machinery: `P_ROne`, `P_portal` | `infer.py:194`, `313`, `346` with §7.1 | `re1`, `re2`, `re3` | decision (§13.6) |
| D8 | `KeyError: 'expression_heritage'` when the chosen bad node has no heritage and is not a variable | `infer.py:85` | `Quirks/sub_array.l` | fix: report with the rule's text |
| D9 | `Cast(x, {record})` with a record type that is not fully defined: `KeyError: 'type_name'` | `expr_translate.py:602` | `t3_cast_untyped.l` | fix: the "Type is needed" error |
| D10 | Results depend on `PYTHONHASHSEED`: the field named in "does not have field"; the types of a component of depth 0; the order of columns in the `@OrderBy` message | §11.1 | `d1`, `d2`, `o1` | fix: sorted orders (already decided, CLAUDE.md "hash-seed-dependent order") |
| D11 | A recursive predicate's column stays `Any` when its type needs more than the two applications the diamond types; which member loses depends on the order of a round | §7.2, §7.3 | `r1_ring3.l`, `r7`, `r8`; `rec_small_cycle_test.l` | **keep** by default (it is the golden behaviour and decides what compiles); note it as the place where a fixpoint typing would differ |
| D12 | The head-field consistency check is one-sided: a later rule with fewer fields is accepted | `infer.py:189-196` | `s8b_fewer_fields.l` | fix with the same message: nothing later catches it, the compiled SQL is a `UNION ALL` of selects with different column counts **[V: `s8b_fewer_fields.l --pred P`]** |

Also noticed, not counted: `BadType.__str__` would assert on a positional key in "does not have field"
(`RenderType(list(b)[0])` with an `int`, `reference_algebra.py:63`, `144`) **[R]**; a functor's copy of a diamond
keeps `TypeRepr("X", …)` strings of the original, so the copy's portal is seeded with the original's types
(`neural_logica.py:959-1034`) **[R]**; the list-conflict message prints the elements already as conflicts (§3).

---

## 15. What is not verified

- **Recursive functors** (11 corpus programs): the schedule of §13.4 for a functor's copy of a component is
  derived from §7.1 by reading; the experiment could not build its input for them. One program in which a
  functor copies a recursive *dependency* was compared and agrees (`psql_graph_coloring_test.l`).
- **Vertical and horizontal styles** are covered by 4 and 1 corpus components and two probes; diamond by 62 and
  iterative by 7.
- **Proven-empty levels** (§7.2): the schedule ignores them. They change the signatures of intermediate levels
  whose names the reference prefixes with `Nullified`; no program was found where the final signature differs,
  and no proof is given that none exists for small `ignition:` values.
- **The order of the first error across phases** (§9.3) follows the order of `LogicaProgram.rules`, which for the
  machinery is `MakeAll`'s order of functor calls. Only "user rules before every copy" was verified.
- **Socratic recursion** (14 programs): not compared under PHASES, because its final pass is a different rule.
  Neural recursion is an ordinary diamond for the checker and was compared like the others.
- §8.6's consumers were found by `grep` for `'type'`, `type_name`, `rendered_type`, `the_type`, `predicate_signatures`
  over `compiler/`, `common/`, `tools/` and `logica.py`; a consumer that builds the key at run time would be missed.

---

## 16. Probes

All under `probes/`. Run as `python -X utf8 -B <script>` from that directory; the reference is found at
`D:/repos/logica` or `LOGICA_ROOT`. Nothing writes into the reference.

| script | does |
|---|---|
| `dump_types.py <file.l> [--pred P] [--rules REGEX] [--raw] [--library] [--order] [--preamble] [--json F]` | the dump driver: signatures, typed rules as JSON, preamble, error; `--pred` also compiles (per-rule pass, SQL); `--raw` is `logica.py infer_types` |
| `t.sh name [args] < program`, `d.sh name [args]` | write `progs/name.l` and dump it; dump it again |
| `corpus_types.py --mode native\|duckdb --out F` | outcome, seconds and `Walk` calls per corpus program; `summarize_corpus.py` prints the totals |
| `recursion_experiment.py <file.l> \| --corpus` | §7.5: REF against RAW, SHARED (reference order) and PHASES |
| `shared_scc.py <file.l> \| --corpus` | §7.5: SHARED in component order |
| `phase_differences.py` | §7.4 |
| `dump_types_corpus.py --out DIR [--mode duckdb\|native]` | §13.7: the proposed oracle, prototype; `check_dump.py DIR` checks that `by_origin` accounts for all machinery |
| `scope_fix_experiment.py`, `fix_impact.py DIR` | §14: which corpus programs the fixes of D1, D2, D3, D5, D12 touch |
| `unify_table.py` | §3: the unification table by running `Unify` |
| `builtin_table.py`, `builtins_after_library.py` | §4 |
| `record_names.py`, `library_types.py` | §8.2–§8.4 |
| `error_choice.py`, `key_orders.py` | §9.2, §9.4 |
| `compile_mutation.py`, `structure_pass_corpus.py` | §10 |
| `portal_check.py <files>` | §7.2: the portal's signature after `TypeRepr` is the final one, and the schedule's matches (23 portals of 11 programs) |
| `complexity_bits.py`, `profile_types.py` | §6.1, §12 |

`probes/progs/*.l`: the small programs, named as cited (`r*` recursion, `s*` defects, `e*` errors, `x*`
external and polymorphism, `a*` aggregations, `w*` rest and fields, `t*` `TypeRepr` and `Cast`, `o*`
`@OrderBy`, `d*` determinism, `i*` injection, `u*` unification, `q*` literal kinds, `re*` errors in recursion).
`probes/out/`: outputs of the runs cited above (`*.txt` for each script, `recursion_*.json`, `shared_scc_*.json`,
`corpus_*.json`, and `dump_duckdb/`, the prototype oracle for all 351 programs).
