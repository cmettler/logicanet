using System.Collections.Immutable;

namespace Logicanet.Syntax.Internal.Grammar;

/// <summary>
/// The second Logica parser: a tokenizer, recursive descent for statements, heads, records and propositions, and a
/// Pratt parser for operators. It builds the same syntax trees as the faithful <see cref="Parser"/> (its node
/// builders are shared), takes the reference's lexical decisions where a token grammar can, accepts a few programs
/// the reference rejects only because it splits text (<c>docs/grammar.md</c>), and reports errors in its own words.
/// </summary>
/// <param name="funMode">The reference's fun mode: extra infix operators.</param>
internal sealed class GrammarParser(bool funMode) : IStatementParser
{
    /// <inheritdoc/>
    public bool FunMode { get; } = funMode;

    /// <inheritdoc/>
    public void EndStatement()
    {
    }

    /// <inheritdoc/>
    public (Rule Annotation, Rule Rule)? ParseFunctionRule(SourceSpan s) => new GrammarStatement(this, s).ParseFunctionRule();

    /// <inheritdoc/>
    public Rule? ParseFunctorRule(SourceSpan s) => new GrammarStatement(this, s).ParseFunctorRule();

    /// <inheritdoc/>
    public Rule ParseRule(SourceSpan s) => new GrammarStatement(this, s).ParseRule();
}

/// <summary>A run of tokens, <c>[Lo, Hi)</c>.</summary>
internal readonly record struct TokenRange(int Lo, int Hi)
{
    public bool IsEmpty => Hi <= Lo;
}

/// <summary>The parse of one statement: its tokens and the functions over them.</summary>
internal sealed partial class GrammarStatement
{
    private const string Combine = "combine";

    private readonly GrammarParser owner;
    private readonly string text;
    private readonly Token[] t;
    private readonly int textEnd;
    private readonly string[] operators;

    public GrammarStatement(GrammarParser owner, SourceSpan statement)
    {
        this.owner = owner;
        text = statement.Heritage;
        textEnd = statement.End;
        t = Lexer.Lex(statement, owner.FunMode);
        operators = owner.FunMode ? Parser.FunOperators : Parser.Operators;
        Whole = statement;
    }

    private SourceSpan Whole { get; }

    private TokenRange All => new TokenRange(0, t.Length);

    // ---------------------------------------------------------------- statements

    public (Rule Annotation, Rule Rule)? ParseFunctionRule()
    {
        if (CountTop(All, "-->", out int arrow) != 1)
        {
            return null;
        }

        TokenRange callRange = Strip(new TokenRange(0, arrow));
        if (!TryCall(callRange.Lo, callRange, isAggregationAllowed: false, out Call? call, out int end) || end != callRange.Hi)
        {
            throw Error("The left side of '-->' is a predicate call: F(x) --> expression.", callRange);
        }

        string callText = text[Whole.Start..t[arrow].Start];
        string valueText = text[t[arrow].End..Whole.End];
        Rule annotation = new GrammarStatement(owner, new SourceSpan($"@CompileAsUdf({call!.PredicateName})")).ParseRule();
        Rule rule = new GrammarStatement(owner, new SourceSpan(callText + " = " + valueText)).ParseRule();
        return (annotation, rule);
    }

    public Rule? ParseFunctorRule()
    {
        if (CountTop(All, ":=", out int at) != 1)
        {
            return null;
        }

        TokenRange newPredicateRange = Strip(new TokenRange(0, at));
        TokenRange definitionRange = Strip(new TokenRange(at + 1, t.Length));
        Expression newPredicate = ParseExpression(newPredicateRange);
        Expression definitionExpression = ParseExpression(definitionRange);
        if (definitionExpression is not CallExpression { Call: var definition })
        {
            throw Error(Parser.FunctorSyntaxErrorMessage, definitionRange);
        }

        if (newPredicate is not LiteralExpression { Literal: PredicateLiteral })
        {
            throw Error(Parser.FunctorSyntaxErrorMessage, newPredicateRange);
        }

        var applicant = new LiteralExpression(new PredicateLiteral(definition.PredicateName), null);
        var arguments = new RecordExpression(definition.Record, null);
        var head = new Call(
            "@Make",
            new Record(
            [
                FieldValue.Of(FieldKey.Of(0), newPredicate),
                FieldValue.Of(FieldKey.Of(1), applicant),
                FieldValue.Of(FieldKey.Of(2), arguments),
            ]));
        return new Rule(head, null, Whole);
    }

    public Rule ParseRule()
    {
        int count = CountTop(All, ":-", out int colonDash);
        if (count > 1)
        {
            throw Error("A rule has one ':-'. Did you forget a ';' before the next rule?", TokenAt(NthTop(All, ":-", 2)));
        }

        TokenRange head = Strip(count == 0 ? All : new TokenRange(0, colonDash));
        if (head.IsEmpty)
        {
            throw count == 0
                ? Error("A rule starts with a predicate call: its head.", All)
                : Error("A rule starts with a predicate call: its head.", TokenAt(colonDash));
        }

        if (!TryCall(head.Lo, head, isAggregationAllowed: true, out Call? call, out int pos))
        {
            throw Error("A rule starts with a predicate call: its head.", head);
        }

        TokenRange callRange = new TokenRange(head.Lo, pos);
        int valueEnd = pos;
        while (valueEnd < head.Hi && !(t[valueEnd].Depth == t[head.Lo].Depth && IsDenotation(valueEnd)))
        {
            valueEnd++;
        }

        bool aggregating = false;
        TokenRange value = new TokenRange(pos, valueEnd);
        if (!value.IsEmpty)
        {
            int equals = CountEquals(value, out int equalsToken);
            if (equals == 0)
            {
                throw Error("A rule's head is a predicate call, then '= value' or 'Op= value', then its denotations.", value);
            }

            if (equals > 1)
            {
                throw Error("The value of a head has one '='; put a comparison in parentheses: F(x) = (a == b).", value);
            }

            string op = text[t[pos].Start..(t[equalsToken].End - 1)].Trim();
            TokenRange expressionRange = Strip(new TokenRange(equalsToken + 1, valueEnd));
            if (op.Length == 0)
            {
                call = call! with { Record = new Record(call.Record.FieldValues.Add(FieldValue.Of(FieldKey.LogicaValue, ParseExpression(expressionRange)))) };
            }
            else
            {
                SourceSpan heritage = Span(t[pos - 1].End, t[valueEnd - 1].End);
                Aggregation aggregation = Aggregation.Create(op, ParseExpression(expressionRange), heritage);
                call = call! with { Record = new Record(call.Record.FieldValues.Add(FieldValue.Of(FieldKey.LogicaValue, aggregation))) };
                aggregating = true;
            }
        }

        RuleDenotations denotations = RuleDenotations.None;
        Record? orderBy = null;
        Record? limit = null;
        int i = valueEnd;
        while (i < head.Hi)
        {
            string word = TokenText(i);
            int at = i++;
            switch (word)
            {
                case "distinct":
                    denotations = Add(denotations, RuleDenotations.Distinct, at);
                    break;
                case "couldbe":
                    denotations = Add(denotations, RuleDenotations.CouldBe, at);
                    break;
                case "cantbe":
                    denotations = Add(denotations, RuleDenotations.CantBe, at);
                    break;
                case "shouldbe":
                    denotations = Add(denotations, RuleDenotations.ShouldBe, at);
                    break;
                case "order_by" or "limit":
                    if ((word == "limit" ? limit : orderBy) is not null)
                    {
                        throw Error($"A head has one '{word}'.", TokenAt(at));
                    }

                    TokenRange arguments;
                    if (i < head.Hi && IsOpen(i, '('))
                    {
                        arguments = new TokenRange(i + 1, t[i].Match);
                        i = t[i].Match + 1;
                    }
                    else
                    {
                        int argumentsEnd = i;
                        while (argumentsEnd < head.Hi && !IsDenotation(argumentsEnd))
                        {
                            argumentsEnd++;
                        }

                        arguments = new TokenRange(i, argumentsEnd);
                        i = argumentsEnd;
                    }

                    arguments = Strip(arguments);
                    if (!arguments.IsEmpty && IsOpen(arguments.Lo, '('))
                    {
                        throw Error($"The arguments of '{word}' are a list of expressions: {word}(a, b).", arguments);
                    }

                    Record record = ParseRecordInternals(arguments);
                    if (word == "limit")
                    {
                        limit = record;
                    }
                    else
                    {
                        orderBy = record;
                    }

                    break;
                default:
                    throw Error(
                        "After the head's call and value come only denotations: distinct, order_by(...), limit(...), "
                        + "couldbe, cantbe, shouldbe.",
                        TokenAt(at));
            }
        }

        bool distinct = (denotations & RuleDenotations.Distinct) != 0;
        if (!distinct && !aggregating)
        {
            CheckAggregationCoherence(call!, callRange);
        }

        if (aggregating)
        {
            denotations |= RuleDenotations.Distinct;
        }

        Proposition? body = null;
        if (count == 1)
        {
            TokenRange bodyRange = Strip(new TokenRange(colonDash + 1, t.Length));
            if (bodyRange.IsEmpty)
            {
                throw Error("The body after ':-' is empty.", TokenAt(colonDash));
            }

            body = ParseProposition(bodyRange);
        }

        return new Rule(call!, body, Whole, denotations, orderBy, limit);
    }

    private RuleDenotations Add(RuleDenotations denotations, RuleDenotations denotation, int at)
    {
        if ((denotations & denotation) != 0)
        {
            throw Error($"A head has one '{TokenText(at)}'.", TokenAt(at));
        }

        return denotations | denotation;
    }

    private bool IsDenotation(int i) =>
        t[i].Kind == TokenKind.Word && TokenText(i) is "distinct" or "order_by" or "limit" or "couldbe" or "cantbe" or "shouldbe";

    private void CheckAggregationCoherence(Call call, TokenRange callRange)
    {
        foreach (FieldValue fieldValue in call.Record.FieldValues)
        {
            if (fieldValue.Aggregation is not null)
            {
                throw Error("A head that aggregates a field is distinct: add 'distinct' after the call.", callRange);
            }
        }
    }

    // ---------------------------------------------------------------- records

    private Record ParseRecordInternals(TokenRange r, bool isRecordLiteral = false, bool isAggregationAllowed = false)
    {
        r = Strip(r);
        if (CountTop(r, ":-", out int colonDash) > 0)
        {
            throw Error(
                "':-' inside parentheses: to apply a function to a combine, put the combine in a variable first.",
                TokenAt(colonDash));
        }

        if (r.IsEmpty)
        {
            return Record.Empty;
        }

        List<TokenRange> fieldValues = SplitTop(r, ",");
        var result = ImmutableArray.CreateBuilder<FieldValue>(fieldValues.Count);
        bool hadRestOf = false;
        bool positionalOk = true;
        for (int idx = 0; idx < fieldValues.Count; idx++)
        {
            TokenRange field = fieldValues[idx];
            if (field.IsEmpty)
            {
                throw Error("Expected a field here, between two commas.", AfterRange(idx == 0 ? r.Lo : fieldValues[idx - 1].Hi));
            }

            if (hadRestOf)
            {
                throw Error("'..rest' is the last field.", field);
            }

            if (field.Hi - field.Lo >= 2 && IsSymbol(field.Lo, ".") && IsSymbol(field.Lo + 1, ".") && !t[field.Lo + 1].SpaceBefore)
            {
                if (isRecordLiteral)
                {
                    throw Error("A record literal {...} has no '..rest'.", field);
                }

                Expression rest = ParseExpression(new TokenRange(field.Lo + 2, field.Hi));
                result.Add(new FieldValue(FieldKey.Rest, rest, null, Parser.ObservedFields(result)));
                hadRestOf = true;
                positionalOk = false;
                continue;
            }

            int colons = CountTop(field, ":", out int colon);
            if (colons > 1)
            {
                throw Error("A field is 'name: value'; this one has more than one ':'.", TokenAt(NthTop(field, ":", 2)));
            }

            if (colons == 1)
            {
                positionalOk = false;
                TokenRange name = new TokenRange(field.Lo, colon);
                TokenRange valueRange = Strip(new TokenRange(colon + 1, field.Hi));
                string fieldName = name.IsEmpty ? string.Empty : text[t[name.Lo].Start..t[name.Hi - 1].End];
                if (valueRange.IsEmpty)
                {
                    valueRange = name;
                    if (fieldName.Length > 0 && fieldName[0] is >= 'A' and <= 'Z')
                    {
                        throw Error(
                            "A field name does not start with a capital letter, which marks predicates. Backtick it "
                            + "and give its value: Q(`A`: a).",
                            name);
                    }

                    if (fieldName.Length > 0 && fieldName[0] == '`')
                    {
                        throw Error("A backticked field needs its value: Q(`a b`: x).", name);
                    }
                }

                result.Add(FieldValue.Of(FieldKey.Of(fieldName), ParseExpression(valueRange)));
                continue;
            }

            int questions = CountTop(field, "?", out int question);
            if (questions > 1)
            {
                throw Error("An aggregated field is 'name? Op= value'; this one has more than one '?'.", field);
            }

            if (questions == 1)
            {
                if (!isAggregationAllowed)
                {
                    throw Error("Only the head of a rule aggregates fields (name? Op= value).", field);
                }

                positionalOk = false;
                TokenRange name = new TokenRange(field.Lo, question);
                if (name.IsEmpty)
                {
                    throw Error("An aggregated field has a name: name? Op= value.", field);
                }

                TokenRange valueRange = Strip(new TokenRange(question + 1, field.Hi));
                if (valueRange.IsEmpty || CountEquals(valueRange, out int equalsToken) != 1)
                {
                    throw Error("An aggregated field is 'name? Op= value', with one '='.", field);
                }

                string op = text[t[valueRange.Lo].Start..(t[equalsToken].End - 1)].Trim();
                Expression argument = ParseExpression(new TokenRange(equalsToken + 1, valueRange.Hi));
                string fieldName = text[t[name.Lo].Start..t[name.Hi - 1].End];
                result.Add(FieldValue.Of(FieldKey.Of(fieldName), Aggregation.Create(op, argument, Span(valueRange))));
                continue;
            }

            if (!positionalOk)
            {
                throw Error("Positional arguments come before named ones.", field);
            }

            result.Add(FieldValue.Of(FieldKey.Of(idx), ParseExpression(field)));
        }

        return new Record(result.MoveToImmutable());
    }

    // ---------------------------------------------------------------- calls

    /// <summary>
    /// A call at token <paramref name="i"/>: a name, then <c>(</c> (whitespace between them is allowed), as the
    /// reference reads names: letters, digits and <c>@ _ . $ { } + - `</c> (and fun mode's operator characters),
    /// <c>!</c>, <c>++?</c>, <c>-&gt;</c>, or anything in backticks.
    /// </summary>
    private bool TryCall(int i, TokenRange r, bool isAggregationAllowed, out Call? call, out int end)
    {
        call = null;
        end = i;
        if (!TryName(i, r, '(', allowSpace: true, out string? name, out int open))
        {
            return false;
        }

        Record arguments = ParseRecordInternals(new TokenRange(open + 1, t[open].Match), isAggregationAllowed: isAggregationAllowed);
        call = new Call(name!, arguments);
        end = t[open].Match + 1;
        return true;
    }

    /// <summary><c>Name{value :- body}</c>.</summary>
    private bool TryUltraConciseCombine(int i, TokenRange r, out CombineExpression? combine, out int end)
    {
        combine = null;
        end = i;
        if (!TryName(i, r, '{', allowSpace: false, out string? name, out int open))
        {
            return false;
        }

        TokenRange arguments = new TokenRange(open + 1, t[open].Match);
        end = t[open].Match + 1;
        SourceSpan span = Span(new TokenRange(i, end));
        int count = CountTop(arguments, ":-", out int colonDash);
        if (count > 1)
        {
            throw Error("A combine has one ':-'.", TokenAt(NthTop(arguments, ":-", 2)));
        }

        TokenRange value = count == 0 ? arguments : Strip(new TokenRange(arguments.Lo, colonDash));
        TokenRange body = count == 0 ? default : Strip(new TokenRange(colonDash + 1, arguments.Hi));
        Expression parsedExpression = ParseExpression(value);
        ConjunctionProposition? parsedBody = body.IsEmpty ? null : ParseConjunction(body);
        combine = new CombineExpression(Parser.BuildTreeForCombine(parsedExpression, name!, parsedBody, span), span);
        return true;
    }

    private bool TryName(int i, TokenRange r, char opening, bool allowSpace, out string? name, out int open)
    {
        name = null;
        open = -1;
        if (i >= r.Hi)
        {
            return false;
        }

        int p = t[i].Start;
        int next;
        if (IsSymbol(i, "->") || IsSymbol(i, "!") || IsSymbol(i, "++?"))
        {
            name = TokenText(i);
            next = i + 1;
            allowSpace = false;
        }
        else if (t[i].Kind == TokenKind.Backtick && i + 1 < r.Hi && t[i + 1].Start == t[i].End && IsOpen(i + 1, opening))
        {
            name = TokenText(i) switch { "`=`" => "=", "`~`" => "~", var n => n };
            next = i + 1;
        }
        else
        {
            System.Buffers.SearchValues<char> nameChars = owner.FunMode ? Parser.FunNameChars : Parser.NameChars;
            int limit = t[r.Hi - 1].End;
            int k = p;
            int braces = 0;
            // '+' and '-' join a name only at its start (-, -+- in fun mode): x+F(y) is x + F(y).
            while (k < limit && nameChars.Contains(text[k]) && !(opening == '{' && text[k] == '{')
                && !(k > p && text[k] is '+' or '-' && !IsSymbolicName(text, p, k)))
            {
                braces += text[k] switch { '{' => 1, '}' => -1, _ => 0 };
                k++;
            }

            if (k == p || braces != 0)
            {
                return false;
            }

            next = i;
            while (next < r.Hi && t[next].Start < k)
            {
                next++;
            }

            if (next >= r.Hi || t[next - 1].End != k)
            {
                return false;
            }

            name = text[p..k];
            if (name.StartsWith('-') && name.AsSpan().ContainsAny(Parser.AsciiAlphanumericOrUnderscore))
            {
                // -A() is the unary minus of A(), not a call of '-A'.
                return false;
            }

            // A space before '(' only after a name: Q (x), not 0++ (x).
            if (t[next].SpaceBefore && (!allowSpace || IsKeywordName(name) || !IsPlainName(name)))
            {
                return false;
            }
        }

        if (next >= r.Hi || !IsOpen(next, opening) || (t[next].SpaceBefore && !allowSpace))
        {
            return false;
        }

        open = next;
        return true;
    }

    // A name of operator characters only, like - or -+-.
    private static bool IsSymbolicName(string text, int start, int end)
    {
        for (int k = start; k < end; k++)
        {
            if (Lexer.IsWordChar(text[k]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsPlainName(string name) =>
        (char.IsAsciiLetter(name[0]) || name[0] is '_' or '@' or '`') && (Lexer.IsWordChar(name[^1]) || name[^1] == '`');

    private static bool IsKeywordName(string name) =>
        name is "if" or "then" or "else" or "combine" or "in" or "is" or "not";

    // ---------------------------------------------------------------- helpers

    private string TokenText(int i) => text[t[i].Start..t[i].End];

    private bool IsSymbol(int i, string symbol) =>
        t[i].Kind == TokenKind.Symbol && t[i].End - t[i].Start == symbol.Length
        && string.CompareOrdinal(text, t[i].Start, symbol, 0, symbol.Length) == 0;

    private bool IsWord(int i, string word) =>
        t[i].Kind == TokenKind.Word && t[i].End - t[i].Start == word.Length
        && string.CompareOrdinal(text, t[i].Start, word, 0, word.Length) == 0;

    private bool IsOpen(int i, char bracket) => t[i].Kind == TokenKind.Open && text[t[i].Start] == bracket;

    /// <summary>A keyword where the reference sees one: the word, then whitespace (<c>if(x)</c> is a call).</summary>
    private bool IsKeyword(int i, TokenRange r, string word) =>
        i < r.Hi && IsWord(i, word) && t[i].End < textEnd && PythonText.IsSpace(text[t[i].End]);

    /// <summary>Removes redundant outer parentheses, repeatedly.</summary>
    private TokenRange Strip(TokenRange r)
    {
        while (!r.IsEmpty && IsOpen(r.Lo, '(') && t[r.Lo].Match == r.Hi - 1)
        {
            r = new TokenRange(r.Lo + 1, r.Hi - 1);
        }

        return r;
    }

    private int Depth(TokenRange r) => r.IsEmpty ? 0 : t[r.Lo].Depth;

    /// <summary>The number of <paramref name="symbol"/> tokens at the top level of <paramref name="r"/>; the last one.</summary>
    private int CountTop(TokenRange r, string symbol, out int last)
    {
        last = -1;
        int count = 0;
        int depth = Depth(r);
        for (int i = r.Lo; i < r.Hi; i++)
        {
            if (t[i].Depth == depth && IsSymbol(i, symbol))
            {
                count++;
                last = i;
            }
        }

        return count;
    }

    private int NthTop(TokenRange r, string symbol, int n)
    {
        int depth = Depth(r);
        for (int i = r.Lo; i < r.Hi; i++)
        {
            if (t[i].Depth == depth && IsSymbol(i, symbol) && --n == 0)
            {
                return i;
            }
        }

        return r.Lo;
    }

    /// <summary>
    /// The number of <c>=</c> characters at the top level, as the reference counts them in text (<c>==</c> has two,
    /// <c>&lt;=</c> one); <paramref name="token"/> is the token of the last, which must end with it.
    /// </summary>
    private int CountEquals(TokenRange r, out int token)
    {
        token = -1;
        int count = 0;
        int depth = Depth(r);
        for (int i = r.Lo; i < r.Hi; i++)
        {
            if (t[i].Depth != depth || t[i].Kind != TokenKind.Symbol)
            {
                continue;
            }

            for (int k = t[i].Start; k < t[i].End; k++)
            {
                if (text[k] == '=')
                {
                    count++;
                    token = i;
                }
            }
        }

        if (count == 1 && text[t[token].End - 1] != '=')
        {
            count = 2;
        }

        return count;
    }

    /// <summary>The parts between top-level <paramref name="symbol"/> tokens, each stripped.</summary>
    private List<TokenRange> SplitTop(TokenRange r, string symbol)
    {
        var parts = new List<TokenRange>();
        int depth = Depth(r);
        int start = r.Lo;
        for (int i = r.Lo; i < r.Hi; i++)
        {
            if (t[i].Depth == depth && IsSymbol(i, symbol))
            {
                parts.Add(Strip(new TokenRange(start, i)));
                start = i + 1;
            }
        }

        parts.Add(Strip(new TokenRange(start, r.Hi)));
        return parts;
    }

    private SourceSpan Span(TokenRange r) =>
        r.IsEmpty ? AfterRange(r.Lo).Span : Span(t[r.Lo].Start, t[r.Hi - 1].End);

    private SourceSpan Span(int start, int end) => new SourceSpan(text, start, end - start);

    private ErrorAt TokenAt(int i) => new ErrorAt(Span(t[i].Start, t[i].End));

    private ErrorAt AfterRange(int i) =>
        new ErrorAt(i < t.Length ? Span(t[i].Start, t[i].Start) : Span(textEnd, textEnd));

    private static LogicaParseException Error(string message, ErrorAt at) => new LogicaParseException(message, at.Span);

    private LogicaParseException Error(string message, TokenRange r) => new LogicaParseException(message, Span(r));

    private readonly record struct ErrorAt(SourceSpan Span);
}
