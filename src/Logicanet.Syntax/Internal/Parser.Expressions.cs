// Copyright 2020 Google LLC
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//      http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.
//
// Ported to C# for Logicanet from parser_py/parse.py (ParseRecord .. ParseArraySub); changed from the original.

using System.Collections.Immutable;

namespace Logicanet.Syntax.Internal;

/// <summary>
/// The reference's parsing functions: a cascade of "try this shape, else the next" over text slices. Method names
/// and the order of attempts are the reference's; the order is the language definition.
/// </summary>
/// <param name="funMode">The reference's <c>TOO_MUCH == 'fun'</c>: extra infix operators, enabled by an incantation
/// in the main file. Per parse here, where the reference keeps it for the rest of the process.</param>
/// <param name="minimumMappedLength">See <see cref="Splitter"/>; tests vary it to compare the two paths.</param>
internal sealed partial class Parser(bool funMode, int minimumMappedLength = Splitter.DefaultMinimumMappedLength) : IStatementParser
{
    internal static readonly string[] Operators =
    [
        "||", "&&", "->", "==", "<=", ">=", "<", ">", "!=", "=", "~",
        " in ", " is not ", " is ", "++?", "++", "+", "-", "*", "/", "%", "^", "!",
    ];

    internal static readonly string[] FunOperators =
    [
        "---", "-+-", "-*-", "-/-", "-%-", "-^-", "◇", "○", "♡", "⊕", "⊗",
        .. Operators,
    ];

    private static readonly string[] PropositionOperators = ["&&", "||"];

    private readonly Splitter splitter = new Splitter(minimumMappedLength);

    public bool FunMode { get; } = funMode;

    /// <summary>Releases what the parse of the last statement cached.</summary>
    public void EndStatement() => splitter.Clear();

    private SourceSpan Strip(SourceSpan s) => splitter.Strip(s);

    private bool IsWhole(SourceSpan s) => splitter.IsWhole(s);

    private List<SourceSpan> Split(SourceSpan s, string separator) => splitter.Split(s, separator);

    private (SourceSpan First, SourceSpan Second) SplitInTwo(SourceSpan s, string separator) => splitter.SplitInTwo(s, separator);

    private bool SplitInOneOrTwo(SourceSpan s, string separator, out SourceSpan first, out SourceSpan second) =>
        splitter.SplitInOneOrTwo(s, separator, out first, out second);

    private List<SourceSpan> SplitOnWhitespace(SourceSpan s) => splitter.SplitOnWhitespace(s);

    // The reference's Split where only "exactly two parts" matters: no part list is built.
    private bool SplitInExactlyTwo(SourceSpan s, string separator, out SourceSpan first, out SourceSpan second)
    {
        if (splitter.SplitCount(s, separator, out int last) == 1)
        {
            (first, second) = splitter.Halves(s, last, separator);
            return true;
        }

        first = default;
        second = default;
        return false;
    }

    private Record? ParseRecord(SourceSpan s)
    {
        s = Strip(s);
        if (s.Length >= 2 && s[0] == '{' && s[^1] == '}' && IsWhole(s[1..^1]))
        {
            return ParseRecordInternals(s[1..^1], isRecordLiteral: true);
        }

        return null;
    }

    private Record ParseRecordInternals(SourceSpan s, bool isRecordLiteral = false, bool isAggregationAllowed = false)
    {
        s = Strip(s);
        if (splitter.SplitCount(s, ":-", out _) > 0)
        {
            throw new LogicaParseException(
                "Unexpected >>:-<< in record internals. If you apply a function to a >>combine<< statement, place "
                + "it in auxiliary variable first.",
                s);
        }

        if (s.IsEmpty || !IsWhole(s))
        {
            return Record.Empty;
        }

        List<SourceSpan> fieldValues = Split(s, ",");
        var result = ImmutableArray.CreateBuilder<FieldValue>(fieldValues.Count);
        bool hadRestOf = false;
        bool positionalOk = true;
        for (int idx = 0; idx < fieldValues.Count; idx++)
        {
            SourceSpan fieldValue = fieldValues[idx];
            if (hadRestOf)
            {
                throw new LogicaParseException("Field >>..<rest_of><< must go last.", fieldValue);
            }

            if (fieldValue.StartsWith(".."))
            {
                if (isRecordLiteral)
                {
                    throw new LogicaParseException(
                        "Field >>..<rest_of> in record literals<< is not currently suppported .", fieldValue);
                }

                Expression rest = ParseExpression(fieldValue[2..]);
                result.Add(new FieldValue(FieldKey.Rest, rest, null, ObservedFields(result)));
                hadRestOf = true;
                positionalOk = false;
                continue;
            }

            if (SplitInOneOrTwo(fieldValue, ":", out SourceSpan field, out SourceSpan value))
            {
                positionalOk = false;
                if (value.IsEmpty)
                {
                    value = field;
                    if (!field.IsEmpty && field[0] is >= 'A' and <= 'Z')
                    {
                        throw new LogicaParseException(
                            "Record fields may not start with capital letter, as it is reserved for predicate "
                            + "literals.\nBacktick the field name if you need it capitalized. E.g. \"Q(`A`: 1)\".",
                            field);
                    }

                    if (!field.IsEmpty && field[0] == '`')
                    {
                        throw new LogicaParseException(
                            "Backticks in variable names are disallowed. Please give an explicit variable for the "
                            + "value of the column.",
                            field);
                    }
                }

                result.Add(FieldValue.Of(FieldKey.Of(field.ToString()), ParseExpression(value)));
            }
            else if (SplitInOneOrTwo(fieldValue, "?", out field, out value))
            {
                if (!isAggregationAllowed)
                {
                    throw new LogicaParseException(
                        "Aggregation of fields is only allowed in the head of a rule.", fieldValue);
                }

                positionalOk = false;
                if (field.IsEmpty)
                {
                    throw new LogicaParseException("Aggregated fields have to be named.", fieldValue);
                }

                (SourceSpan op, SourceSpan expression) = SplitInTwo(value, "=");
                op = Strip(op);
                Expression argument = ParseExpression(expression);
                result.Add(FieldValue.Of(FieldKey.Of(field.ToString()), Aggregation.Create(op.ToString(), argument, value)));
            }
            else
            {
                if (!positionalOk)
                {
                    throw new LogicaParseException(
                        "Positional argument can not go after non-positional arguments.", fieldValue);
                }

                result.Add(FieldValue.Of(FieldKey.Of(idx), ParseExpression(fieldValue)));
            }
        }

        // Every field value adds exactly one field (or throws).
        return new Record(result.Count == result.Capacity ? result.MoveToImmutable() : result.ToImmutable());
    }

    // The reference's observed_fields, which only a '..rest' field reads: the fields so far, 'colN' for positional ones.
    internal static ImmutableArray<string> ObservedFields(ImmutableArray<FieldValue>.Builder fields)
    {
        var observed = ImmutableArray.CreateBuilder<string>(fields.Count);
        foreach (FieldValue field in fields)
        {
            observed.Add(field.Field.IsIndex ? $"col{field.Field.Index}" : field.Field.Name);
        }

        return observed.MoveToImmutable();
    }

    internal static string? ParseVariable(SourceSpan s)
    {
        if (!s.IsEmpty && s[0] is (>= 'a' and <= 'z') or '_' && IsVariableText(s.Text))
        {
            if (s.StartsWith("x_"))
            {
                throw new LogicaParseException(
                    "Variables starting with >>x_<< are reserved to be Logica compiler internal. Please use a "
                    + "different name.",
                    s);
            }

            return s.ToString();
        }

        return null;
    }

    private static bool IsVariableText(ReadOnlySpan<char> text)
    {
        foreach (char c in text)
        {
            if (c is not ((>= 'a' and <= 'z') or (>= '0' and <= '9') or '_'))
            {
                return false;
            }
        }

        return true;
    }

    internal static string? ParseNumber(SourceSpan s)
    {
        if (!s.IsEmpty && s[^1] == 'u')
        {
            s = s[..^1];
        }

        // Infinity is parsed as -1, for recursion depth.
        if (s.TextEquals("∞"))
        {
            return "-1";
        }

        return PythonText.IsFloat(s.Text) ? s.ToString() : null;
    }

    internal static string? ParseString(SourceSpan s)
    {
        if (s.Length >= 2 && s[0] == '"' && s[^1] == '"' && !s[1..^1].Text.Contains('"'))
        {
            return s[1..^1].ToString();
        }

        if (s.Length >= 2 && s[0] == '\'' && s[^1] == '\'')
        {
            ReadOnlySpan<char> meat = s[1..^1].Text;
            bool screen = false;
            bool unescapedQuote = false;
            foreach (char c in meat)
            {
                if (screen)
                {
                    screen = false;
                    continue;
                }

                if (c == '\'')
                {
                    unescapedQuote = true;
                    break;
                }

                if (c == '\\')
                {
                    screen = true;
                }
            }

            if (!unescapedQuote)
            {
                return PythonText.EvalSingleQuoted(s.Text, out string? error)
                    ?? throw LogicaParseException.Crash("SyntaxError", error!, s);
            }
        }

        if (s.Length >= 6 && s.StartsWith("\"\"\"") && s[^3..].TextEquals("\"\"\"") && s[3..^3].Text.IndexOf("\"\"\"") < 0)
        {
            return s[3..^3].ToString();
        }

        return null;
    }

    private Literal? ParseList(SourceSpan s)
    {
        if (s.Length >= 2 && s[0] == '[' && s[^1] == ']' && IsWhole(s[1..^1]))
        {
            SourceSpan inside = Strip(s[1..^1]);
            if (inside.IsEmpty)
            {
                return new ListLiteral(ImmutableArray<Expression>.Empty);
            }

            List<SourceSpan> elements = Split(inside, ",");
            var parsed = ImmutableArray.CreateBuilder<Expression>(elements.Count);
            foreach (SourceSpan element in elements)
            {
                parsed.Add(ParseExpression(element));
            }

            return new ListLiteral(parsed.MoveToImmutable());
        }

        return null;
    }

    internal static string? ParsePredicateLiteral(SourceSpan s)
    {
        if (s.TextEquals("++?") || s.TextEquals("nil") || (!s.IsEmpty && IsPredicateText(s.Text) && s[0] is >= 'A' and <= 'Z'))
        {
            return s.ToString();
        }

        return null;
    }

    private static bool IsPredicateText(ReadOnlySpan<char> text)
    {
        foreach (char c in text)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c != '_')
            {
                return false;
            }
        }

        return true;
    }

    private Literal? ParseLiteral(SourceSpan s)
    {
        if (ParseNumber(s) is { } number)
        {
            return new NumberLiteral(number);
        }

        if (ParseString(s) is { } text)
        {
            return new StringLiteral(text);
        }

        if (ParseList(s) is { } list)
        {
            return list;
        }

        if (s.TextEquals("true") || s.TextEquals("false"))
        {
            return new BoolLiteral(s.TextEquals("true"));
        }

        if (s.TextEquals("null"))
        {
            return NullLiteral.Instance;
        }

        if (ParsePredicateLiteral(s) is { } predicate)
        {
            return new PredicateLiteral(predicate);
        }

        return null;
    }

    /// <summary>
    /// The first operator of the list found at depth 0 wins, split at its last occurrence: earlier in the list
    /// binds looser, every operator is left-associative and has its own level (<c>a * b / c</c> is
    /// <c>a * (b / c)</c>).
    /// </summary>
    private Call? ParseInfix(SourceSpan s, string[]? operators = null, bool disallowNegation = false)
    {
        operators ??= FunMode ? FunOperators : Operators;
        foreach (string op in operators)
        {
            if (disallowNegation && op == "~")
            {
                continue;
            }

            if (splitter.SplitCount(s, op, out int last) > 0)
            {
                // Right is the rightmost operand and left is all the other operands: a / b / c -> (a / b) / c.
                SourceSpan left = s[..last];
                SourceSpan right = s[(last + op.Length)..];

                // Prefer special-casing to introducing unary `!~`.
                if (op == "~" && left.Length > 0 && left[^1] == '!')
                {
                    continue;
                }

                left = Strip(left);
                right = Strip(right);
                if (op is "-" or "!" && left.IsEmpty)
                {
                    return new Call(op, ParseRecordInternals(right));
                }

                if (op == "~" && left.IsEmpty)
                {
                    // Negation is special.
                    return null;
                }

                Expression leftExpression = ParseExpression(left);
                Expression rightExpression = ParseExpression(right);
                return new Call(
                    op.Trim(),
                    new Record([FieldValue.Of(FieldKey.Left, leftExpression), FieldValue.Of(FieldKey.Right, rightExpression)]));
            }
        }

        return null;
    }

    internal static Rule BuildTreeForCombine(Expression parsedExpression, string op, ConjunctionProposition? parsedBody, SourceSpan fullText)
    {
        Aggregation aggregation = Aggregation.Create(op, parsedExpression, fullText);
        var head = new Call("Combine", new Record([FieldValue.Of(FieldKey.LogicaValue, aggregation)]));
        return new Rule(head, parsedBody, fullText, RuleDenotations.Distinct);
    }

    private Rule? ParseCombine(SourceSpan s)
    {
        if (!s.StartsWith("combine "))
        {
            return null;
        }

        s = s["combine ".Length..];
        SourceSpan value = s;
        SourceSpan? body = null;
        if (SplitInOneOrTwo(s, ":-", out SourceSpan first, out SourceSpan second))
        {
            value = first;
            body = second;
        }

        (SourceSpan op, SourceSpan expression) = SplitInTwo(value, "=");
        op = Strip(op);
        Expression parsedExpression = ParseExpression(expression);
        ConjunctionProposition? parsedBody = body is { IsEmpty: false } b ? ParseConjunction(b, allowSingleton: true) : null;
        return BuildTreeForCombine(parsedExpression, op.ToString(), parsedBody, s);
    }

    /// <summary><c>x Op= expr</c> or <c>x Op= expr :- body</c>: the same as <c>x == (combine Op= expr :- body)</c>.</summary>
    private UnificationProposition? ParseConciseCombine(SourceSpan s)
    {
        if (!SplitInExactlyTwo(s, "=", out SourceSpan lhsAndOp, out SourceSpan combine))
        {
            return null;
        }

        List<SourceSpan> leftParts = SplitOnWhitespace(lhsAndOp);
        if (leftParts.Count <= 1)
        {
            return null;
        }

        SourceSpan lhs = s[..(leftParts[^2].End - s.Start)];
        SourceSpan op = leftParts[^1];

        // These operators arise from comparison expressions; if we get them here, bail out.
        if (op.TextEquals("!") || op.TextEquals("<") || op.TextEquals(">"))
        {
            return null;
        }

        // A lowercase operator most likely means a missing comma before an assignment.
        if (PythonText.IsLowerFirst(op.Text))
        {
            return null;
        }

        Expression leftExpression = ParseExpression(lhs);
        SourceSpan expression = combine;
        SourceSpan? body = null;
        if (SplitInOneOrTwo(combine, ":-", out SourceSpan first, out SourceSpan second))
        {
            expression = first;
            body = second;
        }

        Expression parsedExpression = ParseExpression(expression);
        ConjunctionProposition? parsedBody = body is { IsEmpty: false } b ? ParseConjunction(b, allowSingleton: true) : null;
        Rule rightExpression = BuildTreeForCombine(parsedExpression, op.ToString(), parsedBody, s);
        return new UnificationProposition(leftExpression, new CombineExpression(rightExpression, s));
    }

    private (ImmutableArray<IfThen> IfThens, Expression Otherwise)? ParseImplication(SourceSpan s)
    {
        if (!s.StartsWith("if ") && !s.StartsWith("if\n"))
        {
            return null;
        }

        SourceSpan inner = s[3..];
        List<SourceSpan> ifThens = Split(inner, "else if");
        (SourceSpan lastIfThen, SourceSpan lastElse) = SplitInTwo(ifThens[^1], "else");
        ifThens[^1] = lastIfThen;
        var result = ImmutableArray.CreateBuilder<IfThen>(ifThens.Count);
        foreach (SourceSpan conditionConsequence in ifThens)
        {
            (SourceSpan condition, SourceSpan consequence) = SplitInTwo(conditionConsequence, "then");
            Expression parsedCondition = ParseExpression(condition);
            result.Add(new IfThen(parsedCondition, ParseExpression(consequence)));
        }

        Expression otherwise = ParseExpression(lastElse);
        return (result.MoveToImmutable(), otherwise);
    }

    /// <summary><c>Sum{x :- T(x)}</c>.</summary>
    private Rule? ParseUltraConciseCombine(SourceSpan s)
    {
        if (ParseGenericCall(s, '{', '}') is not { } aggregationCall)
        {
            return null;
        }

        SourceSpan value = aggregationCall.Arguments;
        SourceSpan? body = null;
        if (SplitInOneOrTwo(aggregationCall.Arguments, ":-", out SourceSpan first, out SourceSpan second))
        {
            value = first;
            body = second;
        }

        Expression parsedExpression = ParseExpression(value);
        ConjunctionProposition? parsedBody = body is { IsEmpty: false } b ? ParseConjunction(b, allowSingleton: true) : null;
        return BuildTreeForCombine(parsedExpression, aggregationCall.Predicate.ToString(), parsedBody, s);
    }

    public Expression ParseExpression(SourceSpan s)
    {
        System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();
        if (ParseCombine(s) is { } combine)
        {
            return new CombineExpression(combine, s);
        }

        if (ParseImplication(s) is { } implication)
        {
            return new ImplicationExpression(implication.IfThens, implication.Otherwise, s);
        }

        if (ParseLiteral(s) is { } literal)
        {
            return new LiteralExpression(literal, s);
        }

        if (ParseVariable(s) is { } variable)
        {
            return new VariableExpression(FieldKey.Of(variable), s);
        }

        if (ParseRecord(s) is { } record)
        {
            return new RecordExpression(record, s);
        }

        if (ParsePropositionalImplication(s) is { } propositionalImplication)
        {
            return new CallExpression(propositionalImplication.Call, s);
        }

        if (ParseCall(s, isAggregationAllowed: false) is { } call)
        {
            return new CallExpression(call, s);
        }

        if (ParseUltraConciseCombine(s) is { } ultraConciseCombine)
        {
            return new CombineExpression(ultraConciseCombine, s);
        }

        if (ParseInfix(s, disallowNegation: true) is { } infix)
        {
            return new CallExpression(infix, s);
        }

        if (ParseSubscript(s) is { } subscript)
        {
            return new SubscriptExpression(subscript.Record, subscript.Symbol, s);
        }

        if (ParseNegation(s) is { } negation)
        {
            return new CallExpression(negation.Call, s);
        }

        if (ParseArraySub(s) is { } arraySub)
        {
            return new CallExpression(arraySub, s);
        }

        throw new LogicaParseException("Could not parse expression of a value.", s);
    }

    private InclusionProposition? ParseInclusion(SourceSpan s)
    {
        if (!SplitInExactlyTwo(s, " in ", out SourceSpan elementText, out SourceSpan listText))
        {
            return null;
        }

        // The reference builds {'list': ..., 'element': ...}: the list is parsed first.
        Expression list = ParseExpression(listText);
        Expression element = ParseExpression(elementText);
        return new InclusionProposition(element, list);
    }

    /// <summary>A predicate call <c>Name(...)</c>, array subscript <c>name[...]</c> or <c>Name{...}</c>.</summary>
    private (SourceSpan Predicate, SourceSpan Arguments)? ParseGenericCall(SourceSpan s, char opening, char closing)
    {
        s = Strip(s);
        if (s.IsEmpty)
        {
            return null;
        }

        SourceSpan predicate;
        int idx;
        // Special-casing the -> operator for definition.
        if (s.StartsWith("->"))
        {
            idx = 2;
            predicate = new SourceSpan("->");
        }
        else if ((idx = splitter.CallOpenIndex(s, opening)) >= 0 && IsCallName(s, idx))
        {
            predicate = s[..idx];
            if (predicate.StartsWith("-") && predicate.Text.ContainsAny(AsciiAlphanumericOrUnderscore))
            {
                // A minus may occur inside a name, but an alphanumeric name never starts with one: -A() is the
                // unary minus of A(), not a call of predicate '-A'. A symbolic operator name like -+-(left:, right:)
                // does start with a minus. ('->' is special-cased above.)
                return null;
            }
        }
        else
        {
            return null;
        }

        if (idx >= s.Length)
        {
            throw LogicaParseException.Crash("IndexError", "string index out of range", s);
        }

        if (s[idx] == opening && s[^1] == closing && IsWhole(s[(idx + 1)..^1]))
        {
            // Special-casing the `=` assignment and `~` type equality operators for definition.
            if (predicate.TextEquals("`=`"))
            {
                predicate = new SourceSpan("=");
            }
            else if (predicate.TextEquals("`~`"))
            {
                predicate = new SourceSpan("~");
            }

            return (predicate, s[(idx + 1)..^1]);
        }

        return null;
    }

    internal static readonly System.Buffers.SearchValues<char> AsciiAlphanumericOrUnderscore =
        System.Buffers.SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_");

    internal static readonly System.Buffers.SearchValues<char> NameChars =
        System.Buffers.SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789@_.${}+-`");

    internal static readonly System.Buffers.SearchValues<char> FunNameChars =
        System.Buffers.SearchValues.Create(
            "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789@_.${}+-`*^%/◇○♡⊕⊗");

    // The name is the text before the opening found by the scan: name characters only, or '!', '++?', or
    // anything in backticks.
    private bool IsCallName(SourceSpan s, int idx)
    {
        ReadOnlySpan<char> text = s[..idx].Text;
        return (idx > 0 && !text.ContainsAnyExcept(FunMode ? FunNameChars : NameChars))
            || text.SequenceEqual("!")
            || text.SequenceEqual("++?")
            || (idx >= 2 && s[0] == '`' && s[idx - 1] == '`');
    }

    private Call? ParseCall(SourceSpan s, bool isAggregationAllowed)
    {
        if (ParseGenericCall(s, '(', ')') is not { } generic)
        {
            return null;
        }

        Record arguments = ParseRecordInternals(generic.Arguments, isAggregationAllowed: isAggregationAllowed);
        return new Call(generic.Predicate.ToString(), arguments);
    }

    /// <summary>Array subscript <c>a[i, j]</c>, as nested calls <c>Element(Element(a, i), j)</c>.</summary>
    private Call? ParseArraySub(SourceSpan s)
    {
        if (ParseGenericCall(s, '[', ']') is not { } generic)
        {
            return null;
        }

        Record arguments = ParseRecordInternals(generic.Arguments, isAggregationAllowed: false);
        Expression array = ParseExpression(generic.Predicate);
        return NestedElement(s, array, arguments);
    }

    internal static Call? NestedElement(SourceSpan s, Expression array, Record arguments)
    {
        Call? result = null;
        ImmutableArray<FieldValue> fieldValues = arguments.FieldValues;
        for (int i = 0; i < fieldValues.Length; i++)
        {
            FieldValue fieldValue = fieldValues[i];
            if (fieldValue.Field != FieldKey.Of(i))
            {
                throw new LogicaParseException(
                    $"Array subscription must only have positional arguments. Non positional argument: >>{fieldValue.Field}<<",
                    s);
            }

            Expression firstArgument = result is null ? array : new CallExpression(result, null);
            result = new Call(
                "Element",
                new Record([FieldValue.Of(FieldKey.Of(0), firstArgument), fieldValue with { Field = FieldKey.Of(1) }]));
        }

        return result;
    }

    private (Expression Record, string Symbol)? ParseSubscript(SourceSpan s)
    {
        if (splitter.SplitCount(s, ".", out int last) == 0)
        {
            return null;
        }

        SourceSpan recordText = s[..last];
        Expression record = ParseExpression(Strip(recordText));
        SourceSpan symbol = s[(last + 1)..];
        foreach (char c in symbol.Text)
        {
            if (c is not ((>= 'a' and <= 'z') or (>= '0' and <= '9') or '_'))
            {
                throw new LogicaParseException("Subscript must be lowercase.", s);
            }
        }

        return (record, symbol.ToString());
    }
}
