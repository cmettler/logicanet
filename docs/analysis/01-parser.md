# Logica parser analysis (groundwork for the C# "Logicanet" port)

Scope: `D:\repos\logica\parser_py\parse.py` (1919 lines), `parser_cpp\logica_parse.cpp` (2742 lines),
`parser_cpp\logica_parse_cpp.py`, `parser_cpp\compare_integration_parse.py`, `syntax\`, `docs\syntax.md`,
and the call boundary in `logica.py` / `compiler\universe.py`.

How things were verified:

- **Read**: all of `parse.py`, `logica_parse_cpp.py`, `compare_integration_parse.py`; about 60 % of `logica_parse.cpp`
  (all structural parts, lexing, splitting, literals, record internals, calls, infix, head, rule, imports, C ABI).
- **Executed** (Python 3.12, `python -B`, nothing written into `D:\repos`): about 150 probe programs, every `*.l` file in the repo
  (310 files: 307 parse, 3 fail for import-path reasons), and synthetic scaling tests.
- **Not executed**: the C++ parser. No `g++`/`clang++`/`cl` on this machine. Every statement about C++ behaviour
  comes from reading the source and is marked *(read, not run)*.

Citations are `parse.py:LINE` unless prefixed `cpp:` (= `parser_cpp/logica_parse.cpp`).

---

## 0. Executive summary

1. **There is no tokenizer and no grammar.** The parser is a cascade of "try this shape, else the next" functions.
   Each one works by splitting the text on a separator at bracket depth 0 (`SplitRaw`, parse.py:309) and recursing on the pieces.
   The language is therefore defined operationally by (a) the order of the attempts and (b) the split rules.
   A faithful port has to reproduce both.
2. **The parser emits plain nested dicts/lists**, shaped like a protobuf JSON encoding
   (`{'literal': {'the_number': {'number': '1'}}}`). Kind = which key is present.
3. **A lot of desugaring happens inside the parser**: negation, `=>`, functors `:=`, `-->`, `order_by`/`limit`,
   array subscripts, all three combine spellings, DNF expansion of `|` into several rules, multi-body aggregation
   (auxiliary predicates), aggregation operators into calls, import prefixing.
4. **Source positions**: every string slice is a `HeritageAwareString` carrying `(start, stop, heritage)`.
   The heritage root is the *statement text after comment removal*, not the file. Offsets into the original file are lost.
5. **Performance**: quadratic in infix-chain length and in nesting depth, exponential in DNF. 310 files take 33 s in Python
   (avg about 107 ms; 0.84 s for a 5.3 KB file). A 100-term `a + a + ...` chain crashes with `RecursionError`.
6. **parser_cpp** is a line-by-line C++20 port of the same algorithm, opt-in through `LOGICA_PARSER=CPP`.
   It is checked for structural equality of the rule list on `integration_tests/*.l`.
   Reading it shows several divergences (section 5).
7. **Recommendation**: port the algorithm 1:1 first on spans with a precomputed bracket map, lock it down by
   differential testing against `python logica.py X parse` JSON, and only then consider a Pratt parser.

---

## 1. Grammar (as the parser actually accepts it)

### 1.1 Pre-processing and lexical layer

All lexical knowledge lives in one generator, `Traverse` (parse.py:147-251). It walks characters and yields
`(index, state, status)`, where `state` is a string used as a stack.

| State char | Meaning | Opens on | Closes on | Notes |
|---|---|---|---|---|
| `(` `{` `[` | bracket | the char | matching closer | wrong closer yields `Unmatched` and stops (parse.py:242-250) |
| `"` | double-quoted string | `"` | `"` | no escapes; newline inside yields `EOL in string` (parse.py:185-190) |
| `'` | single-quoted string | `'` | `'` | `\` pushes a one-char escape state (parse.py:191-198) |
| `` ` `` | backtick name | `` ` `` | `` ` `` | no escapes (parse.py:199-202) |
| `3` | triple-quoted string | `"""` | `"""` | raw, multi-line (parse.py:203-210, 224-229) |
| `#` | line comment | `#` | `\n` | chars not yielded; the newline is yielded (parse.py:178-184, 220-223) |
| `/` | block comment | `/*` | `*/` | chars not yielded; not nested (parse.py:211-217, 236-240) |

Brackets are tracked only outside strings, backticks and comments. Unclosed brackets are *not* reported by `Traverse`.

Pipeline in `ParseFile` (parse.py:1782-1919):

1. If `LOGICA_PARSER=CPP`, delegate everything to the C++ library (parse.py:1785-1790).
2. `EnactIncantations` on the **raw** text of the main file, comments included (parse.py:1792-1794, 129-133).
   The magic sentence `Signa inter verba conjugo, symbolum infixus evoco!` sets the module global `TOO_MUCH = 'fun'`.
   It is never reset, so it stays on for the rest of the process.
3. `RemoveComments` (parse.py:254-263) keeps only yielded characters. `#` comments leave their newline.
   `/* */` comments disappear with **no replacement character**: `a/* */b` becomes the variable `ab` (verified).
   Errors here: `Parenthesis matches nothing.` and `End of line in string.`
4. `Split(s, ';')` at depth 0 (parse.py:1801). Each statement is `Strip`ped: whitespace and redundant outer parentheses
   are removed (parse.py:288-296), so `(Q(x) :- A(x));` is accepted. Empty statements are skipped.
5. Each non-import statement is re-wrapped as a fresh `HeritageAwareString` (parse.py:1823-1830), which resets its
   heritage root to the statement itself.

The three core helpers:

- `SplitRaw(s, sep)` (parse.py:309-349): split where `state == ''` and the text matches `sep`.
  - Not if the char before or after the separator is `|` (the "terrible hack" for `||`, applied to **every** separator, parse.py:332-336).
  - If `sep.isalnum()`, not if the neighbour on either side `isalnum()` (parse.py:337-342). `_` is *not* alphanumeric.
- `Split` = `SplitRaw` + `Strip` on every part (parse.py:352-354).
- `IsWhole(s)` (parse.py:266-272): a full traversal ending with `OK` and empty state.

### 1.2 EBNF

Notation: `x?` optional, `x*` repetition, `'t'` literal text, `ws` whitespace. Splits happen only at bracket depth 0
and outside strings/backticks. Every operand of a split is `Strip`ped, which is how parentheses group.

```ebnf
program        ::= statement ( ';' statement )* ';'?
statement      ::= import | function_def | functor_def | rule | (* empty *)

(* tried in this order: parse.py:1808, 1823, 1828, 1830 *)
import         ::= 'import ' dotted_path '.' Name ( ' as ' Name )?            (* 1381-1396 *)
function_def   ::= call '-->' expression                                      (* 1276-1289 *)
functor_def    ::= PredLiteral ':=' call                                      (* 1236-1273 *)
rule           ::= head ( ':-' proposition )?                                 (* 1321-1373 *)

head           ::= head_call value? 'distinct'?
                   ( 'order_by' '(' record_internals ')' )?
                   ( 'limit'    '(' record_internals ')' )?
                   'shouldbe'? 'cantbe'? 'couldbe'?                           (* 1329-1355 *)
value          ::= '=' expression                (* functional value: field 'logica_value' *)
                 | agg_op '=' expression         (* aggregating value; implies distinct *)   (* 1190-1233 *)
agg_op         ::= any text without a depth-0 '='   (* '+', '++', 'Max', 'ArgMin', 'List', a user predicate ... not validated *)

head_call      ::= call_name '(' record_internals ')'     (* aggregated fields allowed here only *)
call           ::= call_name '(' record_internals ')'     (* NO whitespace between name and '(' *)
call_name      ::= [A-Za-z0-9@_.${}+`-]+     (* 865-916; rejected if it starts with '-' and contains an alphanumeric or '_' *)
                 | '`' anything '`'          (* backticks stay in the name; `=` and `~` are unwrapped to = and ~ *)
                 | '!' | '++?' | '->'

record_internals ::= (* empty *) | field_value ( ',' field_value )*          (* 414-521 *)
field_value    ::= '..' expression               (* rest-of: field '*'; must be last; not inside {...} *)
                 | field ':' expression          (* named *)
                 | field ':'                     (* shorthand: the value is the variable named like the field *)
                 | field '?' agg_op '=' expression   (* aggregated field; rule heads only *)
                 | expression                    (* positional: field = 0-based index; only before any named field *)
field          ::= any text without a depth-0 ':'    (* not validated; conventionally [a-z_][a-z0-9_]* or `Backticked` *)

proposition    ::= disjunction                                                (* 981-1022 *)
disjunction    ::= conjunction ( '|' conjunction )*      (* '|' not adjacent to another '|' *)
conjunction    ::= atom ( ',' atom )*
atom           ::= '(' proposition ')'
                 | proposition '=>' proposition          (* exactly one depth-0 '=>' *)
                 | call
                 | expression '&&' expression | expression '||' expression
                 | expression '==' expression            (* exactly one depth-0 '==': unification *)
                 | expression ' in ' expression          (* exactly one: inclusion *)
                 | expression ws agg_op '=' agg_body     (* concise combine: x Sum= (e :- body) *)
                 | infix                                 (* any operator of 1.3, including '~' and '=' *)
                 | '~' proposition                       (* negation *)
agg_body       ::= expression ( ':-' proposition )?

expression     ::= 'combine ' agg_op '=' expression ( ':-' proposition )?     (* 717-731 *)
                 | 'if' ws expression 'then' expression
                   ( 'else if' expression 'then' expression )* 'else' expression   (* 779-794 *)
                 | number | string | list | 'true' | 'false' | 'null' | PredLiteral
                 | variable
                 | '{' record_internals '}'
                 | proposition '=>' proposition
                 | call
                 | call_name '{' agg_body '}'            (* ultra-concise combine: Sum{x :- T(x)} *)
                 | infix                                 (* without '~' *)
                 | expression '.' [a-z0-9_]+             (* subscript / field access *)
                 | '~' proposition
                 | call_name '[' expression ( ',' expression )* ']'   (* array subscript *)
                 | '(' expression ')'
(* attempt order is exactly the order above: parse.py:817-855 *)

list           ::= '[' ( expression ( ',' expression )* )? ']'               (* no trailing comma *)
variable       ::= [a-z_][a-z0-9_]*       (* not starting with 'x_'; no uppercase anywhere *)   (* 524-531 *)
PredLiteral    ::= [A-Z][A-Za-z0-9_]* | 'nil' | '++?'                         (* 600-607 *)
number         ::= text t such that Python float(t) succeeds after dropping one trailing 'u', or '∞'   (* 534-544 *)
string         ::= '"' [^"\n]* '"'              (* no escapes at all *)
                 | "'" ( [^'\\] | '\\' any )* "'"    (* Python escapes, via ast.literal_eval *)
                 | '"""' any-text-without-""" '"""'  (* raw, may span lines *)       (* 548-573 *)
comment        ::= '#' [^\n]* | '/*' ... '*/'
```

Constructs that are **not** in the language: `..` ranges (the token exists only as the rest-of prefix in a record),
string escapes in `"..."`, hex/octal numbers, uppercase in variables, trailing commas, any type-annotation syntax
other than the ordinary infix `~`.

`@Engine(...)`, `@Ground(...)`, `@OrderBy(...)` and so on are ordinary head-only rules whose name contains `@`.
`SqlExpr(...)` is an ordinary call. `${flag}` substitution is not handled in the parser; `$name` on its own is not an
expression (verified: `Could not parse expression of a value.`).

### 1.3 Infix operators

`ParseInfix` (parse.py:632-687) walks this list in order. The **first** operator that occurs at depth 0 wins, and the text
is split at its **last** occurrence. Earlier in the list therefore means looser binding, and every operator is
left-associative. Every operator has its own level.

| Level (loosest first) | Operator | AST `predicate_name` |
|---|---|---|
| 1 | `\|\|` | `\|\|` |
| 2 | `&&` | `&&` |
| 3 | `->` | `->` |
| 4 | `==` | `==` |
| 5 / 6 | `<=` / `>=` | same |
| 7 / 8 | `<` / `>` | same |
| 9 | `!=` | `!=` |
| 10 | `=` | `=` |
| 11 | `~` | `~` (propositions only; excluded in expressions, parse.py:843) |
| 12 | ` in ` (spaces required) | `in` |
| 13 | ` is not ` | `is not` |
| 14 | ` is ` | `is` |
| 15 | `++?` | `++?` |
| 16 | `++` | `++` |
| 17 | `+` | `+` |
| 18 | `-` | `-` |
| 19 | `*` | `*` |
| 20 | `/` | `/` |
| 21 | `%` | `%` |
| 22 | `^` | `^` |
| 23 | `!` | `!` |

- Unary operators are `-` and `!`. They apply only when the text to the left of the *last* occurrence is empty
  (parse.py:663-667). The result is a call with one positional argument.
- "Fun" mode prepends, as the loosest operators: `---`, `-+-`, `-*-`, `-/-`, `-%-`, `-^-`, `◇`, `○`, `♡`, `⊕`, `⊗`
  (parse.py:634-638). It also enables `<=>` at proposition level (parse.py:990-993).
- At proposition level the list `['&&', '||']` is tried first (parse.py:1004), which makes `&&` **looser** than `||`
  there. This is the reverse of the expression-level order.

### 1.4 Desugared in the parser vs. left to the compiler

| Surface | Parser output | Where |
|---|---|---|
| `~P` | `IsNull(combine Min= 1 :- P)` as `predicate` | 1094-1153 |
| `A => B` | `~(A, ~B)` | 1047-1068 |
| `A <=> B` (fun mode) | `(A => B), (B => A)`; each side is parsed twice | 1071-1083 |
| `P := F(A: B)` | rule with head `@Make(P, F, {A: B})` | 1236-1273 |
| `F(x) --> e` | `@CompileAsUdf(F)` + `F(x) = e` (re-parsed from concatenated text) | 1276-1289 |
| `order_by(...)`, `limit(...)` | extra rules `@OrderBy(P, ...)`, `@Limit(P, ...)` emitted **before** the rule | 1751-1778, 1832 |
| `a[i, j]` | `Element(Element(a, i), j)` | 932-968 |
| `combine Op= e :- b`, `x Op= (e :- b)`, `Op{e :- b}` | one rule-shaped `combine` node | 690-809 |
| `F(x) = e` | extra head field `logica_value` | 1213-1219 |
| `F(x) Op= e` | head field `logica_value` with aggregation; `distinct_denoted` | 1221-1233 |
| Body with `\|` | DNF: one rule per conjunction | 1626-1686 |
| Several rules for one aggregating predicate | `P_MultBodyAggAux` rules + one aggregating rule `P` appended at the end | 1490-1623 |
| `{operator, argument}` | `{expression: call}` with `+` → `Agg+`, `++` → `Agg++`, `*` → `` `*` `` | 1689-1748 |
| Imports | predicate renaming with file prefix, rule lists concatenated | 1843-1912 |

Left to the compiler: the meaning of every operator call, type annotations (`x ~ T` is just predicate `~`),
all `@` annotations, functor expansion, `couldbe`/`cantbe`/`shouldbe` flags, and `disjunction` or nested `conjunction`
nodes **inside combine bodies and negations** (DNF runs only over the top-level rule body; verified that
`combine Sum= y :- A(y) | B(y)` keeps a `disjunction` node).

---

## 2. AST schema

Verified empirically: every key set below was observed across 4191 rules from 307 files, plus probes.
Types: `HAS` = `HeritageAwareString` (a `str` subclass with `.start`, `.stop`, `.heritage`).

### 2.1 Top level

```
ParseFile(...) -> {
  'rule': [Rule],                       # main: own rules, then each imported file's rules
  'imported_predicates': [ {'file': str, 'predicate_name': str, 'synonym': str | None} ],
  'predicates_prefix': str,             # '' for main, e.g. 'Canada_' for an imported file
  'file_name': str                      # 'main' or the dotted import path
}                                                                       (parse.py:1916-1919)
```
Almost all callers use only `['rule']`.

### 2.2 Final form (what the compiler receives)

```
Rule {
  'head': Call,
  'body'?: {'conjunction': {'conjunct': [Proposition]}},   # always this shape after DNF, even for one conjunct
  'full_text': HAS,                                        # statement text, comment-stripped
  'distinct_denoted'?: True,
  'couldbe_denoted'?: True, 'cantbe_denoted'?: True, 'shouldbe_denoted'?: True,
  'orderby_denoted'?: Record, 'limit_denoted'?: Record     # stay on the rule; fields already shifted by +1
}

Call   { 'predicate_name': str | HAS, 'record': Record }
Record { 'field_value': [FieldValue] }
FieldValue {
  'field': int | str | HAS,       # int = positional index; '*' = rest-of; 'logica_value' = function value;
                                  # 'left'/'right' = infix operands
  'value': {'expression': Expression} | {'aggregation': Aggregation},
  'except'?: [str | HAS]          # only with field '*': fields already listed ('col0' for positional 0)
}
Aggregation { 'expression': Expression(call), 'expression_heritage': HAS }

Expression = exactly one kind key + optional 'expression_heritage': HAS
  { 'literal':     Literal }
  { 'variable':    {'var_name': str | HAS | int} }
  { 'call':        Call }
  { 'record':      Record }
  { 'subscript':   {'record': Expression, 'subscript': {'literal': {'the_symbol': {'symbol': HAS}}}} }
  { 'combine':     Combine }
  { 'implication': {'if_then': [{'condition': Expression, 'consequence': Expression}], 'otherwise': Expression} }

Literal = exactly one of
  {'the_number':    {'number': str}}            # source text kept: '-5', '1e3', 'inf', '1_000'; '∞' becomes '-1'
  {'the_string':    {'the_string': str}}
  {'the_bool':      {'the_bool': 'true' | 'false'}}
  {'the_null':      {'the_null': 'null'}}
  {'the_list':      {'element': [Expression]}}
  {'the_predicate': {'predicate_name': str}}
  {'the_symbol':    {'symbol': str}}            # only inside subscript

Combine {                                      # rule-shaped
  'head': {'predicate_name': 'Combine',
           'record': {'field_value': [{'field': 'logica_value', 'value': {'aggregation': Aggregation}}]}},
  'distinct_denoted': True,
  'full_text': HAS,
  'body'?: {'conjunction': {'conjunct': [Proposition]}}
}

Proposition = exactly one of
  {'predicate':   Call}
  {'unification': {'left_hand_side': Expression, 'right_hand_side': Expression}}
  {'inclusion':   {'element': Expression, 'list': Expression}}
  {'conjunction': {'conjunct': [Proposition]}}    # nested ones survive only inside combine/negation bodies
  {'disjunction': {'disjunct': [Proposition]}}    # survives only inside combine/negation bodies
```

### 2.3 Intermediate form (between the parse functions and the three rewrites)

- A rule `body` is any `Proposition` (parse.py:1368).
- An aggregation is `{'operator': str, 'argument': Expression, 'expression_heritage': HAS}` (parse.py:497-501, 695-699, 1224-1228).
  `AggergationsAsExpressions` (sic) turns it into `{'expression': {'call': {...}, 'expression_heritage': h}, 'expression_heritage': h}`
  (parse.py:1703-1737). The same heritage ends up at two levels.

### 2.4 Details the C# types must allow for

- **`var_name` can be an `int`.** The multi-body aggregation rewrite builds variables named after the field, and the field
  may be positional (parse.py:1541, 1595, 1615). Observed 378 times in the corpus, e.g. `{"variable": {"var_name": 0}}`.
- **`field` is `int` or string**, and `predicate_name` on `Combine`/`@Make`/`IsNull`/`Element` nodes is a plain `str`.
- **`expression_heritage` is missing on synthesised nodes**: the literal `1` and the `combine` inside a negation
  (parse.py:1112-1153), pass-through variables of multi-body aggregation, the `@Make` applicant and argument record
  (parse.py:1250-1259), the inner `Element` call of a multi-index subscript (parse.py:958), `@OrderBy`/`@Limit` first argument.
  `type_inference/research/infer.py:648-650` already tolerates this.
- **Backticks are kept** in names and fields: `` `a.b-c.d`(x) `` gives `predicate_name` `` "`a.b-c.d`" ``; `` Q(`A`: 1) `` gives field `` "`A`" ``.
- **Aliasing**: `AnnotationsFromDenotations` puts the *same* field-value dicts into the `@OrderBy` rule and into
  `rule['orderby_denoted']`, after shifting the field index in place (parse.py:1752-1775).
  Imported rules are appended to main's list without copying (parse.py:1912).
- **Number text is not normalised** and the trailing `u` is dropped (`5u` → `'5'`).

### 2.5 Heritage and errors

`HeritageAwareString` (parse.py:51-97): slicing returns a new instance with `start`/`stop` adjusted and the same `heritage`.
`Pieces()` returns `(before, self, after)`; `Display()` renders them with the middle in bold.

- Root for all nodes of a rule = the statement text (comment-stripped, stripped of outer whitespace/parens).
  `rule['full_text']` is that text with `start = 0`. Verified: for `TestArgMax() ArgMax= payload -> v :- Data(v:, payload:)`
  the heritage of `payload -> v` is `start=21, stop=33` in the 55-char statement.
- Root for errors raised before statement splitting = the whole file text.
- Downstream use: `rule['full_text']` in `compiler/universe.py`, `compiler/rule_translate.py:864`, `compiler/functors.py:372`;
  `expression_heritage` in `compiler/expr_translate.py:283-741`, `compiler/rule_translate.py:609-776`;
  `.Display()` in `type_inference/research/infer.py:311-656`.

`ParsingException(message, location)` (parse.py:100-126):

- `>>text<<` in the message becomes ANSI bold (`\033[1m` ... `\033[0m`).
- `location` is a `HeritageAwareString`.
- `ShowMessage(stream=stderr)` prints: underlined `Parsing:`; then up to 300 chars before, the bold error span
  (`<EMPTY>` if zero-length), up to 300 chars after; then `[ Error ] message` with `Error` in red (`\033[91m`).

Exact output for `Q(x) :- T(x), y == a * -b;`:
```
'\x1b[4mParsing\x1b[0m:\nQ(x) :- T(x), y == a *\x1b[1m<EMPTY>\x1b[0m -b\n\n[ \x1b[91mError\x1b[0m ] Could not parse expression of a value.\n'
```
Callers catch it, call `ShowMessage()` and `sys.exit(1)` (`logica.py:241-245, 307-311`; `common/logica_lib.py:52-56`).

Failures that are **not** `ParsingException` (all verified unless noted):

| Trigger | Exception |
|---|---|
| `import a.b.lowercase` | `AssertionError` (parse.py:1394) |
| Two imported files with the same last path component | `AssertionError` (parse.py:1859; the guard `idx > 0` can never hold) |
| Malformed escape in `'...'`, e.g. `'a\x4'` | `SyntaxError` from `ast.literal_eval` (parse.py:568) |
| Unknown escape in `'...'`, e.g. `'a\qb'` | accepted, backslash kept, `SyntaxWarning` on stderr (Python 3.12) |
| Infix chain of about 100 terms | `RecursionError` in `copy.deepcopy` (parse.py:1676) |
| `order_by(a: 1)` with a named argument | `TypeError` in `ShiftArgs` (parse.py:1754) |
| Invalid `LOGICA_PARSER` value | `ValueError` (`logica_parse_cpp.py:353`) |

All parser error message templates (keep verbatim; line numbers are the `raise` or its message, within a line or two): parse.py:258, 260, 331, 362, 376, 421, 434, 438, 459, 467, 482, 489,
517, 528, 855, 952, 999, 1022, 1100, 1166, 1177, 1183, 1189, 1196, 1201, 1207, 1244/1248 (text at 136-144), 1283, 1296, 1304,
1313, 1325, 1344, 1350, 1386, 1405, 1414, 1427, 1524, 1577, 1886, 1894, 1908.
The message at 1524 embeds a Python `repr` of dicts and cannot be reproduced byte for byte.

**No test in the repo asserts parser error text** (searched for the message strings outside `parser_*`; integration
goldens are query results). The messages matter for users, not for the test suite.

---

## 3. Imports and multi-file behaviour

Syntax: `import path.to.file.Pred;` or `import path.to.file.Pred as Alias;`.

- The statement must start with the exact text `import ` (parse.py:1808). `import\nfoo.Bar` is parsed as a rule and fails (verified).
- Imports may appear anywhere among the statements (verified: after the rule that uses them).
- `SplitImport` (parse.py:1381-1396): split on ` as `, then on `.`; the last component is the predicate.
  It must not start with a lowercase letter (`AssertionError`). One predicate per import.

Resolution, `ParseImport` (parse.py:1399-1437):

- `import_root` is a `str` or a `list`. The path is `os.path.join(root, 'path/to/file.l')`; the first existing one wins.
- The default root is `''`, i.e. relative to the current directory (parse.py:1800).
- The CLI reads `LOGICAPATH` and splits it on `:` (`logica.py:97-106`). That separator collides with Windows drive letters.
- Files are read with `open(path)`: locale default encoding, universal newlines (parse.py:1432).
- Errors: `Imported file not found: <path>.` or `Imported file not found. Considered: \n- p1\n- p2.`
- Each file is parsed once. `parsed_imports` is one dict shared through the whole recursion.
  A file is marked `None` while in progress; meeting `None` again raises
  `Circular imports are not allowed: main->c.d.cyc1->c.d.cyc2->c.d.cyc1.` (verified).

Prefixing (parse.py:1843-1868):

- Prefix = last path component, `.capitalize()`d, plus `_`. `capitalize` lowercases the rest:
  `usa` → `Usa_`, `new_canada` → `New_canada_`, `myFile` → `Myfile_` (verified).
- On a prefix collision the code intends to prepend earlier path components, but the assertion at parse.py:1859
  always fails, so a collision is an `AssertionError` (verified).
- In a non-main file every predicate that is defined (rule head) or made (`@Make` first argument) is renamed to
  `prefix + name`, except names starting with `@` and `++?`.
- `RenamePredicate` (parse.py:1468-1487) walks the whole tree and renames every `predicate_name` **and every `field`**
  equal to the old name (fields double as functor arguments). So predicate literals inside `@OrderBy(Consume, ...)`
  are renamed too.

Import binding (parse.py:1869-1898), per import statement and per file:

- Rename `alias or name` → `imported_prefix + name` in this file's rules.
- If the prefixed name is not defined or made in the imported file: `Predicate X from file F is imported by G, but is not defined.`
- If nothing was renamed: `Predicate X from file F is imported by G, but not used.`
- This file's own predicates are renamed *before* its imports are bound.

Assembly in main (parse.py:1901-1912):

- Final list = main's rules, then the rules of each imported file in `parsed_imports` insertion order.
  That is the order of first encounter, depth-first pre-order. Verified with `import_tests/functor_test.l`:
  main, `New_canada_*`, `Usa_*`, `Canada_*`.
- If a non-`@` predicate is defined both in main-or-earlier files and in a later file:
  `Predicate from file F is overridden by some importer.`
- Imported predicates are never copied or filtered: all rules of every transitively imported file are included.

Other multi-file facts:

- The dialect library is parsed with the same `ParseFile` as a `main` file, so it gets no prefix (`compiler/universe.py:640`).
- `compiler/functors.py:329-332` calls `parse.ParseRule` directly on generated text. That bypasses comment stripping and
  all three rewrites.
- `common/logica_lib.py:178` uses `parse.SplitRaw(sql, ';')` on **SQL text**.
- `tools/proposition_repl.py:36-49` uses `Strip`, `ParseProposition` and `DisjunctiveNormalForm.PropositionToDNF`.

---

## 4. Algorithm and complexity

**Shape**: string-splitting heuristics with bracket-depth tracking. There is no token stream. The author says so:
"This is cornerstone of parsing" (parse.py:312) and "Maybe we should tokenize at some point" (parse.py:332).

**Cost per node.** `ParseExpression` on a string of length n tries up to 12 shapes. Most of them traverse the whole string
at least once; `ParseInfix` runs one `SplitRaw` per operator, so up to 23 traversals. `ParseProposition` adds about ten
more. Each traversal step allocates three `HeritageAwareString` slices (parse.py:169-171) and compares a state string.
A typical node therefore costs 30 to 40 passes over its own text.

**Measured scaling** (this machine, Python 3.12):

| Input | Sizes | Time | Behaviour |
|---|---|---|---|
| Flat conjunction of N calls | 25 / 50 / 100 / 200 | 0.018 / 0.037 / 0.076 / 0.162 s | linear |
| N small rules | 50 / 100 / 200 / 400 | 0.115 / 0.229 / 0.479 / 1.103 s | linear, about 2.5 ms per rule |
| List literal of N numbers | 100 / 200 / 400 | 0.036 / 0.081 / 0.171 s | linear |
| Infix chain `a + a + ...`, N terms (`ParseFile`) | 20 / 40 / 80 | 0.10 / 0.39 / 1.53 s | **quadratic**; N = 100 raises `RecursionError` |
| Same, `ParseExpression` only | 50 / 100 / 200 | 0.59 / 2.58 / 10.6 s | **quadratic** |
| Nesting `F(F(...a))`, depth d | 10 / 20 / 40 / 80 | 0.011 / 0.030 / 0.103 / 0.367 s | **quadratic** |
| k conjuncts of `(A \| B)` | 4 / 8 / 10 | 0.017 / 0.341 / 1.754 s | **exponential** (2^k rules) |

Sources of the superlinear behaviour:

- Left-associative chains: the split is at the last operator, so the left part is re-scanned at every level.
- Nesting: every level re-traverses everything inside it, several times.
- DNF: the product of disjunctions is inherent. In addition `ConjunctionOfDnfs(other_dnfs)` is recomputed inside the
  outer loop (parse.py:1639-1641), and every resulting rule is deep-copied twice (parse.py:1676-1677).
- `MultiBodyAggregation.Rewrite` and `AggergationsAsExpressions.Rewrite` each deep-copy all rules (parse.py:1506, 1746).
- `RenamePredicate` is one full tree walk per defined predicate of an imported file, so O(predicates × tree size).

Whole corpus: 310 files in 33 s; slowest `docs/robots/searcher6.l`, 5282 chars, 0.84 s.

---

## 5. parser_cpp

**What it is.** "Standalone C++ port of Logica parser (parser_py/parse.py) ... a direct functional port" (cpp:15-27).
Same functions, same order, same splitting. It has its own minimal JSON value type and a `SpanString`
(shared heritage pointer + start/stop, cpp:215-266). Added 2026-02-26 to 2026-03-03.

**Optional, not default.** `GetParserMode()` returns `PY` unless `LOGICA_PARSER=CPP` (`logica_parse_cpp.py:338-359`).
With `CPP`, `ParseFile` delegates before doing anything else (parse.py:1785-1790).

- The bridge compiles the source on first use with `g++ -std=c++20 -O2 -fPIC -shared -DLOGICA_PARSE_LIBRARY`
  into `~/.cache/logica/cpp_parser/<hash>/liblogica_parse_cpp.so` (`logica_parse_cpp.py:367-450`) and loads it with `ctypes`.
- ABI: `logica_cpp_parse_rules_json_pooled(text, file_name, logicapath, full, &out, &err)` (cpp:2577-2644).
  Output is `{"__string_table": [...], "tree": ...}` where `full_text`/`expression_heritage` are `[table_idx, start_byte, stop_byte]`.
  The bridge converts byte offsets to code-point offsets and rebuilds `HeritageAwareString`s (`logica_parse_cpp.py:142-296`).
- Errors come back as pre-formatted text; the Python side raises a `ParsingException` subclass whose message is
  `C++ parser error.` and whose `ShowMessage` prints that text (`logica_parse_cpp.py:312-335`).
- Where it is on by default: `integration_tests/socratic/run_tests.py:82`,
  `integration_tests/socratic/functional_inputs_test.py:77`, `integration_tests/diamond_functor_test.py:23`,
  `tools/run_heritage_error_demo.py:23`, and `colab_logica.UseCppParser()` (`colab_logica.py:560-565`).
- There is also a CLI (`logica_parse_cpp [--full] [--use-file-name] file|-`, cpp:2674-2740) that prints the same format
  as `logica.py X parse`.

**What `compare_integration_parse.py` checks.**

- For every `integration_tests/*.l` it runs both parsers in-process (lines 122-136).
- If both succeed it requires `py_json != cpp_json` to be false (line 231). That is deep equality of the `['rule']` lists.
  List order matters, dict key order does not, and heritage strings compare by **text only** (spans are not compared).
- If both fail the test passes. `strict_errors` additionally requires identical error output (lines 236-241).
- So the check is structural equality on parseable integration tests. It is not byte identity and, by default, not
  error identity. It also prints timings (`show_timings`).

**Divergences found by reading** *(read, not run)*:

| # | Area | Python | C++ |
|---|---|---|---|
| 1 | Order of imported files' rules in main | first-encounter order (dict insertion) | lexicographic by import path (`std::map`, cpp:2255, 2461-2471) |
| 2 | Error texts | long, with `>>...<<` highlights | shortened, mostly without highlights (e.g. cpp:1075, 1090, 1120, 1825, 2300, 2451, 2454, 2466) |
| 3 | `\|` adjacency rule in `SplitRaw` | every separator | only when the separator is `\|` (cpp:696-701) |
| 4 | Numbers | Python `float()`: `1_000`, Unicode digits; no hex | `strtod`: hex accepted, `1_000` rejected (cpp:825-840) |
| 5 | `'...'` escapes | full Python set; unknown escape keeps the backslash; malformed raises `SyntaxError` | subset `\\ \n \r \t \' \" \x \u \U`; unknown escape drops the backslash (cpp:842-962) |
| 6 | Whitespace / alphanumeric tests | Unicode (`str.isspace`, `str.isalnum`) | ASCII (`std::isspace`, `std::isalnum`) |
| 7 | Fun-mode Unicode operators | supported | missing (cpp:1250; cpp:1203 inserts `\0`) |
| 8 | Prefix collision | always `AssertionError` | prepends parent components when the path has 3+ parts (cpp:2410-2416) |
| 9 | "imported but not defined" | prefixed name must exist | prefixed **or unprefixed** name (cpp:2449-2450) |
| 10 | `import` parsing | bracket-aware `Split(' as ')` with stripping | plain `find(" as ")`, no stripping (cpp:1906-1932) |
| 11 | Head with `(` never closed | `Found no call in rule head.` | only raised if no `(` was seen (cpp:1743) |
| 12 | Offsets | code points | UTF-8 bytes, converted by the bridge |

Row 1 would change rule order for programs importing two or more files, unless first-encounter order happens to be
alphabetical. Whether any integration test exposes this is **unverified**.

**Recent history** (`git log --oneline -15 -- parser_py parser_cpp`):
```
4c9dd91 Top-k-proofs learning.            (2026-08-10; touches parse.py and logica_parse.cpp together)
3c9e3e2 Top-k-proofs extension.           (2026-08-09)
0a7ba1e Adding C++ parser.                (2026-03-02)
2610593 Adding C++ parser.                (2026-03-03)
519c1d8 Adding C++ parser.                (2026-02-26)
8323911 Adding C++ parser.                (2026-02-26)
1aad37f Adding C++ parser.                (2026-02-26)
cba48f3 Adding C++ parser.                (2026-02-26)
2039764 Casting Jsons and more duckdb support.      (2025-11-14)
b072627 Improve parsing of alphanumeric separators. (2025-11-01)
fbc9de4 Adding order_by and limit as denotations.   (2025-10-17)
abcf2e2 Clingo support and string improvement.      (2025-10-17)
09c4b34 Adding single quoted strings with escaping. (2025-10-11)
55ca1fa Further Clingo integration.                 (2025-07-27)
0aa0aa3 Further Clingo integration.                 (2025-07-23)
```
`4c9dd91` changed the "name starting with `-`" rule in `ParseGenericCall` in both files identically, so the two
parsers are being kept in sync by hand.

---

## 6. Real parser output

How to run (mirrors `logica.py`'s `parse` command, `logica.py:317-320`):
```python
sys.path.insert(0, r'D:\repos\logica'); from parser_py import parse
print(json.dumps(parse.ParseFile(src, import_root=root)['rule'], sort_keys=True, indent=' '))
```

Full outputs are saved under
`<scratchpad>\analysis\ast\`:

| Program | Source chars | Rules out | JSON chars | Shows |
|---|---|---|---|---|
| `integration_tests/arg_min_max_test.l` | 1288 | 16 | 20 089 | `ArgMax=`, `->`, functional values |
| `integration_tests/psql_combine_test.l` | 972 | 12 | 19 508 | `combine`, `@With` |
| `integration_tests/sqlite_records_test.l` | 891 | 8 | 11 741 | records, subscripts |
| `integration_tests/multi_body_aggregation.l` | 1100 | 18 | 17 712 | `_MultBodyAggAux` rewrite; aggregating rules `A`, `PeopleCount`, `S` appended at the end |
| `integration_tests/import_tests/canada_test.l` | 1135 | 22 | 18 347 | imports: 5 main rules, then `Canada_*`, then `Usa_*` |
| `integration_tests/disjunction_test.l` | 1952 | 23 | 192 977 | DNF: one `Options` rule becomes 16 |

The JSON is 10 to 100 times the size of the source, largely because heritage text is repeated at every node.

Sample: complete `ParseFile` result for `P(x, n? += 1) distinct :- T(x), x > 0;  # count`
(re-indented by hand; content unchanged):

```json
{"file_name": "main", "imported_predicates": [], "predicates_prefix": "",
 "rule": [{
  "full_text": "P(x, n? += 1) distinct :- T(x), x > 0",
  "distinct_denoted": true,
  "head": {"predicate_name": "P", "record": {"field_value": [
    {"field": 0, "value": {"expression": {"expression_heritage": "x", "variable": {"var_name": "x"}}}},
    {"field": "n", "value": {"aggregation": {
       "expression": {"call": {"predicate_name": "Agg+", "record": {"field_value": [
           {"field": 0, "value": {"expression": {"expression_heritage": "1",
                                                 "literal": {"the_number": {"number": "1"}}}}}]}},
                      "expression_heritage": "+= 1"},
       "expression_heritage": "+= 1"}}}]}},
  "body": {"conjunction": {"conjunct": [
    {"predicate": {"predicate_name": "T", "record": {"field_value": [
       {"field": 0, "value": {"expression": {"expression_heritage": "x", "variable": {"var_name": "x"}}}}]}}},
    {"predicate": {"predicate_name": ">", "record": {"field_value": [
       {"field": "left",  "value": {"expression": {"expression_heritage": "x", "variable": {"var_name": "x"}}}},
       {"field": "right", "value": {"expression": {"expression_heritage": "0",
                                                   "literal": {"the_number": {"number": "0"}}}}}]}}}]}}}]}
```

Other shapes worth seeing (heritage omitted):

- `Q(x) :- ~T(x);` → conjunct
  `{"predicate": {"predicate_name": "IsNull", "record": {"field_value": [{"field": 0, "value": {"expression": {"combine": {"body": {"conjunction": {"conjunct": [T(x)]}}, "distinct_denoted": true, "head": {"predicate_name": "Combine", "record": {"field_value": [{"field": "logica_value", "value": {"aggregation": {"expression": {"call": {"predicate_name": "Min", ...1...}}}}}]}}}}}}]}}}`
- `Q(a:, ..r) :- T(a:, b: 1, ..r);` → last body field `{"except": ["a", "b"], "field": "*", "value": {"expression": {"variable": {"var_name": "r"}}}}`
- `P := F(A: B, C: D);` → head `@Make` with fields `0: the_predicate P`, `1: the_predicate F`,
  `2: {"record": {"field_value": [{"field": "A", ... the_predicate B}, {"field": "C", ... the_predicate D}]}}`
- `S("1", n? += x) distinct :- ...; S("2", n? += x) distinct :- ...;` → two `S_MultBodyAggAux` rules, then
  `S(0: var 0, n? Agg+(n)) distinct :- S_MultBodyAggAux(0: var 0, n: n)` with `{"var_name": 0}` as an integer.
- `Q(x) distinct order_by(x) limit(10) :- T(x);` → three rules in this order: `@OrderBy(Q, x)`, `@Limit(Q, 10)`, `Q`.

---

## 7. Recommendations for the C# design

### 7.1 Strategy

1. **Phase 1: a faithful port of the split cascade**, same functions and same order, on `ReadOnlySpan<char>`.
   Use `parse.py` as the specification. Use `logica_parse.cpp` as a guide for the span-based structure only,
   because it diverges in the ways listed in section 5.
2. **Remove the quadratic cost without changing behaviour** with a per-statement structure map, built in one pass
   after comment removal:
   - `depth[i]`: stack depth after character i (strings and backticks count as a level);
   - `top[i]`: the innermost opener at i.
   For a balanced sub-span, "state is empty" becomes `depth[i] == depth[start-1]`, and "state is exactly `(`" becomes
   relative depth 1 with `top[i] == '('`. A relative depth below zero is the `Unmatched` case.
   `SplitRaw`, `IsWhole`, `Strip`, `ParseGenericCall` and `ParseHeadCall` then need no re-lexing.
   Keep the original slow path as a fallback for unbalanced sub-spans, which occur only on error paths.
   Optional further step: per-operator sorted position lists, so "last depth-0 occurrence of `op` in [a, b)" is a
   binary search.
3. **Differential testing from day one.** Write an `AstJsonWriter` that reproduces
   `json.dumps(x, sort_keys=True, indent=' ')` exactly: keys sorted ordinally, one-space indent, `": "` separator,
   `[]` and `{}` for empties, non-ASCII escaped as `\uXXXX` with surrogate pairs. Compare against
   `python logica.py FILE parse` for all 310 `.l` files plus a quirk corpus built from section 7.4.
4. **Phase 2 (optional): a real tokenizer + Pratt parser**, admitted only when it passes the same differential suite.
   The operator table in 1.3 maps directly to binding powers. The hard parts are the items in 7.4.

### 7.2 Node types

- Sealed class hierarchy of `record`s for the tree; small value-like pieces as `readonly record struct`.
  Suggested kinds:
  - `ParsedFile(Rules, ImportedPredicates, PredicatesPrefix, FileName)`
  - `Rule(Head, Body?, Flags, OrderBy?, Limit?, FullText)` with `[Flags] enum RuleFlags { Distinct, CouldBe, CantBe, ShouldBe }`
  - `PredicateCall(Name, Record)`, `Record(ImmutableArray<FieldValue>)`
  - `FieldValue(FieldKey Field, FieldValueKind Kind, Expression Value, ImmutableArray<string> Except)`
  - `Expression` = `LiteralExpr | VariableExpr | CallExpr | RecordExpr | SubscriptExpr | CombineExpr | ImplicationExpr`,
    each with `TextSpan? Heritage`
  - `Literal` = `NumberLit(string Text) | StringLit | BoolLit | NullLit | ListLit | PredicateLit | SymbolLit`
  - `Proposition` = `PredicateProp | UnificationProp | InclusionProp | ConjunctionProp | DisjunctionProp`
  - `Combine(Head, Body?, FullText)`, kept rule-shaped because the compiler treats it as a rule.
- `readonly record struct FieldKey` holding either an `int` index or a `string` name. Use the same type for variable
  names, because `var_name` can be an integer (section 2.4).
- Keep **two aggregation forms** (`Operator + Argument`, then `Expression`) or run the three rewrites as explicit passes
  over immutable trees. Preserve the order: DNF, then multi-body aggregation, then aggregations-as-expressions (parse.py:1836-1841).
- The Python code mutates the AST in place and shares sub-objects (section 2.4). With immutable records this becomes
  rewriter passes; check with the compiler analysis whether downstream code relies on mutation or on identity.
- Intern predicate names and field names (`Dictionary<string, ...>.GetAlternateLookup<ReadOnlySpan<char>>()`), keep
  number literals as text.

### 7.3 Source spans

- `readonly record struct TextSpan(int Start, int Length)`: 8 bytes per node instead of a copied string.
- For compatibility the span must address the **comment-stripped statement text**, because `full_text` and
  `expression_heritage` are defined on it. Suggested layout:
  - one cleaned buffer per file (`char[]`), with each `Rule` holding its statement's `(start, length)` in it;
  - node spans relative to the statement, exactly like Python's `start`/`stop`;
  - a sparse sorted table `(cleanOffset, removedCharsSoFar)` per file, with entries only where a comment was removed,
    to map back to original file offsets, line and column. Python cannot do this; it is a cheap improvement.
- Synthesised nodes get no span (`null`), matching the missing key in Python.
- `Display()`/`ShowMessage()` become formatting helpers over `(buffer, statementSpan, nodeSpan)`.
- Offsets: Python counts code points, C# counts UTF-16 units. They differ only for astral characters;
  the JSON output contains text, not offsets, so parity tests are unaffected.

### 7.4 Quirks that must be reproduced (or consciously changed)

Lexical:

1. `/* */` is removed with no replacement: `a/* */b` is `ab`. `#` comments keep their newline.
2. `"..."` has no escapes, cannot contain `"` and cannot span lines. `'...'` uses Python escape rules.
   `"""..."""` is raw. `'it''s'` is an error.
3. Comment and bracket tracking are suspended inside strings and backticks; `;` inside them does not split.
4. The fun-mode incantation is detected in the raw text, **including inside a comment**
   (`integration_tests/psql_graph_coloring_test.l:17` relies on this), only for the main file, and stays on for the process.
5. Python `open()` normalises CRLF to LF. A C# reader must do the same or `full_text` and multi-line strings will differ.

Names and literals:

6. No whitespace between a name and `(`: `Q (x)` and `A (x)` are errors.
7. Call names may contain `@ _ . $ { } + - `` ` `` and digits. `a.b.C(x)` and `Foo{bar}(1)` are calls with those names.
   Lowercase head names are accepted (`q(x) :- ...`).
8. Literals are tried before variables: `inf`, `nan`, `infinity`, `1_000`, `+1`, `.5`, `5.`, `1e3` are numbers.
   `-5` is a number literal, `- 5` is unary minus. `0x10` is an error. One trailing `u` is dropped. `∞` is `-1`.
9. Variables are `[a-z_][a-z0-9_]*`. `myVar` is an error. A leading `x_` is reserved (`ParsingException`).
10. `true`, `false`, `null`, `nil` are literals. `nil` and `++?` are predicate literals.

Operators:

11. Precedence is the list order in 1.3, one level per operator: `a * b / c` is `a * (b / c)`; `a / b * c` is `(a / b) * c`.
12. `a * -b` and `2 - -3` are errors, because `-` is split before `*` and leaves an empty operand. `a * (-b)` works.
13. At proposition level `&&` is looser than `||`; inside expressions it is the reverse.
    `x == a && b || c` as a body atom parses as `(x == a) && (b || c)`.
14. ` in `, ` is `, ` is not ` need surrounding spaces: `y in[1]` is an error.
15. `~` is binary only at proposition level (`x ~ Num`). In an expression `a ~ b` raises `Negation "~" is a unary operator.`
    `x !~ y` is an error.
16. `|` never splits next to another `|`; the same adjacency rule silently applies to all other separators.

Records and calls:

17. Positional arguments must precede named ones. `a:` means `a: a`, and is rejected for capitalised or backticked names.
18. A positional argument containing a depth-0 `?` is taken as an aggregated field:
    `Q(a ++? b)` fails with `I expected string to be split by = in two.`
19. `..rest` must be last, is not allowed in `{...}`, and records `except` with `colN` for positional fields.
20. Field names and aggregation operators are not validated.
21. Array subscript works only on a simple name: `a[0, 1]` yes; `a.b[0]` raises `Subscript must be lowercase.`;
    `F(y)[0]` and `F(y)(z)` are errors.
22. Subscript names are not stripped: `a . b` is an error, while `a\n.b` works.

Heads and keywords:

23. Head order is fixed: value, `distinct`, `order_by(...)`, `limit(...)`, `shouldbe`, `cantbe`, `couldbe`.
    `limit(10) order_by(x)` is an error.
24. A head value containing a depth-0 `=` must be parenthesised: `F(x) = (a == b)`.
25. Keyword splitting treats `_` as a word boundary. These are all errors (verified):
    `Speed_limit(x) :- ...`, `Is_distinct(x) :- ...`, `Q(x) = distinct_x :- ...`,
    `if a then b else else_value`, `if a then then_b else c`, `if a then b else if_c`.
    `Speedlimit(x)` is fine.
26. A nested `if` in a `then` branch must be parenthesised. `if` is rejected as a proposition.
27. An aggregated field without `distinct` is an error, except when the head also has an aggregating value.
28. Mixed `distinct` across rules of one predicate is detected only if the **first** rule is distinct:
    `Q(x) :- T(x); Q(x) distinct :- S(x);` is accepted silently.

Rewrites and imports:

29. Rule order: `@OrderBy`/`@Limit` before their rule; `@CompileAsUdf` before its function; DNF expansions in place;
    multi-body aggregating rules appended at the very end of the file's list; imported files after main in first-encounter order.
30. A body is always `{'conjunction': {'conjunct': [...]}}` after DNF. Combine and negation bodies are not DNF-expanded.
31. Import prefix uses `capitalize()` (`myFile` → `Myfile_`). Prefix collisions are fatal.
    Renaming also touches `field` values equal to a predicate name.
32. Unused imports and imports of undefined predicates are errors.
33. `LOGICAPATH` is split on `:`. On Windows consider also accepting `;`.

Changes worth making deliberately in C#: no recursion limit; turn the `AssertionError`/`SyntaxError`/`TypeError`
cases into proper parse errors; reset fun mode per parse; report original file line and column.

### 7.5 Public surface the rest of Logica uses

`ParseFile(text, this_file_name, import_root)`, `ParseRule`, `ParseProposition`, `Strip`, `SplitRaw`,
`DefinedPredicatesRules`, `DisjunctiveNormalForm.PropositionToDNF`, `HeritageAwareString` (`Display`, `Pieces`),
`ParsingException` (`ShowMessage`). See section 3 for the callers.

---

## 8. Not verified

- All C++ runtime behaviour, including whether `compare_integration_parse.py` currently passes and whether divergence 1
  (import order) shows up in any test.
- `docs/syntax.md` is a semi-formal BNF that predates several features (`?` aggregation, `'...'` strings, `=>`, `-->`,
  `order_by`/`limit`, `couldbe`); it was used only as a cross-check, not as a source of truth.
- The purpose of `{`, `}`, `$`, `+` in call names (parse.py:880-883) was not traced to a use site.
- How the compiler handles `disjunction` inside combine bodies and integer `var_name` (outside this scope).
