# The parser: `Logicanet.Syntax`

Rung 1 of the representation ladder (`docs/analysis/synthesis.md` §3). A faithful port of the reference's
`parser_py/parse.py` at `dd47d30`: the same cascade of "try this shape, else the next" over text slices, in
the same order, with the same splitting rules. The order of attempts is the language definition (report 01 §0),
so the port keeps the reference's function names and structure. Read report 01 next to the code.

## What it produces

A typed, immutable tree that mirrors the reference's dict schema (report 01 §2.2) node for node: `Rule`, `Call`,
`Record`, `FieldValue` (key + expression or aggregation), seven `Expression` kinds, six `Literal` kinds, five
`Proposition` kinds. It is the reference's **final** form, after the parser's own rewrites:

- negation `~P` is `IsNull(combine Min= 1 :- P)` and `A => B` is `~(A, ~B)`. A negation's `combine` expression has
  no heritage (`CombineExpression.Heritage == null`), while every combine the user writes has one. That is the
  marker by which rung 2 can recover `Not` exactly;
- rule bodies are in DNF (one rule per conjunction); combine and negation bodies are not;
- multi-body aggregation has produced `P_MultBodyAggAux` rules and an aggregating `P` rule at the end;
- aggregations are calls (`+` → `Agg+`, `++` → `Agg++`, `*` → `` `*` ``);
- `order_by`/`limit` have produced `@OrderBy`/`@Limit` rules, `:=` an `@Make` rule, `-->` a `@CompileAsUdf` rule;
- imported files' predicates carry their prefix, and their rules follow main's in first-encounter order.

`AstJsonWriter` renders the tree exactly as `logica.py <file> parse` prints it.

| reference (`parse.py`) | here |
|---|---|
| `HeritageAwareString` | `SourceSpan` (heritage string + offsets, 16 bytes) |
| `ParsingException`, `ShowMessage` | `LogicaParseException` |
| `Traverse` | `Internal/Traversal.cs` (ref struct, stack in a stackalloc'd buffer) |
| `RemoveComments` … `SplitOnWhitespace` | `Internal/Splitting.cs` |
| `ParseRecord` … `ParseSubscript` | `Internal/Parser.Expressions.cs` |
| `ParseUnification` … `NegationTree` | `Internal/Parser.Propositions.cs` |
| `ParseHeadCall` … `ParseRule` | `Internal/Parser.Rules.cs` |
| `DisjunctiveNormalForm`, `MultiBodyAggregation`, `RenamePredicate`, `AnnotationsFromDenotations` | `Internal/Rewrites.cs` |
| `AggergationsAsExpressions` | built into `Aggregation.Create` (equivalent: nothing between creation and that rewrite reads the operator form except multi-body aggregation, which keeps the operator) |
| `ParseImport`, `ParseFile` | `Internal/FileParser.cs`, entry point `LogicaParser` |
| `str.isspace`, `float()`, `ast.literal_eval`, … | `Internal/PythonText.cs` |

## How correspondence is checked

`test/Logicanet.Syntax.Tests/ReferenceCorpusTests.cs` compares Logicanet's output with the reference's, byte for
byte, on both runtimes:

- **the Logica corpus**: all 310 `.l` files of the checkout. 304 parse; 6 are rejected (imports that do not resolve
  from the checkout root, and `chain_test.l`'s deliberately undefined import);
- **the quirk corpus**: 97 small programs in `test/Logicanet.Syntax.Tests/Quirks/`, aimed at the quirks of report
  01 §7.4 and at the error paths. 47 parse, 47 are rejected, 3 crash the reference.

A rejected file must give the same message, the same location (text before, at and after) and the same
`ShowMessage()` text. Where the reference crashes with a Python exception instead (`TypeError`, `SyntaxError`,
`AssertionError`), Logicanet raises `LogicaParseException` with `ReferenceCrash` naming that exception.

The reference output is generated, not committed (11 MB), into `artifacts/reference/` (gitignored). From the
repository root, with the reference's Python 3.12:

```
python -X utf8 -B tools/reference/dump_parse.py --logica D:/repos/logica --out artifacts/reference/parse
python -X utf8 -B tools/reference/dump_parse.py --logica D:/repos/logica --sources test/Logicanet.Syntax.Tests/Quirks --out artifacts/reference/quirks
dotnet test --project test/Logicanet.Syntax.Tests/Logicanet.Syntax.Tests.csproj
```

The tests fail with these instructions if the output is missing. On a mismatch the test names the first
differing line and saves Logicanet's output under `artifacts/actual/`. A new quirk is a new `.l` file in
`Quirks/` plus a rerun of the second command (`TheQuirkCorpusIsCurrent` catches a forgotten rerun).

## Deliberate differences

- **Fun mode is per parse.** The reference's `TOO_MUCH` is process-global and never reset; the CLI parses one file
  per process, which is what the per-parse switch reproduces.
- **No Python recursion limit.** The reference raises `RecursionError` at about 100 infix terms; Logicanet parses
  them and turns real stack exhaustion into `LogicaParseException` (`ReferenceCrash = "RecursionError"`).
- **Immutable trees.** The reference mutates and aliases dicts; the rewrites here build new trees. Its in-place
  aliasing has no observable effect (checked case by case while porting).
- **Deterministic order** where the reference iterates a Python set: the predicates an imported file renames
  (first appearance, not hash order).

## Known gaps (outside both corpora)

- `\N{name}` escapes in `'...'` strings are rejected: .NET has no Unicode name table.
- The multi-body aggregation "Signature differs" message embeds Python's `repr` of dicts in the reference; here a
  readable equivalent. The "overridden by some importer" location prints Python's set repr in hash order; here
  first-appearance order.
- Case mappings are .NET's simple ones, where Python's `upper()`/`capitalize()` use full mappings (ß, ligatures,
  title-case digraphs); `islower` ignores Other_Lowercase. Affects only import predicate names, import prefixes,
  and concise-combine operators starting with such characters.
- Import paths are joined with `/` on every platform (Python's `os.path.join` uses `\` on Windows), so "file not
  found" messages are platform-independent.
- Offsets count UTF-16 units, the reference code points: after a character outside the BMP, `ShowMessage()`'s
  300-character context windows can differ by a few characters.

## Cost

Still the reference's algorithm: every helper re-traverses its argument, so parsing is quadratic in infix-chain
length and nesting depth, and exponential in the DNF of a body (inherent). What the port removed is the constant
factor: `Traversal` allocates nothing per character where the reference allocates three slices. Next step
(report 01 §7.1, step 2): a per-statement structure map (depth and innermost opener per character), built in one
pass, so that `SplitRaw`, `IsWhole` and `Strip` need no re-traversal, admitted only if both corpora still match and
`test/Logicanet.Syntax.Benchmarks` shows the gain.
