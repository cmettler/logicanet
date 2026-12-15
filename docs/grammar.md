# The grammar parser

Logicanet has two parsers for Logica. The **faithful parser** (`docs/parser.md`) is the port of the reference's
`parser_py/parse.py`: the same trees, the same errors, quirks included. It is the default and stays the reference.
The **grammar parser** (U3 of `docs/deferred.md`) is a tokenizer with a Pratt parser. It builds the same trees on the
programs the reference accepts, takes a few more that the reference rejects only because it splits text, and reports
errors in its own words, with their line and column. It is the ground for extending the dialect later.

```csharp
var options = new ParseOptions { Parser = ParserKind.Grammar };
ParsedFile file = LogicaParser.ParseFile(text, options);
Rule rule = LogicaParser.ParseRule("Q(x) :- T(x), x > 1", parser: ParserKind.Grammar);
```

Nothing else uses it yet: the compiler and the Fabricator adapter parse with the faithful parser. Switching the default
is a decision of its own.

## How it is built

| file | what it holds |
|---|---|
| `src/Logicanet.Syntax/Internal/Grammar/Lexer.cs` | tokens of a statement: words (names, keywords, numbers), strings, backticked names, brackets with their matches and depth, operators |
| `src/Logicanet.Syntax/Internal/Grammar/GrammarParser.cs` | statements (`-->`, `:=`, rules), heads with their value and denotations, records, calls |
| `src/Logicanet.Syntax/Internal/Grammar/GrammarParser.Expressions.cs` | propositions, expressions, the Pratt loop, `if`, `combine` |
| `src/Logicanet.Syntax/Internal/IStatementParser.cs` | what the file parser asks of either parser, one statement at a time |

Both parsers share everything around a statement: comment removal, the split on `;`, imports and their prefixes, the
DNF of rule bodies, multi-body aggregation and the extraction of `@OrderBy`/`@Limit`. Both build their nodes with the
same functions (`Parser.NegationTree`, `Parser.BuildTreeForCombine`, `Aggregation.Create`, ...), so a tree is a tree.

A statement is lexed once. Everything after that works on token ranges, with each bracket's match known, so "the
top level of a range" is the tokens of one depth.

## The grammar

```
statement    = function | functor | rule
function     = call "-->" expression                       (one top-level "-->")
functor      = expression ":=" expression                  (one top-level ":=")
rule         = head [ ":-" proposition ]
head         = call [ "=" expression | op "=" expression ] { denotation }
denotation   = "distinct" | "order_by" record-arguments | "limit" record-arguments
             | "couldbe" | "cantbe" | "shouldbe"
call         = name "(" record ")"                         (a space before "(" is allowed after a name)
record       = [ field { "," field } ]
field        = expression | name ":" [ expression ] | name "?" op "=" expression | ".." expression

proposition  = disjunct { "|" disjunct } | conjunct { "," conjunct }
             | proposition "=>" proposition                (one top-level "=>")
             | call | expression ("&&" | "||") expression  (at this level && binds looser than ||)
             | expression "==" expression                  (one top-level "==")
             | expression "in" expression                  (one top-level "in")
             | expression op "=" expression [ ":-" proposition ]       (concise combine)
             | expression "~" expression                   (binary only here, with no looser operator)
             | operator-expression | "~" proposition

expression   = "combine" op "=" expression [ ":-" proposition ]        (to the end of its range)
             | "if" expression "then" expression { "else" "if" expression "then" expression } "else" expression
             | proposition "=>" proposition
             | operator-expression
operator-expression = prefix* primary postfix* { infix operator-expression }   (Pratt, the table below)
primary      = number | string | "true" | "false" | "null" | "nil" | "++?" | predicate | variable
             | call | name "{" expression [ ":-" proposition ] "}"      (ultra-concise combine)
             | "(" expression ")" | "[" expression { "," expression } "]" | "{" record "}"
prefix       = "-" | "!" | "~"
postfix      = "." field-name | "[" record "]"
```

The operators bind in the order of the reference's list, earlier looser, each its own level, all left-associative:

| level | operators |
|---|---|
| 0 to 10 (fun mode only) | `---` `-+-` `-*-` `-/-` `-%-` `-^-` `◇` `○` `♡` `⊕` `⊗` |
| then | `\|\|` `&&` `->` `==` `<=` `>=` `<` `>` `!=` `=` `~` `in` `is not` `is` `++?` `++` `+` `-` `*` `/` `%` `^` `!` |

So `a * b / c` is `a * (b / c)`, `a / b * c` is `(a / b) * c`, and `-a * b` is `-(a * b)`, as in the reference. A
prefix `-` or `!` takes everything that binds tighter than its level; a prefix `~` in an expression takes one primary,
at the start of a proposition everything that binds tighter than `~`.

## What it takes from the reference

The reference has no tokenizer: it cuts text at separators. Where that decides what a program means, the grammar
parser decides the same way:

- `if` and `combine` are keywords when whitespace follows them: `if(x)` is a call of a predicate `if`. After `else`,
  any `if` continues the chain.
- `-5` is a number when nothing that binds tighter follows; `-5 * 2` is `-(5 * 2)`. `-(x)`, `!(x)` and `-{x}` are
  calls of `-` and `!` (a combine of `-`) only when nothing tighter follows: `-(a) / 2` is `-((a) / 2)`.
- `is not` is one operator only with a space on each side; `x is not-3` is `x is (not - 3)`.
- `.5` is a number after an operator or a keyword, a field after an operand: `x.5` is a subscript.
- A call name is what the reference takes for one: letters, digits and `@ _ . $ { } ` and backticks (`a.b.C(x)`,
  `Foo{bar}(1)`), `!`, `++?`, `->`, or anything in backticks.
- In a proposition `&&` binds looser than `||`, `==` and `in` count only when there is exactly one at the top, and `~`
  between two operands exists only where no looser operator is.
- A head's value, a combine's and an aggregated field's have one `=` at their top level, counted as the reference
  counts characters (`a == b` has two).
- The concise combine's operator is the last word before the `=` when the text is split on whitespace outside
  brackets, as in `x Max= e`; the part after `=` is stripped of parentheses before its `:-` is looked for.
- A field name is the text before its `:`, unchecked; positional arguments come first; `..rest` comes last.

## What it accepts beyond the reference

The reference rejects these only because it cuts text; the grammar parser reads them as written (decision of
2026-12-15, group B). A program that uses one runs only with the grammar parser.

| # | form | reference |
|---|---|---|
| 6 | a space between a name and `(`: `Q (x)` | "Could not parse predicate call." |
| 12 | a unary minus after a tighter operator: `a * -b`, `2 - -3` | splits on that minus |
| 14 | `in`, `is`, `is not` without spaces, or with line breaks: `y in[1]`, `y\nin [1]` | needs `" in "` |
| 18 | `?` inside an operator in a positional argument: `Q(a ++? b)`, `Q(++?)` | takes it for an aggregated field |
| 21 | a subscript on any expression: `a.b[0]`, `F(y)[0]` | only on a name |
| 22 | spaces around `.`: `r . a` | "Subscript must be lowercase." |
| 23 | denotations in any order: `limit(10) order_by(x)` | a fixed order |
| 25 | keywords inside names: `Speed_limit`, `distinct_x`, `else_value` | `_` ends a word, so it splits there |
| 26 | an `if` inside a `then` branch without parentheses | splits on every `else` |

Line breaks also serve where the reference wants one space: `combine\nSum= x`, `else\nif`.

## Where it differs from the reference on purpose

In three cases the reference accepts a program and makes a tree of it that cannot be meant. The grammar parser makes
the tree the program says (confirmed by the user, 2026-12-15, as is accepting line breaks where the reference wants
a space):

| # | program | reference | grammar parser |
|---|---|---|---|
| D1 | `x == y+F(1)`, `z++(1)` | a call of a predicate named `y+F`, `z++` | `y + F(1)`, `z ++ (1)` |
| D2 | `a +b!= c`, `x >y<= z` | the aggregation `a Op= c` with operator `+b!`, `>y<` | the comparison |
| D3 | `F(1, (combine Sum= x :- T(x)))` | a field named `combine Sum= x` with value `-T(x)` | the combine as the second argument |

D1 needs an operator glued to a name before a parenthesis, D2 a comparison glued to the word before it with more than
one word before that, D3 a parenthesised combine as a positional argument that is not the only one.

## How it is checked

- `GrammarParserTests`: every file of both corpora (310 programs) and of the quirk corpus (97): where the faithful
  parser accepts a file, the grammar parser's tree is the same, byte for byte as JSON; where it rejects one, the
  grammar parser rejects it too, except the 12 quirk files that use a form of the table above. Each of those is
  compared with the same program as the reference spells it.
- `GrammarDifferentialTests`: 4,000 generated rules in each of two seeds (`ProgramGenerator`: spaces as people
  write them; calls, records, aggregations, combines, `if`, negation, `=>`, subscripts, all operators). More than
  2,500 of each parse (the test requires it); the trees are the same, and every rule only the grammar parser takes
  uses a form of the table.
- `GrammarParserBehaviourTests`: line and column, through removed comments and in an imported file; the line breaks;
  D1 to D3.
- Measured once, not a test: the same rules with spaces removed and line breaks added at random. Of the 2,261 the
  faithful parser accepts, 2,244 give the same tree and 17 differ, all of them D1 or D2.

## Errors

The grammar parser's messages are its own: what it expected and what it found ("Expected 'else' after the 'then'
branch", "Positional arguments come before named ones."). `LogicaParseException.File`, `Line` and `Column` say where:
the file is `main` or the dotted import path, the line and column count in the file as written, comments included.
The message starts with them: `Line 3, column 36: Expected an expression here.` The faithful parser's errors keep the
reference's words and have no position (`File` is null).

## Cost

A pass over the corpus (310 files, comment removal, imports and rewrites included) takes about 29 ms with the grammar
parser and 33 ms with the faithful one (`net10.0`, Release, after warm-up). Lexing is linear; a range is parsed once,
except a concise combine's or a negation's operand, which is scanned to find its end and then parsed.

## Not done

- No dialect extension yet: this parser is where one would go.
- The default stays the faithful parser. The adapter offers the choice (`parser := 'grammar'`, `docs/fabricator.md`);
  the compiler takes whatever rules it is given.
- No IDE support (spans per token would serve one).
