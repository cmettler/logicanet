# The parser: `Logicanet.Syntax`

Rung 1 of the representation ladder (`docs/analysis/synthesis.md` §3). A faithful port of the reference's
`parser_py/parse.py` at `dd47d30`: the same cascade of "try this shape, else the next" over text slices, in
the same order, with the same splitting rules. The order of attempts is the language definition (report 01 §0),
so the port keeps the reference's function names and structure. Read report 01 next to the code. A second parser, a
tokenizer with a Pratt parser that gives the same trees, is described in `docs/grammar.md`.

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
| `RemoveComments` … `SplitOnWhitespace` | `Internal/Splitting.cs`: the reference's algorithm, re-traversing each span; the specification and the fallback |
| (the same questions, without re-traversal) | `Internal/StructureMap.cs`, `Internal/Splitter.cs`: answered from a per-statement structure map (see Cost) |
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

Both corpora are checked three times: as the parser runs by default, with every statement answered from a
structure map, and with none (pure re-traversal). `StructureMapTests` checks the two splitting paths against each
other directly: every function, on every span of 15 hand-picked texts, on random spans of every statement of both
corpora and of 600 generated texts (nested groups, all four string kinds, escapes, `"""`, and mutations that cut
strings, unbalance brackets and form comments), must return the same result or throw the same exception.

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

The parser keeps the reference's algorithm, asking the same questions of the same spans in the same order, but
answers the splitting questions from a structure map (`Internal/StructureMap.cs`). One traversal per statement
records where the state is at code level and, for every bracket, string or backtick name that opens, where it
closes. A span that starts at code level traverses exactly like the statement restricted to it (the argument is in
the remarks on `StructureMap`), so `SplitRaw`, `IsWhole`, `Strip` and the call scans jump over groups and search
only the runs between them, vectorised. The traversal answers instead for statements with comments, a newline
inside `"..."`, an unmatched bracket or an escaped bracket inside `'...'`; and for spans that start inside a
string or cut a `"""`. Every other statement gets a map, however short (see the threshold sweep below). Callers
that only need to know whether a split gives one, two or more parts count separators instead of building the part
list; only the callers that iterate parts (record fields, list elements, conjuncts, disjuncts, `else if` branches)
still get one.

Measured with `test/Logicanet.Syntax.Benchmarks` (BenchmarkDotNet default job, in-process, .NET 10, same machine;
before = commit `479218a`):

| input | before | after |
|---|---|---|
| corpus: 310 files parsed and written as JSON | 89.0 ms, 71.0 MB allocated | 69.4 ms, 62.8 MB |
| `docs/robots/searcher6.l` (5 KB, long rules) | 1,312 µs | 564 µs |
| `integration_tests/disjunction_test.l` | 197 µs | 120 µs |
| `integration_tests/arg_min_max_test.l` | 100 µs | 83 µs |
| `integration_tests/neural/neural_animal_fights.l` (8 KB) | 1,002 µs | 896 µs |
| infix chain `a + a + …`, 25 / 50 / 100 / 200 terms | 223 / 803 / 3,042 / 11,667 µs | 28 / 67 / 185 / 552 µs |
| nesting `F(F(…))`, depth 25 / 50 / 100 / 200 | 71 / 227 / 800 / 2,986 µs | 23 / 45 / 98 / 231 µs |
| conjunction of 25 / 200 calls | 36 / 296 µs | 28 / 229 µs |

Per doubling, infix chains now grow ×2.4–3.0 (before ×3.6–3.8) and nesting ×1.9–2.4 (before ×3.2–3.7). Chains are
still super-linear: each level scans its whole span once per operator tried and once in `ParseNumber`'s `float()`
check, now with a small constant. The exponential growth of DNF is inherent in the language.

.NET 11 was not measured for this comparison (BenchmarkDotNet 0.15.8 runs .NET 11 only in-process).

### Second round: what the corpus time was made of

The corpus benchmark above parsed, wrote JSON and re-read imported files from disk on every iteration. Split up
(`ParseCorpusBenchmarks`; imports now served from memory): parsing 36.0 ms and 22.6 MB, JSON writing 29.4 ms and
39.8 MB. The EventPipe CPU profile (`--profiler EP`) is not trustworthy here: it samples only at GC safe points
and charged 46 % to `Array.Copy` of tiny arrays. Allocations are measured instead, by type, from the runtime's
allocation events (`dotnet Logicanet.Syntax.Benchmarks.dll allocations`): 46 % of the parser's bytes were the
part lists of `Split`.

Changes: splits count before they list (above); record builders are sized exactly and the `except` list of a
`..rest` field is rebuilt from the fields already parsed; a rule body without disjunctions is not rebuilt by the
DNF pass; `PythonText.IsFloat` rejects at once text that cannot start a number and stops at the first character no
float contains; the JSON writer appends runs of plain characters instead of one character at a time. Parser
allocation per corpus pass: 23.8 MB → 11.9 MB (part lists 11.0 → 1.3 MB; strings, 2.8 MB, are now the largest
item).

Threshold sweep (`MappedLengthBenchmarks`, corpus parse before these changes): mapping every statement 31.0 ms,
from 32 characters 32.9 ms, from 64 37.2 ms, from 128 42.2 ms, from 256 48.1 ms, none 57.5 ms. Hence
`Splitter.DefaultMinimumMappedLength = 0`. After the changes the order is the same (26.2 ms mapping all, 52.8 ms
none).

Measured as in the first round (default job, in-process, .NET 10; before = commit `8cd0853`):

| input | before | after |
|---|---|---|
| corpus, parsing only | 36.0 ms, 22.6 MB allocated | 25.8 ms, 11.4 MB |
| corpus, JSON writing only | 29.4 ms, 39.8 MB | 27.8 ms, 39.8 MB |
| `docs/robots/searcher6.l` | 564 µs, 354 KB | 438 µs, 171 KB |
| `integration_tests/disjunction_test.l` | 124 µs, 96 KB | 87 µs, 54 KB |
| `integration_tests/arg_min_max_test.l` | 83 µs, 58 KB | 45 µs, 30 KB |
| `integration_tests/neural/neural_animal_fights.l` | 915 µs, 558 KB | 432 µs, 230 KB |
| infix chain, 25 / 50 / 100 / 200 terms | 28 / 67 / 185 / 552 µs | 24 / 55 / 151 / 432 µs |
| nesting, depth 25 / 50 / 100 / 200 | 23 / 45 / 98 / 231 µs | 16 / 29 / 54 / 106 µs |
| conjunction of 25 / 200 calls | 28 / 229 µs | 20 / 145 µs |

Nesting now grows linearly (×1.8–1.9 per doubling); infix chains still ×2.3–2.9. JSON writing allocates what it
outputs: its strings are the size of the reference's JSON, 10 to 100 times the source.

Next: index separator positions by depth if long chains matter, so that "last occurrence at depth 0" becomes a
binary search (report 01 §7.1); intern names to cut the string allocations.
