# 09 — Conjunctive queries: one rule to the structure SQL is printed from (rung 5), for the Logicanet C# port

Source: `D:\repos\logica` at `dd47d3089332cceaec2168a5497b08e6386d307a`. Paths are relative to that root, line
numbers from that commit. Runs: Python 3.12.12 (`-X utf8 -B`), duckdb 1.5.2 (one check also on the 2.0.1 CLI).
`logica.py` is not started; the probes import `parser_py.parse` and `compiler.universe`. Nothing was written inside
`D:\repos`. Probes, programs and outputs are in `probes/cq/` (`progs/`, `out/`), copied from the session
scratchpad; the 28 MiB prototype oracle (`out/dump_cq/`) and outputs over 100 KiB were not copied, the scripts
regenerate them. §19 lists them. Unless a program says otherwise every run rewrites `@Engine` to `"duckdb"`.

Legend: **[V: probe]** verified by running the reference (the probe is named); **[R]** read from the source only.

Earlier reports are not repeated: the pipeline around these passes is in 02 §1, the type passes in 08 (§10 for the
per-rule pass), the recursion decisions in 02 §3 and `docs/model.md`.

---

## 0. Findings that shape the port

1. **The structure of a rule does not depend on where it is compiled from.** After injection and elimination, and
   with the generated names taken out, a rule compiled by itself with a fresh allocator has the same structure as
   the same rule compiled on the way from a goal. Checked on every structure the reference builds when it compiles
   `Test` in the 169 corpus programs that have one: 3,119 structures, 2,270 distinct, none missing among the
   structures of the rules compiled one by one **[V: `context_check.py`, `out/context_check_all.txt`]**. So rung 5
   can be a memoised function of (clause, phase), and the oracle can compile every rule by itself.
2. **Generated names are not a contract.** `x_N` and the aliases `t_N_P` come from one allocator per top-level rule
   of the goal, shared with everything compiled below it; their numbers depend on what was compiled before. They
   reach the SQL text (aliases, CTE names, the alias of every unnesting), and the *order of independent unnestings
   in FROM* follows the string order of their `x_N` (`x_10` before `x_9`) **[V: `h1_unnest_order.l`]**. The suffix
   number in `v # disambiguated with x_N` depends on `PYTHONHASHSEED` **[V: `hashseed.sh c1_chain.l`]**. None of
   this changes results. Recommendation: Logicanet's conjunctive query has no generated names at all (a column is
   (table position, field)), and the oracle writes structures in that form (§15).
3. **Injection is not an optimisation.** A function-like predicate (`F(x) = x + 1`) has no structure of its own:
   compiled alone it fails with "Found no way to assign variables: x." It exists only injected into a caller. Of
   5,324 rules of the corpora compiled alone, 579 fail this way (38 of the library's 40 predicates do)
   **[V: `dump_cq.py`, `out/check_cq.txt`]**. So injection belongs to rung 5, and rung 5 must be demand-driven:
   an error of a rule is an error of the program only if a goal reaches that rule as a table.
4. **Recursion (question 9): one conjunctive query per clause is not enough; one per (clause, phase) is, and it is
   cheap.** The step copy of a rule (`P_diamond`), the levels (`P_ifrN`) and the final copy (`P`) are built from the
   same extracted structure with other table names, and nothing of the machinery is ever injected into them
   (portals, steps and levels are `@Ground`). But three things do change the query itself:
   - **injection in the final phase of a diamond**: a final `X` that is read by a later member's final rule (or by
     anything outside) is an ordinary predicate, and is injected if it has one rule, is not `distinct` and has no
     blocking annotation. In `rec_cycle_test.l` the final of `B` reads `F` where its step reads `D`, and the final
     of `F` joins the steps of `B` and `C` where its step reads `A` **[V: `phase_diff.py`]**;
   - **`nil` at level 0** of the iterative style: rules that read `nil` are dropped when SQL is printed, a
     subquery that reads `nil` becomes an empty query;
   - **the second type pass**: the step is typed against the final signatures (through the portal), the final
     against the step signatures of later members; in 2 of 160 compared members the types differ
     (`rec_cycle_test.l`, `rec_small_cycle_test.l`: `Str`/`Num` in the step, `Any` in the final).
   Over the 66 corpus programs with non-socratic recursion: of 160 diamond members, step and final are the same
   structure with the same types for 151, differ in types only for 2, by injection for 3, and 4 are artefacts of
   functor copies of a recursion (§11.4). Of 61 pairs of consecutive levels ≥ 1, 51 are identical, 3 differ because
   a member proven empty at level 0 is read as `nil` one level up, 7 are functor-copy artefacts.
5. **What the Fixpoint node needs from rung 5** (§11.5): per member, in the order of a round, the step queries
   (member atoms as *state* references), the final queries (member atoms as *final* or *state* references by the
   order rule, earlier finals possibly injected), the helper queries of multi-body aggregation per phase, and the
   column list with types for the empty initial state. Not the portal rule, not the fixpoint-detection rules: both
   are machinery of the reference's loop and are backend constructs in Logicanet.
6. **Elimination is a sequential substitution whose result depends on the order of the body**, and it has a
   defect: record destructuring does not count as progress (`global done`, `rule_translate.py:349`), so
   `Bad(y) :- y == x + 1, T(q, s), {a: x} == F(q)` fails while the same body in another order compiles
   **[V: `d1_global_done.l`]**. With the defect fixed no rule of the corpora changes **[V: `fix_impact.py`]**.
7. **Leftover equalities are semantics.** What elimination cannot substitute becomes a WHERE equality. After a
   record is destructured the equality `r = {a: r.a, …}` stays; in DuckDB it is true for records with NULL fields
   and not true for a NULL record, so it filters rows **[V: §6.4]**. A variable bound to an aggregation and used *n*
   times prints the subquery *n* times **[V: `h2_dup_combine.l`]**.
8. **Aggregation subqueries are decorated before they are extracted**: `Agg(e)` becomes
   `Agg(MagicalEntangle(e, v))` with `v in [0]` added to the body (`dialects.py:342-409`), so every combine has an
   unnesting of `[0]`. Many DuckDB "aggregations" (`Array`, `ArgMax`, `ArgMin`, …) are library predicates that are
   *injected* into the select list; that a column is aggregated is known only from the head, not from the
   expression.
9. **Clear defects**, all verified (§17): the alias collision (`t_0_T`), `..rest` after another field on DuckDB,
   `x in Container(…)`, the hash-seed-dependent message, an assertion for a nested conjunction inside a negation.
10. **The oracle exists as a prototype** (`probes/dump_cq.py`): 351 programs, 327 typed, 4 untyped, 7 type errors,
    8 compile errors and 5 crashes before these passes (as rung 4's dump); 3,511 predicates and 5,324 rules compiled
    one by one: 4,723 structures, 17 nil, 579 elimination errors, 3 type errors of the second pass, 2 errors in a
    combine; 28.1 MiB, 206 s; 40 programs checked under two hash seeds are byte-identical (§15.4).

---

## 1. Where the passes sit

`LogicaProgram.SingleRuleSql(rule, allocator, external_vocabulary, is_combine, must_not_be_nil)`
(`compiler/universe.py:1274-1329`) is the whole of rung 5. In order:

| # | step | code | notes |
|---|---|---|---|
| 1 | allocator | `1278`, `802-803` | `allocator or self.NewNamesAllocator()`: a fresh `NamesAllocator` when none is passed |
| 2 | decorate, combines only | `1280-1281`, `dialects.py:342-409` | `DecorateCombineRule(rule, allocator.AllocateVar())`: consumes one `x_N` first (§7.1) |
| 3 | `ExtractRuleStructure(r, allocator, external_vocabulary)` | `1282-1283`, `rule_translate.py:854-888` | §4 |
| 4 | `RunInjections(s, allocator)` | `1288`, `1197-1272` | §5 |
| 5 | `s.ElliminateInternalVariables(assert_full_ellimination=True)` | `1289`, `rule_translate.py:309-446` | §6; record destructuring on |
| 6 | `s.UnificationsToConstraints()` | `1290`, `rule_translate.py:462-483` | every unification left with `left != right` is appended to `constraints` as `==`; `vars_unification` is not cleared |
| 7 | per-rule type pass, if `ShouldTypecheck()` | `1292-1302` | §10; raises type errors; adds definitions to `required_type_definitions`, rebuilds `typing_preamble` (state of the program, it accumulates over goals) |
| 8 | nil check | `1304-1314` | §9 |
| 9 | `s.AsSql(subquery translator, flag_values)` | `1316-1324`, `rule_translate.py:485-585` | SQL text. Combines are compiled *here*, when the printer reaches them (§7.2); so are the tables the rule reads. A Python `RuntimeError` "maximum recursion" becomes the "too deep" message |
| 10 | second nil check | `1326-1328` | dead: step 8 has returned or raised **[R]** |

Who calls it: `PredicateSql` (`886-932`) once per rule of a predicate (`must_not_be_nil=True` when the predicate
has one rule), and `SubqueryTranslator.TranslateRule` (`1500-1503`) for a combine, with the printing rule's
vocabulary. `PredicateSql` is called for the goal (`1127`), for a CTE (`1453`, and again at `1460` "to add the
required ground dependencies"), for a grounded table (`1394`), for an inline `@NoWith` subquery (`1491`), and for
the iteration closure (`1090-1107`). A rule is therefore compiled once per *reference*: compiling `Test` of
`duckdb_smoothed_winmove_test.l` runs 113 rule compilations for 55 distinct rules, one rule 14 times
**[V: `profile_cq.py`, `out/profile_winmove.txt`]**.

The steps are also the stages of the probes: `cq.py --stages extract,inject,eliminate,typed` prints the structure
after steps 3, 4, 6 and before 9.

---

## 2. `RuleStructure` (`rule_translate.py:187-214`)

| field, in the order of `__init__` | type | filled by | used by |
|---|---|---|---|
| `this_predicate_name` | str | `ExtractRuleStructure` `866` (head name; `Combine` for a combine) | messages, synonym log, `@DifferentiallyPrivate` |
| `tables` | `OrderedDict` alias → predicate name | `ExtractPredicateStructure` `598-599`; replaced as a whole by each injection pass `1206-1271` | FROM in order; nil check; type pass |
| `vars_map` | dict (alias, field) → variable; (`None`, var) → var for an unnesting | `608`, `644`; rebuilt by injection `1219-1266` | type pass (one atom argument per entry); nothing else |
| `vars_heritage_map` | (alias, field) → source text of the argument | `609` | type pass, for error locations. Not carried over by injection: columns of injected tables have `'UNKNOWN_LOCATION'` (`infer.py:592-593`) **[R]** |
| `inv_vars_map` | variable → (alias, field) | `610`, `645`; rebuilt by injection from `vars_map` | the vocabulary: variable → SQL text (`230-243`) |
| `vars_unification` | list of `{left, right}` | bare select variables `869-874`; per column `611-616`; per `==` `675-683`; per inclusion `647-667`; injection `1217`, `1229-1265` | elimination; then constraints |
| `constraints` | list of expressions, each a `call` | `596`, `625-640`, `684-708`; callee's `1511`; `UnificationsToConstraints` | WHERE in order; type pass |
| `select` | `OrderedDict` field → expression | `HeadToSelect` `67-84` | SELECT in order |
| `unnestings` | list of `[variable expression, list expression]` | `646`; callee's `1510` | FROM after the tables, sorted when printed (`265-291`, `542`) |
| `distinct_vars` | list of fields | `884-887`, only if `distinct_denoted`: select keys minus aggregated ones, `sorted(key=str)` | GROUP BY, but in SELECT order (`563-579`): the sorted order is not observable |
| `allocator` | `NamesAllocator` | argument | fresh names |
| `external_vocabulary` | dict variable → SQL text, or `None` | argument: the printing rule's `VarsVocabulary()` for a combine (`expr_translate.py:728-733`) | counts as "extracted" (`244-252`); passed on to tables that are grounded or inline (`528`, `universe.py:1484-1492`) |
| `synonym_log` | variable → list of `LogicalVariable(name, predicate, is_user)` | `ReplaceVariableEverywhere` `292-301`, merged by injection `1512` | only the messages of elimination |
| `full_rule_text` | str | `865` | messages |
| `distinct_denoted` | bool | `880-881` | FROM is printed even without tables (`519-520`); GROUP BY |

`VarsVocabulary()` (`244-249`) is own columns updated with the external vocabulary: **an outer name wins over an
own one**. Names never clash in practice, because a combine uses its parent's allocator. `ExtractedVariables` are
the keys of that vocabulary; `InternalVariables` are all variables mentioned in `select`, `vars_unification`,
`constraints`, `unnestings` (not inside combines, `87-103`) minus the extracted ones.

Expressions are the parser's dictionaries, with whatever `type` the whole-program pass wrote on them (the rule is
deep-copied first, `856`). Substitution puts the *same object* in several places; the printer and the type pass
then visit a shared node once per place.

---

## 3. Fresh names

`NamesAllocator` (`130-170`): `aux_var_num = 0`, `table_num = 0`, `allocated_tables = set()`.

| name | made at | when | reaches SQL | deterministic |
|---|---|---|---|---|
| `x_N` | `AllocateVar` `142-145` (the hint is ignored) | see the order below | only the variable of an unnesting: it is the alias of the FROM item, `(select unnest(…) as unnested_pod) as x_16`, and `x_16.unnested_pod` in expressions. Every other `x_N` is substituted or is the name of a column and printed as `alias.field` | the numbers follow from the rule and from the allocator's state; the state depends on what was compiled before under the same allocator |
| alias `P`, else `t_N_P`, else `t_N` | `AllocateTable(predicate)` `147-166` | one per atom (`598`); one per CTE (`universe.py:1449`) | yes: `target AS alias`, column references, CTE names | same |
| `v # disambiguated with x_N` | `842-843` | variables first mentioned in a combine | no: eliminated; the suffix is cut from messages (`391`, `435`) | **no**: which variable gets which number follows the iteration order of a Python set (`834-836`) |
| fixed: `logica_value`, `atom`, `colN`, `unnested_pod`, `unused_singleton`, `UNUSED_TABLE_NAME`, `MONAD`/`NIRVANA` | `773`, `80`, `60-64`, dialect, `550`, `universe.py:923`, `1314` | | yes | yes |

`AllocateTable` (`147-166`): from the predicate name keep ASCII letters, digits, `_`, `.`, `/`; `.` and `/` become
`_` (a name of 100 characters or more gives an empty suffix). If the result is not empty, not yet allocated and
does not start with a digit, it is the alias. Otherwise the alias is `t_<table_num>_<suffix>` (`t_<table_num>` when
the suffix is empty) and `table_num` is incremented. **The numbered form is not checked against the allocated
set** (defect C2, §17). Examples: `T`, `t_0_T`, `t_1_T`; `` `my.ext/tbl` `` → `my_ext_tbl`, then
`t_2_my_ext_tbl`; `` `9lives` `` → `t_3_9lives`; `=` and `->` → `t_0` **[V: `b2_alias.l`, `f1_agg.l` A7]**.

**Order of allocation for one top-level rule** **[V: `b1_inline_order.l`, `c1_chain.l`]**:

1. disambiguation: one `x_N` per variable introduced inside a combine, combines in pre-order (`817-851`);
2. predicate values, **body before head** (dictionary keys sorted, lists in order, children before parents,
   `750-780`);
3. one per select entry that is a bare variable, in select order (`869-874`);
4. the body's conjuncts in order, the conjuncts made in step 2 last: for an atom its alias, then one `x_N` per
   argument in order (`598-616`); for an inclusion one `x_N` (`643`);
5. `RunInjections`: for each injected callee, in pass order, steps 1 to 4 of the callee's rule;
6. while SQL is printed: for each combine, when the printer reaches it, one `x_N` for the decoration, then steps 2
   to 5 for the combine (no step 1); for each CTE first referenced, its name; then the rules of that CTE with the
   same allocator.

**Lifetime.** `FormattedPredicateSql(name, allocator=None)` (`1114`) passes `None` down, so **each rule of the goal
predicate gets its own allocator** (`1278`), and so does each rule compiled by the iteration closure. Everything
below a rule shares that rule's allocator through the `SubqueryTranslator` (`universe.py:1355-1361`). Consequence: in
`duckdb_diamond_tc_test.l` the same atom `G(b, c)` has the alias `G` in one copy of a rule, `t_4_G`, `t_6_G`,
`t_7_G` in others **[V: `out/r_diamond_tc.txt`]**.

---

## 4. `ExtractRuleStructure` (`rule_translate.py:854-888`)

In order:

1. `copy.deepcopy(rule)` (`856`). The program's rules are never changed by compilation.
2. If the head is not `Combine`: `DisambiguateCombineVariables` (`860-861`, §4.1).
3. `RuleStructure(names_allocator, external_vocabulary)`.
4. `InlinePredicateValues` (`864`, §4.2).
5. `full_rule_text`, `this_predicate_name`.
6. `HeadToSelect` (`867`, §4.3).
7. For each select entry whose expression is a variable: `vars_unification.append({left: that expression, right:
   fresh x_N})` (`869-874`, §4.4).
8. If the rule has a body: `ExtractConjunctiveStructure` over its conjuncts (`875-876`, §4.5).
9. `distinct_denoted`; an aggregated head field without `distinct` is "Aggregating predicate must be distinct
   denoted." (`879-884`). The parser rejects that program first ("Aggregation appears in a non-distinct
   predicate. Did you forget distinct?"), so this error is not reachable from source text
   **[V: `f1b_agg_nondistinct.l`]**.
10. `distinct_vars` (`885-887`).

### 4.1 `DisambiguateCombineVariables` (`817-851`)

`GetTreeOfCombines` (`792-814`) builds a tree: the node of the rule holds the set of variable names mentioned
outside every combine (head included); each `combine` key starts a child node for that combine's rule, recursively.
`Replace(tree, outer)`: the variables *introduced* by a combine are its names minus the names of all enclosing
levels (computed from the names before any renaming); each is renamed, in the whole subtree of that combine
(nested combines included), to `name # disambiguated with x_N`; a name that already has that marker is left alone.
A variable that also occurs outside the combine keeps its name: that is the correlation. Two sibling combines that
use the same local name get two names. The combine itself is extracted later from the already renamed text, which
is why step 2 is skipped for a `Combine` head **[V: `e1_combines.l` Nested, Two]**.

### 4.2 `InlinePredicateValues` (`750-789`)

Walks the whole rule (keys sorted, so `body` before `head`; not into `combine` or `type`), children first. Every
`call` whose name is not a function (`FunctionExists`, `168-170`: in `QL.BasisFunctions()` or a compiled UDF)
becomes a variable: allocate `x_N`; append to the body the conjunct `P(args…, logica_value: x_N)` (a deep copy of
the call with one more argument, whose heritage is the call's); replace `call` by `variable` in place. The new
conjuncts go to the end of the body in allocation order; a rule without a body gets one (`783-789`).

- Which names are functions does not depend on the engine (`docs/model.md`). `Array`, `ArgMax`, `ArgMin`,
  `ArgMaxK`, `ArgMinK`, `->`, `=`, `Num`, `Str`, `NaturalHash`, … are **library predicates** on DuckDB and go
  through this path, also when they stand as the aggregating function of a head: `a? ArgMax= x -> v` gives the
  tables `->` and `ArgMax` and the select entry `a = x_1` **[V: `f1_agg.l` A7]**.
- A user predicate works as an aggregation in the same way: `MySum(x) = Sum(x) + 0; … t? MySum= x` compiles to
  `((SUM(T.col0)) + (0))` **[V: `h2_dup_combine.l` UserAgg]**.
- Calls inside a combine are replaced when the combine is extracted, into the combine's own body.

### 4.3 `HeadToSelect` (`67-84`)

`select[field] = expression` in the order of the head's fields; for an aggregated field the (deep-copied)
aggregating call `Agg(argument)`, and the field is noted as aggregated. A head without fields gets
`atom = "yes"` (`79-80`). A positional field is the integer; it is printed `colN` (`60-64`). `..r` in a head is the
field `*`.

### 4.4 The bare-variable step (`869-874`)

`P(x) :- …` gives `x == x_N`. Its purpose shows when the rule is injected: the callee's elimination (§5.2) replaces
a user variable by the other side of a unification even when that side is an unbound `x_` variable, so every head
variable of a callee ends up named `x_N`. After that no user-chosen name of a callee is left to be confused with
a name of the caller; and a head variable that the body does not bind (`F(x) = x * 2`) survives as a parameter
`x_N` that the caller binds **[V: `a1_basic.l`, `c3_values.l` P1]**. (The parser rejects user variables that
start with `x_`: "Variables starting with x_ are reserved …" **[V: `d5_user_x.l`, first version]**.)

### 4.5 Conjuncts (`588-718`)

| conjunct | condition | effect |
|---|---|---|
| `predicate` | name in `<= < > >= != && \|\| ! IsNull Like Constraint is` `is not ~` (`592-596`) | `constraints.append({'call': c})` |
| `predicate` | any other name | alias; `tables[alias] = name`; per argument in order: `x_N`, `vars_map[(alias, field)] = x_N`, `inv_vars_map[x_N] = (alias, field)`, heritage, and the unification `x_N == argument` (`598-616`). For `..r` with fields before it the "field" is the BigQuery text `(SELECT AS STRUCT alias.* EXCEPT (a,b))` (`601-602`, `173-185`): defect C3 |
| `unification` | either side is a `variable` or a `record` at the top | `vars_unification.append` (`675-683`) |
| `unification` | otherwise | if the two sides differ, the constraint `==(left, right)` (`684-708`) |
| `inclusion` | the list is a call of `Container` | the constraint `In(left: element, right: list)` (`622-641`): defect C4 |
| `inclusion` | otherwise | `x_N`; `vars_map[(None, x_N)] = x_N`; `unnestings.append([x_N, list])`; the unification `element == ValueOfUnnested(x_N)` (`643-667`) |
| `disjunction` | | error "Disjunction is disallowed inside of aggregation and negation, please refactor." (`711-716`) |
| anything else (a nested `conjunction`) | | `assert False, 'Unsupported conjunct: …'` (`718`): defect C7 |

At the top of a rule the parser has already expanded disjunctions and flattened nested conjunctions
**[V: `b6_top_conj.l`]**; both reach this pass only inside a combine, and are found when the combine is compiled,
i.e. while the enclosing rule's SQL is printed **[V: `b5_disj.l`, `b5b_nested_conj.l`]**.

"The two sides differ" is Python `!=` on dictionaries. After type inference every parsed node carries its own
`type` dictionary with a `type_id`, so two parsed expressions are never equal: `3 == 3` stays as the constraint
`(3 = 3)`; with `type_checking: false` it is dropped **[V: `b3c_same_sides.l`, `b3d_same_sides_untyped.l`]**.
The same test is used in elimination (§6.3).

**[V: `b3_classify.l`]** shows every row of the table in one rule.

---

## 5. Injection (`universe.py:1197-1272`, `1506-1512`, `260-267`)

### 5.1 When

A table of the structure is injected iff (`1208-1211`)

- the predicate has **exactly one rule** (`GetPredicateRules`, a scan of `program.rules`),
- that rule is **not `distinct`**, and
- `Annotations.OkInjection` (`260-267`): none of `@OrderBy`, `@Limit`, `@Ground`, `@NoInject`, `@With`.

`@NoWith` does not prevent it. A predicate without rules (an external table) and `nil` are never injected.
**[V: `c2_noninject.l`]**: of `One, Two, Dist, Ordr, Lim, Gr, Ni, Wi, Nw, Nw2, Ext` only `One` and `Nw` are
injected. Nothing else is asked: not whether the callee is recursive (a predicate of a component of depth 0 that
reads itself is injected into itself until the pass count exceeds `sys.getrecursionlimit()`, then "Recursion in
this rule is too deep …", `1201-1205` **[V: `c4_selfinject.l`]**), not whether it is deterministic.

### 5.2 How

`RunInjections` repeats passes until a pass leaves `tables` unchanged (`1270`; `OrderedDict` equality, so order
counts). One pass walks the tables in order and builds `new_tables`; a table that is not injected keeps its place;
for an injected one:

1. `rs = ExtractRuleStructure(rule of the callee, allocator, None)` (`1213-1214`): the callee's rule is extracted
   again for every reference, with fresh names from the caller's allocator (steps 1 to 4 of §3).
2. `rs.ElliminateInternalVariables(assert_full_ellimination=False, unfold_records=False)` (`1215`): §6 without
   record destructuring. A user variable of the callee that cannot be substituted is an error here (§6.5); `x_`
   variables may remain (parameters).
3. `new_tables.update(rs.tables)`: **the callee's tables take the callee's place**, in the callee's order.
4. `InjectStructure(s, rs)` (`1506-1512`): the callee's `vars_map`, `inv_vars_map` are merged in; its
   `vars_unification`, `unnestings`, `constraints` are appended; its `synonym_log` merged.
5. `vars_map` is rebuilt (`1219-1266`): entries of other tables are kept in order; each entry
   `(callee alias, field) → v` is dropped (so `v` is no longer extracted) and replaced by a unification appended
   after the callee's:

| the caller asks for `field` | the callee's select has | unification |
|---|---|---|
| any | that field | `v == rs.select[field]` (`1262-1265`) |
| a field | `*`, not that field | `v == rs.select['*'].field` (a subscript, `1227-1241`) |
| `*` | no `*` | `v == {every select field: its expression}`, fields ordered as `StrIntKey` (positional as three digits, then names; `216-228`, `1242-1246`) |
| anything else | | error "Predicate P does not have an argument F, but this rule tries to access it." (`1247-1260`). With type checking on, the whole-program pass has reported it first; reachable with `type_checking: false` **[V: `c5_missing_arg.l`]** and for `..r` after another field (C3) |

`inv_vars_map` is rebuilt from the new `vars_map`. A callee's tables are looked at in the *next* pass.

So for `A(y) :- B(x, n), …, E(y)` with `B` over `C` over `E` over `T` the tables go
`[B, E]` → `[C, T]` → `[t_0_E, T]` → `[t_1_T, T]`, and the unifications are the caller's, then per injection the
callee's leftovers followed by the bindings, in pass order **[V: `c1_chain.l`]**.

What travels with a callee **[V: `c1_chain.l`, `c3_values.l`, `e1_combines.l` Inj]**:

- its constraints, with its variables already substituted;
- its unnestings (the `(None, x_N)` entries of `vars_map` are merged in);
- its combines, as expressions inside its select, constraints or unifications; their local variables were renamed
  when the callee was extracted, and they are compiled later like the caller's own, correlated to the caller's
  columns after elimination;
- `logica_value` is a select field like any other: `F(x) = x * 2` gives `v_arg == x_13`, `v_value == x_13 * 2`
  with `x_13` the callee's parameter;
- a head expression: `K(a: x + 1, b: y) :- T(x, s), y == x * x` binds the caller's variables to `T.col0 + 1` and
  `T.col0 * T.col0`;
- a repeated head variable (`H(x, x) = …`) leaves the callee's own unification `x_11 == x_12`.

The types on the callee's nodes are those of the whole-program pass for the callee's own text; that is why the
per-rule pass is needed (08 §10.2).

---

## 6. `ElliminateInternalVariables` (`rule_translate.py:309-446`) and `UnificationsToConstraints` (`462-483`)

### 6.1 The algorithm

```
variables := InternalVariables()                       # once, at the start
loop:
  done := True
  drop every unification with left == right            # §6.3
  for u in vars_unification, in list order:            # the list is not changed, its members are
    for (k, r) in [(left, right), (right, left)]:      # direct assignment
      if u[k] == u[r]: continue
      if u[k] is a variable v in `variables`
         and v is not mentioned in u[r] (combines included)
         and ( every variable of u[r] outside combines is extracted
               or v does not start with "x_" ):
        ReplaceVariableEverywhere(v, u[r]); done := False
    if unfold_records:
      for (k, r) in [(left, right), (right, left)]:    # record destructuring
        if u[k] == u[r]: continue
        if u[k] is a record and every variable of u[r] outside combines is extracted:
          AssignToRecord(u[k], u[r])
  if done: check and stop                              # §6.5
```

`AssignToRecord(target, source)` (`347-369`): for each field of the target record in order: if its value is a
variable in `variables` that does not occur in the source, replace it everywhere by the subscript `source.field`;
if its value is a record, recurse with `source.field` as the source.

`ReplaceVariableEverywhere(v, e)` (`292-306`) writes the synonym log (only when `e` is a variable) and replaces
`v` by the object `e` in `unnestings`, `select`, `vars_unification`, `constraints`, in that order, each by a full
walk (`106-127`), **into combines too**. The replacement happens at once, so a later unification of the same pass
already sees it.

Read as rules:

- A **user variable** is replaced by the other side of the first unification (in list order, left side tried
  first) that does not contain it, whatever that side is.
- An **`x_` variable** (a parameter of an injected callee, the column variable of an injected table, the variable
  of a predicate value, a bare select variable) is replaced only by an expression all of whose variables are
  columns, unnestings or outer variables.
- Columns are never replaced. Among several columns unified with one user variable, **the first in list order
  becomes the expression** and the others stay equated to it: `P(x) :- One(x), Two(x), …` with `One` injected
  selects `Two.col0` and has `T.col0 = Two.col0`, … in WHERE **[V: `c2_noninject.l`]**.
- The loop ends after a pass without a direct assignment.

`variables` is not recomputed during the loop; that is sound because a replaced variable does not occur any more
and no new variable appears **[R]**.

### 6.2 Record destructuring

`r == {a: x, b: {c: y, d: z}}` with `r` a column gives `x := r.a`, `y := r.b.c`, `z := r.b.d`, in both directions
of the unification, and the unification stays as `r == {a: r.a, b: {c: r.b.c, d: r.b.d}}`
**[V: `d2_records.l`]**. An argument that is a record literal (`R({a: x, b: "a"})`) is the same case through the
column unification. For a callee it is switched off (`unfold_records=False`, with the comment "TODO: Parameter
unfold_recods just patches some bug"), so a record of a callee is destructured only in the caller, after
injection.

**Defect C1.** `AssignToRecord` says `global done` (`349`) and assigns the module's `done`, not the loop's. A pass
in which only a record was destructured therefore ends the loop. With

```
F(v) = {a: v};
Bad(y)  :- y == x + 1, T(q, s), {a: x} == F(q);     # Found no way to assign variables: y.
Good(y) :- T(q, s), {a: x} == F(q), y == x + 1;     # SELECT ((T.col0) + (1)) AS col0 …
```

the record becomes destructurable only in the third pass; in `Bad` the unification that waits for `x` stands
before it in the list and is not visited again **[V: `d1_global_done.l`]**. With `nonlocal` semantics `Bad`
compiles to the same select, and none of the 5,324 corpus rules changes **[V: `fix_impact.py`,
`out/fix_impact.txt`]**.

### 6.3 Equality of expressions

`u['left'] == u['right']` (`314`, `319`, `340`, `464`) is Python equality of the dictionaries: the same object, or
equal key by key, `type` and `expression_heritage` included. In a typed program a parsed node is equal only to
itself (§4.5). Nodes the compiler makes (`{'variable': {'var_name': …}}` at `611`, `873`, `1232`, `1263`; the
subscripts of `352-357`) have no type and compare by structure. In practice a unification is dropped exactly when
substitution has put the same object on both sides: `x == x` written by the user disappears, because both sides
are replaced by one object **[V: `b3c_same_sides.l`]**.

For the port: two terms are equal iff they are the same occurrence, or both are compiler-made and structurally
equal. Whether an equality is dropped decides whether `col = col` appears in WHERE, which filters NULLs.

### 6.4 What is left

`UnificationsToConstraints` appends `==(left, right)` for every unification whose sides still differ, in list
order, after the constraints that were there. Typical leftovers:

- join conditions: two columns bound to one variable (`T.col1 = t_0_T.col1`);
- a column equated to an expression (`T.col0 = ((t_1_T.col0) + (…))`);
- the record equality of §6.2. In DuckDB `{a: NULL} = {a: NULL}` is true, but for a NULL record
  `r = {a: r.a, b: r.b}` is not true: 1 row against 0 **[V: `struct_null.py`, `out/struct_null.txt`, on
  duckdb 1.5.2; the same statements on the 2.0.1 CLI]**. So the leftover filters NULL records; it must be kept;
- `{a: w} == {a: 5}` leaves `{a: {a: 5}.a} = {a: 5}` **[V: `b3_classify.l`]**.

### 6.5 Errors

After the loop `variables := InternalVariables()`. If it is not empty:

| caller | condition | message |
|---|---|---|
| top level (`assert_full_ellimination=True`, `376-423`) | some left variable, or a synonym of one logged for this predicate, does not start with `x_` | `Found no way to assign variables: a, b.`: those names without the disambiguation suffix, sorted |
| top level | otherwise, the synonym log has user variables (of injected predicates) for the left variables | `While compiling predicate P there was found no way to assign variables: y in rule for G, z in rule for G.` The order is the iteration order of a set: defect C5 |
| top level | otherwise | `AssertionError`: "Logica needs better error messages: purely internal variable was not eliminated. …" **[R]** |
| a callee (`False`, `432-445`) | a left variable does not start with `x_` | `Found no way to assign variables: q. This error might also come from injected sub-rules.` |

**[V: `c6_unassigned.l`, `d5_user_x.l`, `g1_errors.l`]**. The first message names more than the culprit: in
`Free(x, y) :- T(x, s), y == q + 1` it says `q, y`; a function called with too few arguments (`G(x)` for
`G(x, y) = …`) says only `y`, the caller's variable. A function-like predicate compiled as a goal gives the first
message with its parameters. `v.startswith('x_')` at `386` would fail on the integer variable names of a
multi-body aggregation's rule (§8.3) **[R]**.

---

## 7. Combines: aggregation subqueries and negation

A combine is the expression `{'combine': rule}`; the rule has the head `Combine(logica_value? Agg= e)`, is
`distinct`, and its body is the aggregation's body. `~P` is `IsNull(combine Min= 1 :- P)` (02 §1 Stage A); as a
proposition it is a constraint (`IsNull` is in the list of §4.5).

### 7.1 Decoration (`dialects.py:342-409`, DuckDB at `494-495`)

`DecorateCombineRule(rule, v)` on a deep copy, with `v` a fresh `x_N` (`universe.py:1281`):

- the first argument `a` of the aggregating call becomes `MagicalEntangle(a, v)`;
- the conjunct `v in [0]` is appended to the body (a body is made if there is none).

Then the rule is extracted as usual, without disambiguation. So every combine has one unnesting of `[0]` (after
the unnestings of its own body, before those of injected callees), `v` is replaced by
`ValueOfUnnested(x_M)`, and DuckDB prints `(CASE WHEN x_M.unnested_pod = 0 THEN a ELSE NULL END)`
(`dialects.py:478`). The literal `[0]` has no type until the per-rule pass gives it one. The purpose (comment at
`343-346`) is to tie the aggregated expression to a column of the subquery, so that SQL does not take an aggregate
over outer columns only for an aggregate of the outer query. With a library aggregation the wrapper ends up inside
the injected expression: `ARRAY_AGG((CASE …{arg: r, value: r}… END).value order by (CASE … END).arg)`
**[V: `out/r_diamond_tc.txt`, `e1_combines.l`]**.

It assumes that the head's first field is an aggregation whose call has a first argument; otherwise it fails with
a `KeyError`/`IndexError` **[R]**.

### 7.2 When, with what, and correlation

A combine is compiled by the printer of the enclosing structure, `QL.ConvertToSql` at
`expr_translate.py:728-733`: `TranslateRule(combine, self.vocabulary, is_combine=True)`. The vocabulary is the
enclosing structure's `VarsVocabulary()`: **all** its columns and unnestings and everything outer to it, as SQL
text. Consequences:

- The enclosing rule is eliminated first, into the combine's body too. What the combine sees of the outside are
  column variables; they are "extracted" for it and never replaced. Correlation is the text of the outer column in
  the subquery's WHERE (`t_0_T.col1 = T.col1`).
- An equality between an inner and an outer column cannot be substituted (both are columns) and stays as a
  constraint: that is the correlation predicate.
- A variable local to the combine is substituted inside it like any other (`w == y + x, w > 3` →
  `((t_1_T.col0) + (T.col0)) > 3`).
- Nesting: the inner combine gets the outer combine's vocabulary, which includes the outer's own unnesting of
  `[0]` and everything further out. In the corpus dump 1,388 references go one or more levels up, 47 of them two
  or more.
- The combine's result is `(SELECT agg AS logica_value FROM … WHERE …)`: `distinct_denoted` with an aggregated
  only field means no GROUP BY, one row.
- The order in which the combines of a rule are compiled is the printer's: select fields in order, then the
  tables' own compilation, then the unnestings, then the constraints. It matters only for fresh names.
- **A shared combine is compiled once per occurrence.** `Dup(n, m) :- n == Sum{…}, n > 0, m == n + 1` prints the
  subquery three times **[V: `h2_dup_combine.l`]**. With a non-deterministic function the occurrences differ
  (the library says so for `UniqueNumber`, `duckdb_library.py`, the comment above `UnsafeToUseUniqueNumber`).
- A combine inside a `~` constraint (a type annotation) is never compiled, because `~` constraints are not
  printed (`558-560`); 20 such combines in the corpus dump.
- Errors of a combine (a disjunction or nested conjunction in its body, an unassignable variable, a type error)
  surface while the enclosing rule is printed, after that rule's own passes.

**[V: `e1_combines.l` Neg, Agg, Nested, OnlyIn, Local, Inj, Two]**.

### 7.3 The type of what a combine sees

The per-rule pass of the enclosing structure walks into the combine's text and types it, then the combine's own
pass runs on its structure and recalls those types (`remembered_type`). An outer column referenced in the combine
has no atom in the combine's own structure; its type there comes only from that recall
**[V: `cq.py e1_combines.l --pred Two --stages typed`: `x_7:Str` inside the combine]**. In the port the outer
column's type can be handed in directly.

---

## 8. Head aggregation, `distinct`, GROUP BY

### 8.1 What the structure holds

- An aggregated head field `f? Agg= e`, and a functional `P(k) Agg= e` (field `logica_value`), put the *call*
  `Agg(e)` into `select` (the parser has turned `+=` into `Agg+`, `++=` into `Agg++`, 02 §1). After injection the
  select expression of a library aggregation is no call any more (`SqlExpr("argmax({a}, {v})", {…})`).
- `distinct_vars` are the fields that are not aggregated. Nothing in the expression says which fields are
  aggregated; only `HeadToSelect`'s list does, and it is not kept (`distinct_vars` is its complement).
- A `distinct` rule without aggregation has every field in `distinct_vars`.

### 8.2 SQL (`rule_translate.py:563-583`)

GROUP BY is printed iff `distinct_vars` is not empty, with the keys **in SELECT order** (the sorted
`distinct_vars` only filters). DuckDB groups by expression text (`GroupBySpecBy() == 'expr'`,
`dialects.py:513-514`), reusing the SELECT text of each key (`expr_translate.py:532-544`); a string literal key is
printed `(E'lit' || '')` and a number literal `7 + 0` **[V: `cq.py --text` with a key `k: "lit"`]**. All fields aggregated: no GROUP BY, one row. `distinct_denoted`
forces a FROM clause (`(SELECT 'singleton' as s) as unused_singleton` when there is nothing else).

| rule | SELECT … GROUP BY |
|---|---|
| `A1(s, total? += v, k: 7, n? Count= x, z: s ++ "!") distinct :- T(x, s, v)` | `GROUP BY T.col1, 7 + 0, ((T.col1) \|\| (E'!'))` |
| `A3(s) Max= v :- T(x, s, v)` | `MAX(T.col2) AS logica_value … GROUP BY T.col1` |
| `A4() += v :- …` | `SUM(T.col2) AS logica_value`, no GROUP BY |
| `A5(s, x) distinct :- …` | `GROUP BY T.col1, T.col0` |
| `A6(5, 1 + 1, b: s, a: x, mx? Max= v) distinct :- …` | `GROUP BY 5 + 0, ((1) + (1)), T.col1, T.col0` |
| `A7(s, l? List= x, a? ArgMax= x -> v, r? Array= v -> x) distinct :- …` | `ARRAY_AGG(T.col0)`, `argmax(T.col0, T.col2)`, `ARRAY_AGG(T.col0 order by T.col2)` … `GROUP BY T.col1` |

**[V: `f1_agg.l`]**

### 8.3 Multi-body aggregation as it arrives

The parser has rewritten `M(s) += v :- B1; M(s) += 1 :- B2;` (02 §1) into

```
M_MultBodyAggAux(s, logica_value: v) :- B1;
M_MultBodyAggAux(s, logica_value: 1) :- B2;
M(0: $0, logica_value? Agg+= $logica_value) distinct :- M_MultBodyAggAux(0: $0, logica_value: $logica_value);
```

The variables of the third rule are named after the fields: the **integer** `0` for a positional field, the string
`logica_value`. The helper has two or more rules, so it is never injected; it is a CTE, a `UNION ALL` of its
rules. The third rule's `full_text` is the text of the last body **[V: `f1_agg.l` M]**. In a recursive component
the helper is copied per instance (`X_MultBodyAggAux_fN`, §11).

`PredicateSql` refuses several `distinct` rules for one predicate ("For distinct denoted predicates multiple rules
are not currently supported. …", `904-909`); after the parser's rewrite that does not arise in the corpora.

---

## 9. `nil`

`nil` is a predicate without rules that the unfolding of non-diamond recursion puts where a member is read at
level 0 (08 §7.1). A predicate *all* of whose rules read `nil` outside combines is renamed `Nullified…` by the
functor pass (`docs/model.md`); a single rule that reads `nil` stays in the program and is dealt with here
(`universe.py:1304-1314`):

- after injection and elimination, and **after the type pass**, if `'nil' in s.tables.values()`:
  - `must_not_be_nil` (the predicate has one rule): error `Single rule is nil for predicate P. Recursion unfolding
    failed.`;
  - otherwise the rule's SQL is `/* nil */ SELECT NULL FROM (SELECT 42 AS MONAD) AS NIRVANA WHERE MONAD = 0`.
- `PredicateSql` leaves rules whose SQL starts with `/* nil */` out of the union (`913-915`); if none is left:
  `All disjuncts are nil for predicate P.` (`916-919`).
- For a combine the nil query *is* the subquery: no row, so the value is NULL. `~P` at level 0 is true; any
  aggregation over a member at level 0 is NULL, also `Count`, which over an empty relation would be 0 **[R for
  the consequence; V for the text: `out/brief.duckdb_smoothed_winmove_test.txt`, "combine in Combine [nil]"]**.
- A predicate value in an expression (`N() + 1` with `N` nil) is a table `nil` after §4.2, so the rule is nil
  **[V: `out/r_stop_test.txt`]**.
- `nil` that came in through an injected callee counts too (the check is after injection).

In the corpora, typed as DuckDB: 17 nil rules and 2 nil combines, all in the 5 iterative components
(`duckdb_stop_test.l`, `duckdb_smoothed_winmove_test.l`, `duckdb_iteration_closure_test.l`,
`psql_graph_coloring_test.l`), at level 0 and, where a member's level 0 is proven empty, at level 1; none in a
diamond, which reads portals instead **[V: `dump_cq.py`]**. The
`Nullified…` predicates of those programs give the two error messages when compiled as goals.

---

## 10. The per-rule type pass on the structure

Report 08 §10 has the algorithm and its effects. What rung 5 has to supply follows from `BuildQuazyRule`
(`type_inference/research/infer.py:557-611`), which lays the structure out as one dictionary, keys in this order:

| key | built from | typed as |
|---|---|---|
| `quazy_body` | one atom per entry of `tables`, in order; one argument per entry of `vars_map` for that alias (in `vars_map` order), the argument being the column's variable with the heritage of the original argument (`UNKNOWN_LOCATION` for a column of an injected table) | each atom against the signature of its predicate *as it is when the rule is compiled* (after `TypeRepr`, 08 §10.3); a predicate without signature constrains nothing; an argument the signature lacks is "Predicate P does not have argument F, but it was addressed." |
| `select` | a record of the select expressions, in order | a record literal |
| `unnestings` | `{inclusion: {element: variable, list: expression}}` per unnesting, in the structure's order | the list is a list of the element's type |
| `constraints` | the structure's `constraints` list itself | each expression; `==`, comparisons, `~` |

Not visited: `vars_unification` (what is left of it is already among the constraints). Variables are shared by
name over the whole dictionary. Combines inside the expressions are walked like in a rule (their bodies' atoms
too); each combine gets its own pass again when it is compiled (§7.3).

For each node the type of the whole-program pass is first saved, then the node is typed afresh, then the saved
type is unified in as an open type (08 §10.1). The nodes the types are written on are the structure's own
expression nodes, which the printer reads (`expr_translate.py:330`, `573`, `602`, `705`): list literals
(`element_type_name`), `TypeRepr`, the second argument of `Cast`, records.

So the port's second pass needs, per conjunctive query: the tables with the columns used and the signature each
table has in the query's phase (§11.3); the select, unnesting and constraint terms; the rung-4 type of every term
that came from source, as an extra open constraint; and for a subquery the types of the outer columns it
references. Its errors are raised per compiled rule (3 in the corpus dump, all C3).

---

## 11. Recursion

### 11.1 What is compiled

The reference compiles the rules of the unfolded program (02 §3, 08 §7.1). For a diamond component with members
in round order `m1 … mk`:

| predicate | rules | annotation | read by |
|---|---|---|---|
| `X_ROne` (template) | the member's rules with members renamed `…_RZero` | none | nothing: never compiled in a real run |
| `X_portal` | `X_portal(f: TypeRepr("X", "f"), …) :- 1 = 0` | `@Ground(X_portal)` | the step rules |
| `X_diamond` (step) | copy of `X_ROne` reading `…_portal` | `@Ground(X_diamond, X_portal)`: the same table | the final rules; the iteration |
| `X` (final) | copy of `X_ROne` reading `a` if `a` is before `X` in the round, else `a_diamond` | the user's annotations for `X`, nothing else | everything outside; later finals |
| `X_MultBodyAggAux_fN` | a helper's copy, one per instance that reads it | none | its instance |
| `main_before`, `main_fixpoint` | fixpoint detection of an unbounded diamond without stop | `@Ground` | the iteration |

For the iterative style: `X_ifr<i>`, each `@Ground`, level 0 reading `nil`; the final `X := X_ifr<last>()` is a copy
of the last level's rules (reading level last − 1) and **inherits `@Ground`** from it
**[V: `out/r_stop_test.txt`: `@Ground(N)`, `@Ground(S, copy_to_file: …)`]**.

### 11.2 What a step or final rule reads, and what is injected

- **Step.** Tables are `…_portal` for members and ordinary tables otherwise. Portals are grounded, so no member is
  ever injected into a step rule; ordinary single-rule predicates are, as anywhere. The portal's own rule is
  compiled as the grounded table's SQL: `=` is a library predicate and is injected, leaving the constraint
  `1 = 0` and the select of `TypeRepr` calls (`SELECT 0 AS col0 … WHERE (1 = 0)`, `NULL AS col0` for an `Any`
  column) **[V: `out/r1_ring.txt`]**.
- **Final.** Tables are `a` (final) or `a_diamond`. `a_diamond` is grounded. `a` is an ordinary predicate:
  **injected by the rule of §5.1**. Ring `A(x) :- B(x); B(x) :- C(x); C(x) :- A(x), x < 5; C(1);` with round order
  `A, C, B`: `C`'s final rule `C(x) :- A(x), x < 5` has the table `B_diamond` after injection, where the step copy
  has `A_portal`; `Test(x) :- B(x)` reads the CTE `C` because `B` (one rule) is injected too
  **[V: `r1_ring.l`, `out/r1_ring.txt`]**. With `@NoInject(A)` the final rule of `C` reads `A` as a table
  **[V: `r1b_ring_noinject.l`]**: in the diamond style the user's annotations stay on `X` and apply to the final
  only (the flat styles move them to `X_ROne`, `functors.py:485-488`, from where every level and the final
  inherit them).
- **Helpers** have two or more rules and are CTEs inside their instance (`TC_diamond` reads
  `TC_MultBodyAggAux_f3`, whose second rule reads `TC_portal`; `TC` reads `TC_MultBodyAggAux_f4`, whose second
  rule reads `TC_diamond`) **[V: `out/r_diamond_tc.txt`]**.
- **Levels.** Tables are `…_ifr<i-1>`, grounded: never injected. The final is grounded too, so it is never injected
  into its readers. Level 0: §9.
- **Fixpoint detection.** `N_before(..r) :- N_portal(..r)` is `SELECT N_portal.*`; `N_fixpoint()` has no table and
  one constraint, the equality of two `Array` combines over `N_before` and `N_diamond`
  **[V: `cq.py duckdb_diamond_fixpoint_test.l`]**.
- **Consumers.** In `duckdb_diamond_tc_test.l`, compiling `Test` compiles `TC` (a CTE, `distinct`), its helper,
  `G`, `TC_diamond`, its helper, `TC_portal`; the iteration closure then compiles `Stop_diamond` and
  `PrevTC_diamond`, each rule with a fresh allocator. The finals `Stop` and `PrevTC` are not compiled at all:
  nothing reads them **[V: `out/r_diamond_tc.txt`, `out/brief.*.txt`]**.

### 11.3 What differs between phases at this level

| | template | step | final (diamond) | level 0 | level i ≥ 1 | final (iterative) |
|---|---|---|---|---|---|---|
| member atom reads | undefined `X_RZero` | the state table (`X_portal`) | final of an earlier member, state (`X_diamond`) of a later one or of itself | `nil` | the level below | the level below the last |
| member injected | – | never | an earlier final, if one rule, not distinct, not annotated | – | never | never |
| rule dropped / subquery emptied by `nil` | – | no | no | yes | no | no |
| signature of a member atom in the second type pass | none | the final signature (through the portal, 08 §10.3) | final signature, or step signature | none | the level's | the level's |
| the extracted structure (§4) | the same in every phase, up to the names of the tables | | | | | |

Measured on the dump (66 programs with non-socratic unfolded recursion; rules of a member compared between phases
as multisets, machinery names mapped to members) **[V: `check_cq.py`, `out/check_cq.txt`]**:

| compared | same, types included | same shape, types differ | shape differs |
|---|---|---|---|
| diamond: template vs step (160 members) | 105 | 51 | 4 (functor copies, §11.4) |
| diamond: step vs final (160) | 151 | 2 (`rec_cycle_test.l` `A`, `rec_small_cycle_test.l` `A`: 08's D11) | 3 by injection (`rec_cycle_test.l` `B`, `C`, `F`), 4 functor copies |
| iterative: level 0 vs level 1 (13) | 3 | 0 | 10: `nil` (rules dropped, a subquery emptied), 2 of them also functor copies |
| iterative: level i vs level i+1, i ≥ 1 (61) | 51 | 0 | 3 by `nil` one level up (`duckdb_iteration_closure_test.l` `A`, `C`; `duckdb_smoothed_winmove_test.l`'s helper: a member whose level 0 is proven empty, `Nullified…`, is read as `nil` by level 1); 7 functor copies (`psql_graph_coloring_test.l`) |
| iterative: last level vs final (14) | 14 | 0 | 0 |

### 11.4 Functor copies of a recursion

When a user functor copies a recursive predicate (`Test := Closure(R: Parent)`), the reference copies the unfolded
machinery (`Closure_diamond_f…`, and `CompleteFunctorIslands` clones portals); by name these fall onto the same
(member, phase) as the original's, so a phase then holds the rules of two instances
(`sqlite_rec_functor.l`, `sqlite_deep_recursion_test.l`, `neural_functor_walk.l`, `mnist_topology.l`,
`psql_graph_coloring_test.l`). Logicanet copies the component whole (`docs/model.md`) and has one instance per
copy. As for rung 4, these are compared by inclusion, not by equality (§15.4).

### 11.5 The answer for the port

**Is one conjunctive query per clause enough, with table references resolved per phase later?** For the step and
for levels ≥ 1: yes, the query is the clause's query with member atoms bound to the state or to the level below,
and nothing else changes except types. In general: no. The final phase of a diamond injects earlier finals, level
0 drops and empties, and each phase has its own second-pass typing. What *is* shared by all phases is the
extracted structure (§4), which is a function of the clause alone.

**Recommended.** Key the conjunctive query by (clause, phase), the key rung 4 already uses for typings, and build
it as `Eliminate(Inject(Extract(clause), env(phase)))` with one rule for injection and no special case for
recursion:

- `Extract(clause)` once per clause: atoms keep the *predicate name of the clause's text*.
- `env(phase)` resolves a member atom to a **relation reference**:

  | phase | member `a` in a clause of member `p` | injectable |
  |---|---|---|
  | `Step` | `State(a)` | no |
  | `Final` (diamond) | `Final(a)` if `a` is before `p` in the round, else `State(a)` | `Final(a)` by §5.1 applied to `a`'s clauses in their final phase; `State` no |
  | `Level i` | `Level(a, i − 1)`; `Nil` for `i = 0`, and wherever that level of `a` is proven empty (rung 3's nil pass) | no |
  | `Final` (iterative) | `Level(a, last − 1)` | no |
  | outside the component | `Final(a)` | diamond: by §5.1; iterative: no (the final is materialised) |

  and a helper to `Helper(h, phase of the reader)`: a union of the helper's clauses in that phase, never injected.
- A reference to a non-member predicate is `Predicate(name)`, injected by §5.1 or left for rung 6 to place (CTE,
  materialised, inline).

Then rung 6 can build the Fixpoint node of a diamond from rung 5 alone:

| Fixpoint part | from |
|---|---|
| `Members`, order of a round, bound, stop, cadence, fixpoint detection | rung 3 (`RecursiveComponent`) |
| `Init(X)` | the empty relation with the columns of `X`'s first clause's head, in that order, typed by the final signature (the portal rule: `TypeRepr` per field, `1 = 0`); no conjunctive query needed |
| `Step(X)` | the union of the queries (X's clauses, `Step`); for a multi-body aggregation the aggregating query over `Helper(h, Step)`. Every `State(a)` is the member's table *as it is at that moment of the round*: the reference rewrites each table in place, in order (Gauss–Seidel; 02 §3, 03 §1) |
| after the loop, `Final(X)` in round order | the queries (X's clauses, `Final`), with the user's `@OrderBy`/`@Limit` of `X` (they apply to the final only) |
| what the rest of the program reads | `Final(X)` |

For the iterative style the node is the chain the reference builds: levels `0 … ignition − 1` computed once in
order, the loop over the two "halves" (03 §1), and the final as one more application; rung 5 supplies
(clause, `Level 0`), which is special, and (clause, `Level i`), whose structure is the same for every `i ≥ 1`
except where a `nil` moves up a level (§11.3), typed per level.

Two properties make this exact rather than approximate: the structure is independent of the compilation context
(finding 1), and no machinery is injected anywhere except finals by the general rule (§11.2). What the reference
does in addition (the portal as a predicate with a rule, `X_before`, `X_fixpoint`, the stop file) is its way of
running the loop in Concertina and belongs to rung 6/7b.

---

## 12. Errors raised by these passes

In the order they can occur for one rule. "Corpus" counts rules compiled one by one by `dump_cq.py` (5,324 rules
of 331 programs that build).

| pass | message | code | corpus |
|---|---|---|---|
| extract | `Aggregating predicate must be distinct denoted.` | `rule_translate.py:879-884` | 0; unreachable from source (§4) |
| extract | `Disjunction is disallowed inside of aggregation and negation, please refactor.` | `711-716` | 2 rules, raised when the combine is compiled: `rw_dnf_inside_combine.l`, `rw_negation.l` (quirk corpus) |
| extract | `AssertionError: Unsupported conjunct: …` (nested conjunction in a combine) | `718` | 0; **[V: `b5b_nested_conj.l`]** |
| inject | `Predicate P does not have an argument F, but this rule tries to access it. ` (+ a hint that is never printed, because the branch excludes `*`) | `universe.py:1247-1260` | 0 as goals; **[V: `c5_missing_arg.l`, `b4_heads.l` Rest]** |
| inject | `Recursion in this rule is too deep. It is running over Python defualt recursion limit. …` | `1201-1205`, `1516-1521` | 0; **[V: `c4_selfinject.l`]** |
| inject (callee) | `Found no way to assign variables: v. This error might also come from injected sub-rules.` | `rule_translate.py:432-445` | 0; **[V: `c6_unassigned.l` P1]** |
| eliminate | `Found no way to assign variables: a, b.` | `376-396` | 579 rules in 117 programs: function-like predicates compiled as goals (e.g. `psql_flow_test.l` `RandInt`) and 38 library predicates |
| eliminate | `While compiling predicate P there was found no way to assign variables: y in rule for G.` | `397-422` | 0; **[V: `d5_user_x.l` P6]** |
| eliminate | `AssertionError: Logica needs better error messages: purely internal variable was not eliminated. …` | `409-417` | 0 **[R]** |
| types | a type error of the per-rule pass (08 §9, §10.3) | `universe.py:1292-1297` | 3 rules, all C3: `composite_functor_test.l` (2), `nontrivial_restof_test.l` |
| nil | `Single rule is nil for predicate P. Recursion unfolding failed.` | `1305-1309` | the 5 `Nullified…_ifr…` predicates with one rule, as goals |
| print | `Tables with no columns are not allowed in StandardSQL, so they are not allowed in Logica.` | `rule_translate.py:500-505` | 0; unreachable, `HeadToSelect` never returns an empty select **[R]** |
| print | errors of the rule's combines (all of the above, per combine) | `expr_translate.py:728-733` | the 2 disjunctions |
| print | `Rule uses table T, which is not defined. External tables can not be used in 'testrun' mode. …` | `rule_translate.py:525-532` | 0; needs a table alias mapped to an empty string **[R]** |
| print | `There seem to be a circular dependency of In calls. This error might also come from injected sub-rules.` | `265-291` | 0; **[V: `g1_errors.l` Circ]** |
| print | `Unsupported supposedly built-in function: In.` and the printer's other errors (rung 7) | `expr_translate.py:753-757` | not in the dump (no SQL is printed); **[V: `b3b_container.l`]** |

Per predicate (`PredicateSql`, `886-932`), before and around the rules:

| message | code | corpus |
|---|---|---|
| `Predicate P is ordered by columns C which it lacks.` (checked first, only if `P` has a signature) | `861-884` | 10 predicates; 5 of them because `"DESC"` is taken for a column (C11) |
| `For distinct denoted predicates multiple rules are not currently supported. …` | `904-909` | 0 |
| `All disjuncts are nil for predicate P.` | `916-919` | 1 (`NullifiedSmoothedWin_MultBodyAggAux_f2`) |
| `No rules are defining P, but compilation was requested.` | `927-932` | not exercised |

Order: for a predicate, the `@OrderBy` check, then its rules in program order, each through extract → inject →
eliminate → types → nil → print; the first error ends the compilation. A rule's own passes come before the errors
of its combines and of the tables it reads. An error in a predicate that the goal does not reach as a table is
never raised.

---

## 13. Determinism

| what | depends on | observable | verified |
|---|---|---|---|
| suffix number in `# disambiguated with x_N` | `PYTHONHASHSEED` (`834-836`) | no (structure dumps before elimination only) | `hashseed.sh progs/c1_chain.l A`: two different outputs over 8 seeds, the SQL identical |
| order of the variables in "While compiling predicate …" | `PYTHONHASHSEED` (`398-408`) | the message | `g1_errors.l` Unass: 4 orders over 6 seeds |
| `x_N` numbers, aliases, CTE names | what was compiled before under the same allocator | SQL text only | §3 |
| FROM order of independent unnestings | string order of their `x_N` (`279`): `x_10` < `x_9` | SQL text; possibly the row order of a result without ORDER BY | `h1_unnest_order.l`: `P8` unnests `[1, 2]` first, `P9` (one more head column) `[3, 4]` first |
| the structure after elimination, names canonicalised | nothing but the rule, its callees and the annotations | – | `context_check.py`; the dump of 40 programs is byte-identical under `PYTHONHASHSEED=1` and `7` |

Other sets in these passes are used for membership or sorted before use (`390-394`, `435-444`, `887`).

## 14. Cost

- **Elimination dominates.** Each substitution walks `unnestings`, `select`, `vars_unification`, `constraints`
  completely (`106-127`), through shared sub-objects as often as they are referenced; each pass compares every
  unification's two sides deeply and recomputes the variable sets of both sides and `ExtractedVariables()`.
  `docs/robots/sling2.l`, predicate `Robot`: 3 rules, 192 combines, 52 KB of SQL, **3.4 s**, of which
  elimination 2.25 s (786 calls: 195 rules and combines, 591 callees), the type pass 0.66 s, injection without its
  eliminations about 0.2 s **[V: `profile_passes.py`, `out/profile_sling2.txt`]**. Compiling every predicate of
  that file as the dump does, under cProfile, makes 3.06 M `ReplaceVariable` calls for 5,270 substitutions and
  2.04 M `AllMentionedVariables` calls; elimination is 15.0 s of the 20.9 s spent in `SingleRuleSql` there.
- **`psql_flow_test.l` typed as DuckDB is not heavy here**: compiling `Test` takes 0.08 s for 37 rule
  compilations (30 distinct rules), against 0.61 s for building the program **[V: `out/profile_psql_flow.txt`]**.
- **Recompilation.** A callee is extracted and eliminated again at every reference; a CTE's rules are compiled
  again for every parent that references it (`universe.py:1455-1462`); a rule that appears in several unfolded
  copies is compiled per copy. `duckdb_smoothed_winmove_test.l`: 113 rule compilations for 55 distinct rules
  (§1).
- **Corpus.** Compiling every rule of every predicate of the 331 programs twice (once alone, once through
  `PredicateSql`), the library's 40 predicates included each time, takes 177 s of the dump's 206 s; the five
  slowest programs are the `docs/robots` ones at 4 to 5 s.
- **Worst case.** `RunInjections` is bounded by `sys.getrecursionlimit()` passes (1000), each re-extracting
  (`1201`). Elimination is at least quadratic in the number of unifications times the size of the structure, more
  when substituted expressions are shared and grow (each `x := e` copies no text but multiplies the walks).

For the port: memoise the conjunctive query per (clause, phase) (finding 1 makes that sound) and the callee's
injectable form per clause; replace "substitute everywhere" by a binding table read through a resolver (each
variable is bound at most once), with free-variable sets cached per term. Port the algorithm literally first, so
that the oracle holds, then change the data structure under it.

---

## 15. The port

### 15.1 Representation

Rung 5 is a function from (clause of the expanded program, phase) to an immutable **conjunctive query** or a
diagnostic. Nothing in it is a generated name.

```csharp
namespace Logicanet.Compiler.Queries;

public sealed record ConjunctiveQuery(
    Clause Clause, Phase Phase,                 // the key; rung 4's key for typings
    string Head,                                // predicate, or the enclosing clause's for a subquery
    ImmutableArray<TableAtom> Tables,           // FROM, in the reference's order
    ImmutableArray<QueryTerm> Unnestings,       // the lists; position = identity; structure order
    ImmutableArray<QueryTerm> Constraints,      // WHERE, in order; leftover equalities last
    ImmutableArray<SelectColumn> Select,        // head order
    bool Distinct,                              // GROUP BY keys = the non-aggregated columns, in Select order
    QueryTyping Types);                         // side table: term -> LogicaType (second pass)

public readonly record struct TableAtom(RelationRef Relation, ImmutableArray<FieldKey> Columns);
public readonly record struct SelectColumn(FieldKey Field, QueryTerm Term, bool IsAggregated);

public abstract record RelationRef;             // what rung 6 resolves
//   Predicate(name)            a predicate of the program that was not injected (rung 6: CTE, table, inline)
//   External(name)             no clauses: a table of the database
//   State(member)              recursion: the member's current table (the reference's portal / X_diamond)
//   Final(member)              recursion: the member after the loop, when it was not injected
//   Level(member, i), Nil      iterative style
//   Helper(predicate, phase)   the union of a multi-body aggregation's helper clauses in that phase

public abstract record QueryTerm;               // immutable tree
//   ColumnRef(up, table, field)   column `field` of table number `table` of the query `up` levels out
//   UnnestRef(up, index)          the element of unnesting number `index`
//   Number, String, Bool, Null, List, PredicateLiteral
//   Call(name, args), Record(fields), Field(term, name), If(branches, otherwise)
//   Subquery(ConjunctiveQuery, SubqueryKind)   Aggregate | Negation; correlated through `up` >= 1
```

Notes on what the reference forces:

- **`IsAggregated` per select column**, not derived from the term (§8.1).
- **`Columns` per table** in the order the atoms' arguments were written (callee tables: the callee's order):
  the second pass types exactly these, and "does not have argument" comes from here.
- **Constraints are ordered** and may repeat; leftover equalities are part of the meaning (§6.4).
- **A subquery is a query of its own**, held at each place the term occurs (§7.2). Its decoration
  (`MagicalEntangle`, the unnesting of `[0]`) is applied when it is built, as the reference does, so that the
  structure is the oracle's and rung 7 can print the reference's SQL; `SubqueryKind.Negation` is kept on the node
  (from the core program's `NotGoal`/`NotTerm`) so that a later mode may lower it to an anti join. The oracle
  writer prints a negation as `IsNull(combine)` with select `Min(MagicalEntangle(1, …))`.
- **No `vars_unification`, no variables**: an eliminated query has only column and unnest references. A query
  that still has a variable is the diagnostic "Found no way to assign variables".
- **`*`** is a field key (the whole row). `..r` after other fields has no DuckDB form in the reference (C3).

### 15.2 Relation to the earlier rungs

| needs | from |
|---|---|
| the clause: head, goals, terms with source identity | rung 2 (`Clause`, `AtomGoal`, `ConstraintGoal`, `NotGoal`, `UnifyGoal`, `InGoal`, `AggregateTerm`, `NotTerm`). `ConstraintGoal`'s list of names is §4.5's; `AndGoal`/`OrGoal` occur only inside aggregation and negation bodies and are §12's two errors |
| which `CallTerm` is a predicate value | rung 3 `IsFunction` (§4.2) |
| which predicate is injectable: clause count, `distinct`, `@OrderBy`, `@Limit`, `@Ground`, `@NoInject`, `@With` | rung 3 `Predicates`, `Annotations.OkInjection` |
| the phases of a clause, the order of a round, what a member reads | rung 3 `RecursiveComponent` |
| the type of every source term in that phase; the signatures per phase (final, step, level) | rung 4 `RuleTyping`, `Signatures`; the step signature `D_p` and the per-level ones must be kept for the second pass (today `docs/types.md` keeps the final one; "Known gaps" there names the portal's) |
| multi-body aggregation | already in the core program as the parser left it (helper clauses and the aggregating clause, variables named after fields, §8.3) |

### 15.3 Where injection and elimination live

Inside rung 5, behind the query, as a mutable **draft** that never leaves it (the reference's `RuleStructure`):

1. `Draft Extract(clause)`: §4. Memoised per clause; phase-independent. Fresh variables are integers local to
   the draft (no global allocator, no names).
2. `Draft Callee(clause)`: `Extract` + elimination without record destructuring (§5.2 steps 1–2), memoised per
   clause as a template; instantiating it renames its variables. Its diagnostic (§6.5, callee row) is kept and
   raised only when a caller injects it.
3. `Inject(draft, env)`: §5, with `env` deciding per atom (§11.5). Passes until stable; a pass limit with the
   reference's message.
4. `Eliminate(draft)`: §6, literally, with C1 fixed; then leftovers to constraints.
5. `Close(draft)`: variables to `ColumnRef`/`UnnestRef`; subqueries built recursively with the enclosing query as
   outer scope (decorate, extract, inject, eliminate, close); the nil rule (§9).
6. The second type pass (§10) over the closed query, with rung 4's types as open constraints and outer column
   types handed to subqueries; fixes 08's D6 by not going through text.

The public surface is `ConjunctiveQueries.Of(clause, phase)`, lazy, returning the query or the diagnostic; a
predicate-level view (`Of(predicate, phase)`: the `@OrderBy` column check, the rules in order, the nil messages)
mirrors `PredicateSql`. Errors become errors of the program only for what a goal reaches.

Deliberate differences to record in the port's document: C1, C2, C5, C7 fixed; C3, C4 as decided (§16); names
(finding 2); a nested conjunction inside a negation is flattened or rejected with a message (the reference
asserts).

### 15.4 The correspondence oracle

Prototype: `probes/dump_cq.py`, proposed as `tools/reference/dump_cq.py` writing `artifacts/reference/cq/`. Like
`dump_types.py` it reads the manifests of `dump_parse.py`, rewrites every `@Engine` to `"duckdb"`, and builds
`LogicaProgram`.

**Which rules.** *Every rule of every predicate* of `LogicaProgram.rules` that is not an annotation: the
program's, functor copies, the unfolding's machinery, the library's. Not "reachable from `Test` and `@Ground`",
because (a) only 169 of the 331 programs that build have a `Test`; (b) the structure of a rule does not depend on the goal
(finding 1), so nothing is lost; (c) the rules that fail alone (function-like predicates) are data too: the port
must give the same diagnostic when asked for them as goals; (d) machinery the goal would not reach (finals nobody
reads, templates) is covered.

**How.** For each rule the reference's own `SingleRuleSql` runs unchanged up to the printer; `RuleStructure.AsSql`
is replaced, in the dump's process only, by a function that writes the structure and compiles its combines through
the same `SubqueryTranslator.TranslateRule` the printer calls. No SQL is printed and no table is followed, so each
rule is compiled by itself with a fresh allocator. For each predicate `PredicateSql` is run the same way, for the
predicate-level outcome. The replacement is active only while the dump compiles: `LogicaProgram.__init__` compiles
UDFs and neural plans through the same methods. The library text is parsed once and deep-copied per program (an
option turns that off).

**Fresh names are canonicalised away, not kept.** They are deterministic only given the compile path, and the
port has no reason to reproduce an allocator. Every variable left after elimination is a column, an unnesting, or
an outer one, so it is written as a position:

```
structure: {"head": P, "distinct": bool,
            "tables": [{"p": predicate, "fields": [field, …]}, …],     FROM order; fields in vars_map order
            "unnest": [expr, …],                                        structure order (before the printer's sort)
            "where":  [expr, …],                                        in order
            "select": [[field, expr], …],                               head order
            "group":  [field, …]}                                       if distinct: GROUP BY keys in SELECT order
        or  {"nil": true}  or  {"error": {"stage", "type", "message"}}  (a structure may carry "error" too:
                                                                         its combine failed, or the unnest sort)
expr:  {"col": [up, table, field]} | {"unnest": [up, index]} | {"var": name}
     | {"num": text} | {"str": s} | {"bool": b} | {"null": 1} | {"list": [expr]} | {"pred": name}
     | {"call": name, "args": [[field, expr], …]} | {"record": [[field, expr], …]} | {"field": [expr, name]}
     | {"if": [[cond, then], …], "else": expr}
     | {"combine": structure}        (null inside a `~` constraint: the reference never compiles those)
       and "t": the rendered type of the node after the per-rule pass, where it has one
field: a number for a positional field, else the name ("*": the whole row)
```

`up` counts enclosing queries. A positional `table` index makes aliases unnecessary; an index into `unnest` makes
the `x_N` of unnestings unnecessary; `# disambiguated` names cannot occur (they are local to a combine and are
resolved inside it). `stage` is the pass that failed: `extract`, `inject`, `eliminate`, `types`, `sql`
(circular unnestings), `combine`.

**Per program** (`<out>/<corpus>/<path>.json`): `outcome`/`message` as in the types dump; `predicates`:
`[{name, compile: {outcome, type, message}, rules: [{text, …structure}]}]`; `library`: `"standard"` when the 40
library predicates compile as in an empty program (written once, `library_duckdb.json`, 18 KB), else `"own"` and
they are listed; `recursion` (members, visible members, style, round order, socratic, neural) and `origin`:
machinery predicate → `[member, phase]`.

**Mapping machinery back to (clause, phase).** By name, with `dump_types.py`'s `OriginMap`: `X_ROne` →
template, `X_portal` → portal, `X_diamond` → step, `X_ifr<i>`/`X_fr<i>`/`X_r<i>` → level *i*, `X` → final,
`Nullified…` like the name without the prefix, a helper's copy `H_f<n>` → the phase of the rule that reads it.
The same map applied to the `p` of every table turns the reference's table names into relation references:
`TC_portal` → `State(TC)` in a step, `TC_diamond` → `State(TC)` in a final, `TC` → `Final(TC)`,
`TC_MultBodyAggAux_f3` → `Helper(TC_MultBodyAggAux, step)`, `nil` → `Nil`.

**What the test compares**, for each program the reference builds:

| what | how |
|---|---|
| a predicate outside recursion | its rules as a list in program order (as a multiset for functor copies, whose rule order the reference sorts by Python text), each rule: outcome; structure equal, order of `tables`, `where`, `select`, `group` included; `t` on every node |
| its `compile` outcome | equal; message equal for `Found no way to assign variables: …`, the `@OrderBy` check and the type errors; the "While compiling predicate" list as a set (C5) |
| a recursive member | per phase the port keeps (`step`, `final`; `level<i>`, `final`): the multiset of its rules' structures with table names mapped as above equals the port's (clause, phase) queries; helpers under `[helper, phase]` |
| not compared | `template` (never compiled in a real run; optional), `portal` and `X_before`/`X_fixpoint` (backend constructs), `Nullified…` |
| the library | `library_duckdb.json` once; a program with `"own"` on its own |
| crashes and earlier failures of the reference | listed in the test, as for rungs 3 and 4 |

Known divergences the test must name: socratic recursion (20 programs with it; the final is a copy rule; out of
scope); functor copies of a recursion (5 programs; the port's phase must be *among* the reference's rules,
§11.4); the fixed defects (C1 changes no corpus rule; C3 changes the 3 type errors if `..r` is implemented);
neural target rewrites as in rung 3.

**Sensitivity**, as for the earlier rungs: swapping two entries of `where`, changing one `col` index, one `t`, or
the `p` of one table must fail with both sides shown.

**Outcome of the prototype over both corpora** **[V: `out/dump_cq/`, `out/dump_cq.log`, `out/check_cq.txt`]**:

| | count |
|---|---|
| programs | 351: 327 typed, 4 untyped, 7 type errors, 8 compile errors, 5 crashes (the same split as `dump_types.py`) |
| library | 326 standard, 5 own (4 `sqlite_*` programs and `socratic/sqlite_rec_depth.l`, which define a library predicate), 20 not built |
| with unfolded recursion | 86 (54 diamond, 16 neural diamond, 25 socratic, 5 iterative components) |
| predicates compiled | 3,511: 2,911 compile, 600 report an error (584 a rule's own; 10 `@OrderBy`; 6 nil messages) |
| rules compiled | 5,324: **4,723 structures, 17 nil, 579 `eliminate` errors, 3 `types` errors, 2 `combine` errors** |
| structures, combines included | 6,150 (1,425 of them combines) with 4,819 tables, 2,886 unnestings (1,425 of them the `[0]` of a combine), 3,875 constraints; 2,318 distinct, 1,184 group keys |
| combines | 1,449; 1,388 correlated references, 47 two or more levels up; 20 inside `~`; 2 nil |
| free variables left in a structure | 0 |
| size, time | 28.1 MiB in 353 files (largest: `docs/robots/sling2.l`, 2.4 MiB); 206 s |
| stability | a second run reproduces all 5,324 rules (`fix_impact.py` is one); the files of 40 programs under `PYTHONHASHSEED` 1 and 7 are byte-identical |

The 579 `eliminate` errors are function-like predicates (§0.3); 38 more in every program are the library's and
are stored once.

---

## 16. Decisions for the user

1. **SQL text identity.** The reference's aliases, CTE names and the FROM order of independent unnestings follow
   its allocator and cannot be reproduced without reproducing its whole order of compilation (§3, §13).
   *Recommended:* correspondence at rung 5 is the canonical structure (§15.4), at rung 7 the results; Logicanet
   names things itself, deterministically per statement. This needs a yes, because "reproduce exactly" could be
   read as text.
2. **`..rest` after other fields on DuckDB (C3).** The reference only has the BigQuery form and fails.
   *Recommended:* reject with a clear message now (`..r` alone keeps working), implement with DuckDB's
   `* EXCLUDE (…)` later if wanted.
3. **C1 (`global done`).** *Recommended:* fix; it only makes more programs compile, and no corpus rule changes.
4. **A nested conjunction inside a negation or aggregation (C7).** The reference asserts. *Recommended:* flatten
   it (conjunction is associative); the alternative is an error message in the style of the disjunction's.
5. **Shared aggregation subqueries.** The reference prints one subquery per use (§7.2). *Recommended:* keep at
   rung 5 (it is the reference's structure and matters for non-deterministic functions); sharing is an
   optimisation of rung 6 for deterministic subqueries, off in faithful mode.
6. **Types in the oracle.** Compare `t` on every node or only where SQL reads types (lists, records, `TypeRepr`,
   `Cast`)? *Recommended:* every node; relax only if a case shows the reference's type of a compiler-made node to
   be an accident.

---

## 17. Defects of the reference

All verified by running unless marked.

| # | defect | where | evidence | recommendation |
|---|---|---|---|---|
| C1 | Record destructuring does not count as progress of elimination (`global done` instead of the enclosing `done`); a rule compiles or fails with "Found no way to assign variables" depending on the order of its body | `rule_translate.py:349`, `361` | `d1_global_done.l` (`Bad` / `Good`); `fix_impact.py`: fixed, 0 of 5,324 corpus rules change | fix |
| C2 | The numbered alias `t_N_P` is not checked against the allocated names: with a predicate called `t_0_T`, `P(x, y) :- t_0_T(x), T(x), T(y)` loses the table `t_0_T` and returns `(1, 1), (2, 2)` instead of `(1, 1), (1, 2)` | `rule_translate.py:159-164` | `b2b_alias_collision.l` (structure and result) | fix: no name-based aliases in the query; unique aliases at rung 7 |
| C3 | `..rest` after another field uses a BigQuery expression as a column name: for an injectable predicate "Predicate S does not have an argument (SELECT AS STRUCT S.* EXCEPT (a)), but this rule tries to access it."; for a table a type error of the per-rule pass with the same text; without a signature, BigQuery SQL | `rule_translate.py:173-185`, `601-602`; `universe.py:1247-1260` | `b4_heads.l` Rest, `b4b_rest_table.l`; corpus: `composite_functor_test.l`, `nontrivial_restof_test.l` | decision 2 |
| C4 | `x in Container(…)` becomes the constraint `In(…)`, which no dialect table defines: "Unsupported supposedly built-in function: In." (and `Container` takes one argument) | `rule_translate.py:622-641` | `b3b_container.l`, `b3_classify.l` | keep as an error with a clearer message; `x in list` is the working form |
| C5 | The list in "While compiling predicate P there was found no way to assign variables: …" is in set order | `rule_translate.py:398-408` | `g1_errors.l` Unass: 4 different orders over 6 hash seeds | fix: sorted (already decided for hash-seed dependence) |
| C6 | SQL text depends on the compile path and on `x_N` string order: aliases, CTE names, FROM order of independent unnestings | §3, `rule_translate.py:279` | `h1_unnest_order.l`; `out/r_diamond_tc.txt` | do not reproduce (decision 1) |
| C7 | A parenthesised conjunction inside a negation or aggregation is an `AssertionError` | `rule_translate.py:718` | `b5b_nested_conj.l` | fix (decision 4) |
| C8 | `nil` inside an aggregation gives NULL for every aggregate, `Count` included | `universe.py:1314` | SQL text **[V]**, consequence **[R]** | keep in faithful mode: it is what level 0 of the iterative style computes |
| C9 | A typed program keeps `3 == 3` as a constraint, an untyped one drops it (dictionary equality sees the type ids) | `rule_translate.py:684-685` | `b3c_same_sides.l`, `b3d_same_sides_untyped.l` | keep the typed behaviour (occurrence identity, §6.3) |
| C10 | The hint "Are you using ..<rest of> for injectible predicate?" can never be printed (the branch excludes `*`) | `universe.py:1247-1249` | **[R]** | – |
| C11 | `@OrderBy(P, "col0", "DESC")` fails on a typed engine: "Predicate P is ordered by columns DESC which it lacks." (the check knows only lowercase `desc`/`asc`, the clause only uppercase `DESC`) | `universe.py:868-869`, `453-466` | `o1_orderby_desc.l`; 5 corpus predicates when typed as DuckDB | fix, in rung 6 where `@OrderBy` is printed |

Also noticed, not counted: `DecorateCombineRule` indexes the first argument of the aggregating call without a
check **[R]**; `violators` filtering calls `startswith` on variable names that may be integers (§8.3) **[R]**;
the second nil check and two error messages are unreachable (§1, §12) **[R]**; a grounded or inline table
compiled from inside a subquery is given the subquery's outer vocabulary (`rule_translate.py:528`,
`universe.py:1484-1492`), harmless because names do not clash **[R; consistent with `context_check.py`]**.

---

## 18. What is not verified

- **The printer's traversal.** The dump compiles the combines of a structure in the order select, unnestings,
  constraints, each expression completely. The real printer may skip a subexpression (a field of a record literal
  that is subscripted away) or convert one twice; a combine in such a place would be compiled a different number
  of times, and an error in it might not be raised. No corpus case is known; `context_check.py` compares
  structures that reach the real printer with the dump's and finds all of them, which bounds this to combines the
  printer skips.
- **Equality of expressions (§6.3)** was read from the code and checked on three cases; a case where two distinct
  compiler-made nodes are structurally equal and decide the outcome was not constructed.
- **The vertical and horizontal styles** do not occur when the corpora are typed as DuckDB (they need
  `mode: null`); §11 covers diamond and iterative only. By reading, vertical levels are CTEs, not grounded, so a
  single-rule member could be injected across levels there.
- **Socratic and neural recursion**: structures are in the dump, phases were not compared (socratic) or were
  compared as ordinary diamonds (neural).
- **`C8`'s consequence** (NULL where a count would be 0) was not run to a result.
- **`AssertionError` "purely internal variable was not eliminated"** and the "Rule uses table … not defined"
  message were not reached.
- **Cost** was measured on one heavy predicate and the corpus total; no synthetic worst case was built.
- **`type_checking: false`** programs (4) are in the dump without types; §4.5's difference for untyped programs
  is the only behaviour checked for them.
- The whole analysis is for the DuckDB dialect; `DecorateCombineRule`, `GroupBySpecBy` and the unnest phrase differ
  per dialect.

---

## 19. Probes

All under `probes/cq/`. Run with `python -X utf8 -B`.

| file | what |
|---|---|
| `cqlib.py` | loads a program as the compiler does; `Capture` wraps `SingleRuleSql`, `ExtractRuleStructure`, `RunInjections`, `UnificationsToConstraints`, `AsSql` and records each structure at four stages as a tree (combines and compiled tables as children) |
| `cq.py <file.l> --pred P [--stages extract,inject,eliminate,typed] [--sql] [--full-sql] [--no-tables] [--brief] [--rules REGEX] [--native]` | prints those structures; `--brief` one line per compiled rule with the tables it reads before and after injection |
| `run.py <file.l> <Pred>` | runs a program through the reference and Concertina on DuckDB 1.5.2 (stop files redirected to `out/tmp`) |
| `hashseed.sh <file.l> <Pred>` | the same `cq.py` output under 8 hash seeds |
| `run_all.sh` | regenerates `out/<program>.<Pred>.txt`, `out/brief.*.txt`, `out/profile_*.txt` |
| `profile_cq.py`, `profile_passes.py` | calls and wall time of the passes for one predicate; how often each rule is compiled |
| `dump_cq.py --out DIR [--only REGEX] [--no-types] [--no-library-cache]` | **the oracle prototype** (§15.4). `out/dump_cq/` (28.1 MiB), `out/dump_cq.log` |
| `check_cq.py DIR [--list-phase-diffs]` | outcome counts, errors by message, shapes, phase comparison. `out/check_cq.txt` |
| `phase_diff.py DIR <corpus path> <member> [phaseA phaseB]` | the rules of one member per phase, as text |
| `context_check.py [REGEX] [--goal Test]` | finding 1: structures compiled from a goal are among those of the rules compiled alone. `out/context_check_all.txt` |
| `fix_impact.py` | C1 fixed in memory, the dump run again and compared. `out/fix_impact.txt` |
| `struct_null.py` | §6.4: the leftover record equality and NULL in DuckDB. `out/struct_null.txt` |

Programs in `progs/` (outputs `out/<name>.<Pred>.txt`):

| program | shows |
|---|---|
| `a1_basic.l` | the stages on one rule with a function, a view and a join |
| `b1_inline_order.l` | order of fresh names: body before head, bare select variables after |
| `b2_alias.l`, `b2b_alias_collision.l` | aliases; C2 |
| `b3_classify.l`, `b3b_container.l`, `b3c_same_sides.l`, `b3d_same_sides_untyped.l` | classification of conjuncts; C4; C9 |
| `b4_heads.l`, `b4b_rest_table.l` | empty head, `..r`, repeated variables; C3 |
| `b5_disj.l`, `b5b_nested_conj.l`, `b6_top_conj.l` | disjunction and conjunction inside a negation (C7) and at the top |
| `c1_chain.l` | injection through four predicates with an unnesting and a combine; pass order |
| `c2_noninject.l` | every reason not to inject |
| `c3_values.l` | functions, head expressions, record arguments, `*` in callee and caller |
| `c4_selfinject.l`, `c5_missing_arg.l`, `c6_unassigned.l`, `d5_user_x.l`, `g1_errors.l` | the errors of §6.5 and §12; C5 |
| `d1_global_done.l` | C1 |
| `d2_records.l` | record destructuring |
| `e1_combines.l` | negation, aggregation, nesting, correlation, a combine in an injected callee |
| `f1_agg.l`, `f1b_agg_nondistinct.l` | head aggregation, GROUP BY, library aggregates, multi-body aggregation |
| `h1_unnest_order.l`, `h2_dup_combine.l` | C6; duplicated subqueries; a user predicate as aggregation |
| `o1_orderby_desc.l` | C11 |
| `r1_ring.l`, `r1b_ring_noinject.l` | injection of finals in a diamond; `@NoInject` on a member |

Corpus programs used directly: `integration_tests/duckdb_diamond_tc_test.l` (`out/r_diamond_tc.txt`),
`duckdb_stop_test.l` (`out/r_stop_test.txt`), `duckdb_diamond_abc_test.l`, `duckdb_diamond_fixpoint_test.l`,
`duckdb_diamond_stop_order_test.l`, `duckdb_smoothed_winmove_test.l` (`out/brief.*.txt`), `rec_cycle_test.l`
(`phase_diff.py`), `psql_flow_test.l`, `docs/robots/sling2.l` (profiles).
