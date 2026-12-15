using System.Collections.Immutable;

namespace Logicanet.Syntax.Internal.Grammar;

internal sealed partial class GrammarStatement
{
    // ---------------------------------------------------------------- propositions

    /// <summary>
    /// A proposition, deciding its form in the reference's order: <c>|</c>, <c>,</c>, <c>&lt;=&gt;</c> (fun mode),
    /// <c>=&gt;</c>, a call, <c>&amp;&amp;</c> and <c>||</c> (looser than in expressions), one <c>==</c>, one
    /// <c>in</c>, a concise combine, then an operator expression (where <c>~</c> is also binary) or a negation.
    /// </summary>
    private Proposition ParseProposition(TokenRange r)
    {
        System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();
        r = Strip(r);
        if (r.IsEmpty)
        {
            throw Error("Expected a proposition here.", AfterRange(r.Lo));
        }

        List<TokenRange> disjuncts = SplitTop(r, "|");
        if (disjuncts.Count > 1)
        {
            var result = ImmutableArray.CreateBuilder<Proposition>(disjuncts.Count);
            foreach (TokenRange disjunct in disjuncts)
            {
                result.Add(ParseProposition(disjunct));
            }

            return new DisjunctionProposition(result.MoveToImmutable());
        }

        List<TokenRange> conjuncts = SplitTop(r, ",");
        if (conjuncts.Count > 1)
        {
            return Conjuncts(conjuncts);
        }

        if (owner.FunMode && CountTop(r, "<=>", out int equivalence) == 1)
        {
            TokenRange left = Strip(new TokenRange(r.Lo, equivalence));
            TokenRange right = Strip(new TokenRange(equivalence + 1, r.Hi));
            Proposition leftProposition = ParseProposition(left);
            Proposition rightProposition = ParseProposition(right);
            SourceSpan s = Span(r);
            return new ConjunctionProposition(
            [
                new ConjunctionProposition(
                [
                    Parser.PropositionalImplication(s, Span(right), leftProposition, rightProposition),
                    Parser.PropositionalImplication(s, Span(left), rightProposition, leftProposition),
                ]),
            ]);
        }

        if (CountTop(r, "=>", out int implies) == 1)
        {
            return PropositionalImplication(r, implies);
        }

        if (IsKeyword(r.Lo, r, "if"))
        {
            throw Error("if-then-else is an expression, not a proposition: write x == (if c then a else b).", TokenAt(r.Lo));
        }

        if (TryName(r.Lo, r, '(', allowSpace: true, out _, out int open) && t[open].Match == r.Hi - 1
            && TryCall(r.Lo, r, isAggregationAllowed: false, out Call? call, out _))
        {
            return new PredicateProposition(call!);
        }

        // At proposition level && binds looser than ||: the reverse of the expression order.
        foreach (string logical in (ReadOnlySpan<string>)["&&", "||"])
        {
            if (CountTop(r, logical, out int last) > 0)
            {
                Expression left = ParseExpression(Strip(new TokenRange(r.Lo, last)));
                Expression right = ParseExpression(Strip(new TokenRange(last + 1, r.Hi)));
                return new PredicateProposition(new Call(logical, Infix(left, right)));
            }
        }

        if (CountTop(r, "==", out int equals) == 1)
        {
            Expression left = ParseExpression(Strip(new TokenRange(r.Lo, equals)));
            Expression right = ParseExpression(Strip(new TokenRange(equals + 1, r.Hi)));
            return new UnificationProposition(left, right);
        }

        if (CountTopIn(r, out int inAt) == 1)
        {
            // The reference parses the list first.
            Expression list = ParseExpression(Strip(new TokenRange(inAt + 1, r.Hi)));
            Expression element = ParseExpression(Strip(new TokenRange(r.Lo, inAt)));
            return new InclusionProposition(element, list);
        }

        if (ParseConciseCombine(r) is { } conciseCombine)
        {
            return conciseCombine;
        }

        if (BinaryTilde(r) is { } tilde)
        {
            return tilde;
        }

        int i = r.Lo;
        Expression expression = Pratt(ref i, r, 0, proposition: true, out bool isOperator);
        if (i < r.Hi)
        {
            throw Unexpected(i);
        }

        if (isOperator && expression is CallExpression { Call: var operation })
        {
            return new PredicateProposition(operation);
        }

        throw Error(
            "Expected a proposition: a predicate call, a comparison, 'x == y', 'x in list', a negation '~P' or an "
            + "aggregation 'x Op= value'.",
            r);
    }

    private ConjunctionProposition Conjuncts(List<TokenRange> conjuncts)
    {
        var result = ImmutableArray.CreateBuilder<Proposition>(conjuncts.Count);
        foreach (TokenRange conjunct in conjuncts)
        {
            result.Add(ParseProposition(conjunct));
        }

        return new ConjunctionProposition(result.MoveToImmutable());
    }

    /// <summary>The body of a combine or a negation: always a conjunction.</summary>
    private ConjunctionProposition ParseConjunction(TokenRange r)
    {
        r = Strip(r);
        List<TokenRange> conjuncts = SplitTop(r, ",");
        return conjuncts.Count > 1 ? Conjuncts(conjuncts) : new ConjunctionProposition([ParseProposition(r)]);
    }

    /// <summary><c>A =&gt; B</c>, as <c>~(A, ~B)</c>.</summary>
    private PredicateProposition PropositionalImplication(TokenRange r, int implies)
    {
        TokenRange conditionRange = Strip(new TokenRange(r.Lo, implies));
        TokenRange consequenceRange = Strip(new TokenRange(implies + 1, r.Hi));
        Proposition condition = ParseProposition(conditionRange);
        Proposition consequence = ParseProposition(consequenceRange);
        return Parser.PropositionalImplication(Span(r), Span(consequenceRange), condition, consequence);
    }

    /// <summary>
    /// <c>x ~ T</c>: <c>~</c> is binary only at the top of a proposition with no looser operator in it, split at its
    /// last occurrence, both sides expressions (where <c>~</c> is a negation again).
    /// </summary>
    private PredicateProposition? BinaryTilde(TokenRange r)
    {
        int depth = Depth(r);
        int last = -1;
        int tildeLevel = Level("~");
        for (int i = r.Lo; i < r.Hi; i++)
        {
            if (t[i].Depth != depth || t[i].Kind != TokenKind.Symbol)
            {
                continue;
            }

            string symbol = TokenText(i);
            if (symbol == "~")
            {
                last = i;
            }
            else if (Level(symbol) is >= 0 and var level && level < tildeLevel)
            {
                return null;
            }
        }

        // ~P(x) is a negation; x !~ y is the reference's special case, not a binary '~'.
        if (last <= r.Lo || (IsSymbol(last - 1, "!") && !t[last].SpaceBefore))
        {
            return null;
        }

        Expression left = ParseExpression(Strip(new TokenRange(r.Lo, last)));
        Expression right = ParseExpression(Strip(new TokenRange(last + 1, r.Hi)));
        return new PredicateProposition(new Call("~", Infix(left, right)));
    }

    /// <summary>The number of top-level <c>in</c> operators (an <c>in</c> after an operand); the last one.</summary>
    private int CountTopIn(TokenRange r, out int last)
    {
        last = -1;
        int count = 0;
        int depth = Depth(r);
        for (int i = r.Lo + 1; i < r.Hi; i++)
        {
            if (t[i].Depth == depth && IsWord(i, "in"))
            {
                count++;
                last = i;
            }
        }

        return count;
    }

    /// <summary>
    /// <c>x Op= e</c> or <c>x Op= e :- body</c>, the same as <c>x == (combine Op= e :- body)</c>. The operator is
    /// the last whitespace-separated word before the one <c>=</c>, as the reference reads it.
    /// </summary>
    private UnificationProposition? ParseConciseCombine(TokenRange r)
    {
        if (CountEquals(r, out int equalsToken) != 1 || !IsSymbol(equalsToken, "="))
        {
            return null;
        }

        // The last part before '=' when the text is split on whitespace outside brackets.
        int opStart = equalsToken - 1;
        while (opStart > r.Lo)
        {
            if (t[opStart].Kind == TokenKind.Close)
            {
                opStart = t[opStart].Match;
            }

            if (opStart == r.Lo || t[opStart].SpaceBefore)
            {
                break;
            }

            opStart--;
        }

        if (opStart <= r.Lo)
        {
            return null;
        }

        string op = text[t[opStart].Start..t[equalsToken - 1].End];
        if (op is "!" or "<" or ">" || PythonText.IsLowerFirst(op))
        {
            return null;
        }

        Expression left = ParseExpression(new TokenRange(r.Lo, opStart));
        // As in the reference, the part after '=' is stripped first: x += (1 :- M(x)) has a body.
        TokenRange rest = Strip(new TokenRange(equalsToken + 1, r.Hi));
        int count = CountTop(rest, ":-", out int colonDash);
        if (count > 1)
        {
            throw Error("A combine has one ':-'.", TokenAt(NthTop(rest, ":-", 2)));
        }

        TokenRange expressionRange = Strip(count == 0 ? rest : new TokenRange(rest.Lo, colonDash));
        TokenRange body = count == 0 ? default : Strip(new TokenRange(colonDash + 1, rest.Hi));
        Expression parsedExpression = ParseExpression(expressionRange);
        ConjunctionProposition? parsedBody = body.IsEmpty ? null : ParseConjunction(body);
        SourceSpan s = Span(r);
        Rule combine = Parser.BuildTreeForCombine(parsedExpression, op, parsedBody, s);
        return new UnificationProposition(left, new CombineExpression(combine, s));
    }

    // ---------------------------------------------------------------- expressions

    /// <summary>
    /// An expression over a whole range: <c>combine</c> and <c>if</c> run to its end, one <c>=&gt;</c> makes it an
    /// implication; otherwise operators by precedence (<see cref="Pratt"/>).
    /// </summary>
    private Expression ParseExpression(TokenRange r)
    {
        System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();
        r = Strip(r);
        if (r.IsEmpty)
        {
            throw Error("Expected an expression here.", AfterRange(r.Lo));
        }

        if (IsKeyword(r.Lo, r, Combine))
        {
            return ParseCombine(r);
        }

        if (IsKeyword(r.Lo, r, "if"))
        {
            int end = ImplicationEnd(r.Lo, r);
            if (end < r.Hi)
            {
                throw Unexpected(end);
            }

            return ParseImplication(r.Lo, end);
        }

        if (CountTop(r, "=>", out int implies) == 1)
        {
            return new CallExpression(PropositionalImplication(r, implies).Call, Span(r));
        }

        int i = r.Lo;
        Expression expression = Pratt(ref i, r, 0, proposition: false, out _);
        if (i < r.Hi)
        {
            throw Unexpected(i);
        }

        return expression;
    }

    /// <summary><c>combine Op= e :- body</c>, to the end of the range.</summary>
    private CombineExpression ParseCombine(TokenRange r)
    {
        int fullStart = t[r.Lo].Start + Combine.Length + 1;
        SourceSpan fullText = Span(fullStart, t[r.Hi - 1].End);
        TokenRange rest = new TokenRange(r.Lo + 1, r.Hi);
        int count = CountTop(rest, ":-", out int colonDash);
        if (count > 1)
        {
            throw Error("A combine has one ':-'.", TokenAt(NthTop(rest, ":-", 2)));
        }

        TokenRange value = Strip(count == 0 ? rest : new TokenRange(rest.Lo, colonDash));
        TokenRange body = count == 0 ? default : Strip(new TokenRange(colonDash + 1, rest.Hi));
        if (value.IsEmpty || CountEquals(value, out int equalsToken) != 1)
        {
            throw Error("A combine is 'combine Op= value :- body', with one '=' before the body.", r);
        }

        string op = text[t[value.Lo].Start..(t[equalsToken].End - 1)].Trim();
        Expression parsedExpression = ParseExpression(new TokenRange(equalsToken + 1, value.Hi));
        ConjunctionProposition? parsedBody = body.IsEmpty ? null : ParseConjunction(body);
        return new CombineExpression(Parser.BuildTreeForCombine(parsedExpression, op, parsedBody, fullText), Span(r));
    }

    /// <summary><c>if c1 then e1 else if c2 then e2 else e3</c>, from the <c>if</c> at <paramref name="i"/> to <paramref name="end"/>.</summary>
    private ImplicationExpression ParseImplication(int i, int end)
    {
        var range = new TokenRange(i, end);
        var ifThens = ImmutableArray.CreateBuilder<IfThen>();
        int pos = i + 1;
        int otherwiseStart;
        while (true)
        {
            int then = FindBranchEnd(pos, range, "then");
            if (then < 0)
            {
                throw Error("Expected 'then' after the condition of 'if'.", new TokenRange(i, end));
            }

            int @else = FindBranchEnd(then + 1, range, "else");
            if (@else < 0)
            {
                throw Error("Expected 'else' after the 'then' branch: if-then-else always has one.", new TokenRange(i, end));
            }

            Expression condition = ParseExpression(new TokenRange(pos, then));
            Expression consequence = ParseExpression(new TokenRange(then + 1, @else));
            ifThens.Add(new IfThen(condition, consequence));
            if (@else + 1 < end && IsWord(@else + 1, "if"))
            {
                // The reference splits on the text "else if" before anything that is not a letter or digit.
                pos = @else + 2;
                continue;
            }

            otherwiseStart = @else + 1;
            break;
        }

        Expression otherwise = ParseExpression(new TokenRange(otherwiseStart, end));
        return new ImplicationExpression(ifThens.ToImmutable(), otherwise, Span(range));
    }

    /// <summary>The first top-level <paramref name="keyword"/> from <paramref name="pos"/> that no nested <c>if</c> owns, or -1.</summary>
    private int FindBranchEnd(int pos, TokenRange r, string keyword)
    {
        int depth = t[r.Lo].Depth;
        for (int j = pos; j < r.Hi; j++)
        {
            if (t[j].Depth != depth)
            {
                continue;
            }

            if (IsKeyword(j, r, "if"))
            {
                j = ImplicationEnd(j, r) - 1;
                continue;
            }

            if (IsWord(j, keyword))
            {
                return j;
            }
        }

        return -1;
    }

    /// <summary>Where the <c>if</c> at <paramref name="i"/> ends: its last branch runs to the end of the range or to
    /// a <c>then</c> or <c>else</c> that belongs to an enclosing <c>if</c>.</summary>
    private int ImplicationEnd(int i, TokenRange r)
    {
        int pos = i + 1;
        while (true)
        {
            int then = FindBranchEnd(pos, r, "then");
            int @else = then < 0 ? -1 : FindBranchEnd(then + 1, r, "else");
            if (@else < 0)
            {
                return r.Hi;
            }

            if (@else + 1 < r.Hi && IsWord(@else + 1, "if"))
            {
                pos = @else + 2;
                continue;
            }

            int depth = t[r.Lo].Depth;
            for (int j = @else + 1; j < r.Hi; j++)
            {
                if (t[j].Depth != depth)
                {
                    continue;
                }

                if (IsKeyword(j, r, "if"))
                {
                    j = ImplicationEnd(j, r) - 1;
                    continue;
                }

                if (IsWord(j, "then") || IsWord(j, "else"))
                {
                    return j;
                }
            }

            return r.Hi;
        }
    }

    /// <summary>
    /// Operators by precedence: the reference's list is the table, earlier binding looser, each operator its own
    /// level and left-associative (<c>a * b / c</c> is <c>a * (b / c)</c>). At the top of a proposition <c>~</c> is
    /// also binary.
    /// </summary>
    /// <param name="i">The token to start at; on return, the first token not used.</param>
    /// <param name="r">The range the expression lies in.</param>
    /// <param name="minLevel">Operators looser than this end the expression.</param>
    /// <param name="proposition">At the top of a proposition.</param>
    /// <param name="isOperator">True when the result is an operator's call (or a negation).</param>
    private Expression Pratt(ref int i, TokenRange r, int minLevel, bool proposition, out bool isOperator)
    {
        System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();
        int start = i;
        Expression left = Nud(ref i, r, proposition, out isOperator);
        while (i < r.Hi)
        {
            if (IsSymbol(i, "."))
            {
                left = Subscript(ref i, r, start, left);
                isOperator = false;
                continue;
            }

            if (IsOpen(i, '[') && !t[i].SpaceBefore)
            {
                left = ArraySubscript(ref i, start, left);
                isOperator = false;
                continue;
            }

            string? op = InfixAt(i, r, proposition, out int width);
            if (op is null)
            {
                break;
            }

            int level = Array.IndexOf(operators, op);
            if (level < minLevel)
            {
                break;
            }

            i += width;
            Expression right = Pratt(ref i, r, level + 1, proposition: false, out _);
            left = new CallExpression(new Call(op.Trim(), Infix(left, right)), Span(new TokenRange(start, i)));
            isOperator = true;
        }

        return left;
    }

    private static Record Infix(Expression left, Expression right) =>
        new Record([FieldValue.Of(FieldKey.Left, left), FieldValue.Of(FieldKey.Right, right)]);

    /// <summary>The operator at <paramref name="i"/> as the reference's list writes it, and how many tokens it takes.</summary>
    private string? InfixAt(int i, TokenRange r, bool proposition, out int width)
    {
        width = 1;
        switch (t[i].Kind)
        {
            case TokenKind.Symbol:
                // '~' between operands is a proposition's form (BinaryTilde), not an expression operator.
                string symbol = TokenText(i);
                return symbol != "~" && Array.IndexOf(operators, symbol) >= 0 ? symbol : null;
            case TokenKind.Word:
                if (IsWord(i, "in"))
                {
                    return " in ";
                }

                if (IsWord(i, "is"))
                {
                    // " is not " with its spaces: in x is not-3 the reference sees ' is ' and a variable 'not'.
                    if (i + 1 < r.Hi && IsWord(i + 1, "not") && text[t[i].End] == ' ' && t[i + 1].End < textEnd && text[t[i + 1].End] == ' ')
                    {
                        width = 2;
                        return " is not ";
                    }

                    return " is ";
                }

                return null;
            default:
                return null;
        }
    }

    private int Level(string op) => Array.IndexOf(operators, op);

    /// <summary>The start of an operand: a literal, a variable, a call, a bracket, a keyword form or a prefix operator.</summary>
    private Expression Nud(ref int i, TokenRange r, bool proposition, out bool isOperator)
    {
        isOperator = false;
        if (i >= r.Hi)
        {
            throw Error("Expected an expression here.", AfterRange(i));
        }

        int start = i;
        Token token = t[i];
        switch (token.Kind)
        {
            case TokenKind.Open:
            {
                char bracket = text[token.Start];
                var inner = new TokenRange(i + 1, token.Match);
                i = token.Match + 1;
                if (bracket == '(')
                {
                    return ParseExpression(inner);
                }

                if (bracket == '[')
                {
                    return new LiteralExpression(List(inner), Span(new TokenRange(start, i)));
                }

                return new RecordExpression(ParseRecordInternals(inner, isRecordLiteral: true), Span(new TokenRange(start, i)));
            }

            case TokenKind.Close:
                throw Error($"Expected an expression here, found '{TokenText(i)}'.", TokenAt(i));
            case TokenKind.String:
            {
                SourceSpan span = Span(token.Start, token.End);
                string value = Parser.ParseString(span)
                    ?? throw Error("This is not a string literal: \"...\", '...' or \"\"\"...\"\"\".", TokenAt(i));
                i++;
                return new LiteralExpression(new StringLiteral(value), span);
            }
        }

        if (IsKeyword(i, r, Combine))
        {
            var combineRange = new TokenRange(i, r.Hi);
            i = r.Hi;
            return ParseCombine(combineRange);
        }

        if (IsKeyword(i, r, "if"))
        {
            int end = ImplicationEnd(i, r);
            ImplicationExpression implication = ParseImplication(i, end);
            i = end;
            return implication;
        }

        if (!IsPrefixOverCall(i, r, '(') && TryCall(i, r, isAggregationAllowed: false, out Call? call, out int callEnd))
        {
            i = callEnd;
            return new CallExpression(call!, Span(new TokenRange(start, i)));
        }

        if (!IsPrefixOverCall(i, r, '{') && TryUltraConciseCombine(i, r, out CombineExpression? combine, out int combineEnd))
        {
            i = combineEnd;
            return combine!;
        }

        if (token.Kind == TokenKind.Word)
        {
            SourceSpan span = Span(token.Start, token.End);
            i++;
            return Word(span) ?? throw Error($"'{span}' is not a number, a literal, a predicate or a variable.", TokenAt(start));
        }

        string symbol = TokenText(i);
        switch (symbol)
        {
            case "-" or "+":
            {
                if (SignedNumber(i, r) is { } number)
                {
                    i += 2;
                    return new LiteralExpression(new NumberLiteral(number), Span(new TokenRange(start, i)));
                }

                if (symbol == "+")
                {
                    throw Error("'+' is not a prefix operator.", TokenAt(i));
                }

                return Prefix(ref i, r, symbol, out isOperator);
            }

            case "!":
                return Prefix(ref i, r, symbol, out isOperator);
            case "~":
            {
                int operandEnd = proposition ? SkipExpression(i + 1, r, Level("~") + 1) : SkipPrimary(i + 1, r);
                if (operandEnd == i + 1)
                {
                    throw Error("'~' negates a proposition: ~P(x).", TokenAt(i));
                }

                ConjunctionProposition negated = ParseConjunction(new TokenRange(i + 1, operandEnd));
                SourceSpan span = Span(new TokenRange(start, operandEnd));
                i = operandEnd;
                isOperator = true;
                return new CallExpression(Parser.NegationTree(span, negated).Call, span);
            }

            case "++?":
                i++;
                return new LiteralExpression(new PredicateLiteral("++?"), Span(new TokenRange(start, i)));
            case "∞":
                i++;
                return new LiteralExpression(new NumberLiteral("-1"), Span(new TokenRange(start, i)));
        }

        throw Error($"Expected an expression here, found '{symbol}'.", TokenAt(i));
    }

    /// <summary>A word as the reference reads a whole operand: a number, a literal, a predicate or a variable.</summary>
    private static Expression? Word(SourceSpan span)
    {
        if (Parser.ParseNumber(span) is { } number)
        {
            return new LiteralExpression(new NumberLiteral(number), span);
        }

        if (span.TextEquals("true") || span.TextEquals("false"))
        {
            return new LiteralExpression(new BoolLiteral(span.TextEquals("true")), span);
        }

        if (span.TextEquals("null"))
        {
            return new LiteralExpression(NullLiteral.Instance, span);
        }

        if (Parser.ParsePredicateLiteral(span) is { } predicate)
        {
            return new LiteralExpression(new PredicateLiteral(predicate), span);
        }

        return Parser.ParseVariable(span) is { } variable ? new VariableExpression(FieldKey.Of(variable), span) : null;
    }

    /// <summary><c>-5</c> and <c>+5</c> are numbers when nothing that binds tighter than <c>-</c> follows: the
    /// reference reads the whole operand as a number, and <c>-5 * 2</c> as <c>-(5 * 2)</c>.</summary>
    private string? SignedNumber(int i, TokenRange r)
    {
        if (i + 1 >= r.Hi || t[i + 1].Kind != TokenKind.Word || t[i + 1].SpaceBefore)
        {
            return null;
        }

        if (Parser.ParseNumber(Span(t[i].Start, t[i + 1].End)) is not { } number)
        {
            return null;
        }

        int next = i + 2;
        if (next < r.Hi)
        {
            if (IsSymbol(next, ".") || (IsOpen(next, '[') && !t[next].SpaceBefore))
            {
                return null;
            }

            if (InfixAt(next, r, proposition: false, out _) is { } op && Level(op) > Level("-"))
            {
                return null;
            }
        }

        return number;
    }

    /// <summary>
    /// <c>-(x)</c> and <c>!(x)</c> are calls of <c>-</c> and <c>!</c> (and <c>-{x}</c> a combine) only when nothing
    /// that binds tighter follows: the reference reads <c>-(a) / 2</c> as <c>-((a) / 2)</c>.
    /// </summary>
    private bool IsPrefixOverCall(int i, TokenRange r, char opening)
    {
        if (!(IsSymbol(i, "-") || IsSymbol(i, "!")) || !TryName(i, r, opening, allowSpace: opening == '(', out string? name, out int open)
            || name is not ("-" or "!"))
        {
            return false;
        }

        int after = t[open].Match + 1;
        return after < r.Hi
            && (IsSymbol(after, ".") || (IsOpen(after, '[') && !t[after].SpaceBefore)
                || (InfixAt(after, r, proposition: false, out _) is { } op && Level(op) > Level(name)));
    }

    /// <summary><c>-x</c> or <c>!x</c>: the operand runs over everything that binds tighter than the operator.</summary>
    private CallExpression Prefix(ref int i, TokenRange r, string op, out bool isOperator)
    {
        int start = i;
        i++;
        Expression operand = Pratt(ref i, r, Level(op) + 1, proposition: false, out _);
        isOperator = true;
        return new CallExpression(new Call(op, new Record([FieldValue.Of(FieldKey.Of(0), operand)])), Span(new TokenRange(start, i)));
    }

    private ListLiteral List(TokenRange inner)
    {
        inner = Strip(inner);
        if (inner.IsEmpty)
        {
            return new ListLiteral(ImmutableArray<Expression>.Empty);
        }

        List<TokenRange> elements = SplitTop(inner, ",");
        var parsed = ImmutableArray.CreateBuilder<Expression>(elements.Count);
        foreach (TokenRange element in elements)
        {
            parsed.Add(ParseExpression(element));
        }

        return new ListLiteral(parsed.MoveToImmutable());
    }

    /// <summary><c>r.field</c>. The field is lowercase; the reference also takes an empty one before an operator.</summary>
    private SubscriptExpression Subscript(ref int i, TokenRange r, int start, Expression record)
    {
        int dot = i;
        i++;
        string symbol = string.Empty;
        if (i < r.Hi && t[i].Kind == TokenKind.Word)
        {
            symbol = TokenText(i);
            foreach (char c in symbol)
            {
                if (c is not ((>= 'a' and <= 'z') or (>= '0' and <= '9') or '_'))
                {
                    throw Error("A field after '.' is lowercase: r.field.", TokenAt(i));
                }
            }

            i++;
        }
        else if (i < r.Hi && InfixAt(i, r, proposition: false, out _) is null)
        {
            throw Error("Expected a field name after '.'.", TokenAt(dot));
        }

        return new SubscriptExpression(record, symbol, Span(new TokenRange(start, i)));
    }

    /// <summary><c>a[i, j]</c>, as <c>Element(Element(a, i), j)</c>.</summary>
    private CallExpression ArraySubscript(ref int i, int start, Expression array)
    {
        int open = i;
        i = t[open].Match + 1;
        SourceSpan span = Span(new TokenRange(start, i));
        Record arguments = ParseRecordInternals(new TokenRange(open + 1, t[open].Match));
        Call element = Parser.NestedElement(span, array, arguments)
            ?? throw Error("A subscript has at least one index: a[0].", TokenAt(open));
        return new CallExpression(element, span);
    }

    /// <summary>Where an operand starting at <paramref name="i"/> ends, operators of level <paramref name="minLevel"/>
    /// and tighter included; nothing is parsed.</summary>
    private int SkipExpression(int i, TokenRange r, int minLevel)
    {
        while (i < r.Hi && t[i].Kind == TokenKind.Symbol && TokenText(i) is "-" or "+" or "!" or "~")
        {
            i++;
        }

        i = SkipPrimary(i, r);
        while (i < r.Hi)
        {
            if (IsSymbol(i, "."))
            {
                i += i + 1 < r.Hi && t[i + 1].Kind == TokenKind.Word ? 2 : 1;
                continue;
            }

            if (IsOpen(i, '[') && !t[i].SpaceBefore)
            {
                i = t[i].Match + 1;
                continue;
            }

            if (InfixAt(i, r, proposition: false, out int width) is not { } op || Level(op) < minLevel)
            {
                break;
            }

            i = SkipExpression(i + width, r, Level(op) + 1);
        }

        return i;
    }

    /// <summary>Where the primary starting at <paramref name="i"/> ends: a bracket, a call, a word or a keyword form.</summary>
    private int SkipPrimary(int i, TokenRange r)
    {
        if (i >= r.Hi)
        {
            return i;
        }

        if (t[i].Kind == TokenKind.Open)
        {
            return t[i].Match + 1;
        }

        if (IsKeyword(i, r, Combine))
        {
            return r.Hi;
        }

        if (IsKeyword(i, r, "if"))
        {
            return ImplicationEnd(i, r);
        }

        if (TryName(i, r, '(', allowSpace: true, out _, out int open) || TryName(i, r, '{', allowSpace: false, out _, out open))
        {
            return t[open].Match + 1;
        }

        return i + 1;
    }

    private LogicaParseException Unexpected(int i) =>
        Error($"Unexpected '{TokenText(i)}' here: the expression before it is complete.", TokenAt(i));
}
