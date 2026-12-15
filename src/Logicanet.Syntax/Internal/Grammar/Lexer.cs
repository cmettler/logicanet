namespace Logicanet.Syntax.Internal.Grammar;

/// <summary>What a token is.</summary>
internal enum TokenKind : byte
{
    /// <summary>Letters, digits and <c>_</c>: a name, a keyword or a number (<c>1.5e-3</c>, <c>.5</c>, <c>5u</c>).</summary>
    Word,

    /// <summary><c>"..."</c>, <c>'...'</c> or <c>"""..."""</c>, quotes included.</summary>
    String,

    /// <summary><c>`...`</c>, backticks included.</summary>
    Backtick,

    /// <summary><c>(</c>, <c>[</c> or <c>{</c>.</summary>
    Open,

    /// <summary><c>)</c>, <c>]</c> or <c>}</c>.</summary>
    Close,

    /// <summary>An operator or punctuation: <c>:-</c>, <c>==</c>, <c>,</c>, ...; any other character alone.</summary>
    Symbol,
}

/// <summary>A token of a statement.</summary>
/// <param name="Kind">What it is.</param>
/// <param name="Start">Offset of its first character in the statement.</param>
/// <param name="End">Offset just past its last character.</param>
/// <param name="Depth">How many brackets enclose it; a bracket has the depth of the text around it.</param>
/// <param name="Match">For a bracket, the index of the one that matches it; otherwise -1.</param>
/// <param name="SpaceBefore">True when whitespace (or the start of the statement) comes before it.</param>
internal readonly record struct Token(TokenKind Kind, int Start, int End, int Depth, int Match, bool SpaceBefore);

/// <summary>
/// Splits a statement (comments already removed) into tokens. The lexical rules are the reference's: strings as its
/// traversal sees them, a number wherever Python's <c>float()</c> could read one, and the operators of its lists.
/// </summary>
internal static class Lexer
{
    private static readonly string[] Symbols = ["-->", "++?", ":-", ":=", "->", "=>", "==", "<=", ">=", "!=", "||", "&&", "++"];

    private static readonly string[] FunSymbols = ["<=>", "---", "-+-", "-*-", "-/-", "-%-", "-^-"];

    /// <summary>The tokens of <paramref name="statement"/>.</summary>
    /// <exception cref="LogicaParseException">A string is not closed, or a bracket matches nothing.</exception>
    public static Token[] Lex(SourceSpan statement, bool funMode)
    {
        string text = statement.Heritage;
        int end = statement.End;
        var tokens = new List<Token>(Math.Max(8, statement.Length / 3));
        var open = new Stack<int>();
        int i = statement.Start;
        bool space = true;
        while (i < end)
        {
            char c = text[i];
            if (PythonText.IsSpace(c))
            {
                space = true;
                i++;
                continue;
            }

            int start = i;
            TokenKind kind;
            if (c is '(' or '[' or '{')
            {
                open.Push(tokens.Count);
                tokens.Add(new Token(TokenKind.Open, i, i + 1, open.Count - 1, -1, space));
                space = false;
                i++;
                continue;
            }

            if (c is ')' or ']' or '}')
            {
                char expected = c switch { ')' => '(', ']' => '[', _ => '{' };
                if (open.Count == 0 || text[tokens[open.Peek()].Start] != expected)
                {
                    throw new LogicaParseException(
                        open.Count == 0
                            ? $"No '{expected}' opens this '{c}'."
                            : $"This '{c}' does not close the '{text[tokens[open.Peek()].Start]}' before it.",
                        new SourceSpan(text, i, 1));
                }

                int opener = open.Pop();
                tokens[opener] = tokens[opener] with { Match = tokens.Count };
                tokens.Add(new Token(TokenKind.Close, i, i + 1, open.Count, opener, space));
                space = false;
                i++;
                continue;
            }

            if (c == '"' && At(text, i, end, "\"\"\""))
            {
                int close = text.IndexOf("\"\"\"", i + 3, end - i - 3, StringComparison.Ordinal);
                if (close < 0)
                {
                    throw new LogicaParseException("This string is never closed.", new SourceSpan(text, i, 3));
                }

                i = close + 3;
                kind = TokenKind.String;
            }
            else if (c == '"')
            {
                i++;
                while (i < end && text[i] != '"')
                {
                    if (text[i] == '\n')
                    {
                        throw new LogicaParseException(
                            "End of line in a string: a \"...\" string ends on its line.", new SourceSpan(text, start, i - start));
                    }

                    i++;
                }

                if (i == end)
                {
                    throw new LogicaParseException("This string is never closed.", new SourceSpan(text, start, 1));
                }

                i++;
                kind = TokenKind.String;
            }
            else if (c == '\'')
            {
                i++;
                while (i < end && text[i] != '\'')
                {
                    i += text[i] == '\\' ? 2 : 1;
                }

                if (i >= end)
                {
                    throw new LogicaParseException("This string is never closed.", new SourceSpan(text, start, 1));
                }

                i++;
                kind = TokenKind.String;
            }
            else if (c == '`')
            {
                int close = text.IndexOf('`', i + 1, end - i - 1);
                if (close < 0)
                {
                    throw new LogicaParseException("This backtick is never closed.", new SourceSpan(text, i, 1));
                }

                i = close + 1;
                kind = TokenKind.Backtick;
            }
            else if (IsDigit(c) || (c == '.' && i + 1 < end && IsDigit(text[i + 1]) && !EndsOperand(tokens, text, text[i - 1] == ' ')))
            {
                i = Number(text, i, end);
                kind = TokenKind.Word;
            }
            else if (IsWordChar(c))
            {
                while (i < end && IsWordChar(text[i]))
                {
                    i++;
                }

                kind = TokenKind.Word;
            }
            else
            {
                i += SymbolLength(text, i, end, funMode);
                kind = TokenKind.Symbol;
            }

            tokens.Add(new Token(kind, start, i, open.Count, -1, space));
            space = false;
        }

        if (open.Count > 0)
        {
            Token unclosed = tokens[open.Peek()];
            throw new LogicaParseException(
                $"This '{text[unclosed.Start]}' is never closed.", new SourceSpan(text, unclosed.Start, 1));
        }

        return [.. tokens];
    }

    /// <summary>True for <c>A-Z</c>, <c>a-z</c>, <c>0-9</c> and <c>_</c>.</summary>
    public static bool IsWordChar(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';

    private static bool IsDigit(char c) => c is >= '0' and <= '9';

    // A '.' before a digit starts a number unless it follows an operand: x.5 is a subscript, x in .5 a number.
    // After 'not' it depends on the space: 'x is not .5' is a number, 'x is not.5' the reference reads as
    // x is (not.5).
    private static bool EndsOperand(List<Token> tokens, string text, bool afterSpace)
    {
        if (tokens.Count == 0)
        {
            return false;
        }

        Token last = tokens[^1];
        return last.Kind switch
        {
            TokenKind.Close or TokenKind.Backtick or TokenKind.String => true,
            TokenKind.Word => text.AsSpan(last.Start, last.End - last.Start) switch
            {
                "in" or "is" or "if" or "then" or "else" or "combine" or "limit" or "order_by" => false,
                "not" => !afterSpace,
                _ => true,
            },
            _ => false,
        };
    }

    // Digits with '_', an optional fraction and exponent, then any word characters (5u, or a malformed 1abc that
    // the parser rejects).
    private static int Number(string text, int i, int end)
    {
        if (text[i] != '.')
        {
            i = Digits(text, i, end);
            if (i < end && text[i] == '.' && !(i + 1 < end && text[i + 1] == '.'))
            {
                int k = i + 1;
                if (k >= end || IsDigit(text[k]) || IsExponentAt(text, k, end) || !IsWordChar(text[k]))
                {
                    i = Digits(text, k, end);
                }
            }
        }
        else
        {
            i = Digits(text, i + 1, end);
        }

        if (IsExponentAt(text, i, end))
        {
            i++;
            if (text[i] is '+' or '-')
            {
                i++;
            }

            i = Digits(text, i, end);
        }

        while (i < end && IsWordChar(text[i]))
        {
            i++;
        }

        return i;
    }

    private static int Digits(string text, int i, int end)
    {
        while (i < end && (IsDigit(text[i]) || text[i] == '_'))
        {
            i++;
        }

        return i;
    }

    private static bool IsExponentAt(string text, int k, int end) =>
        k < end && text[k] is 'e' or 'E'
        && ((k + 1 < end && IsDigit(text[k + 1]))
            || (k + 2 < end && text[k + 1] is '+' or '-' && IsDigit(text[k + 2])));

    private static int SymbolLength(string text, int i, int end, bool funMode)
    {
        if (funMode)
        {
            foreach (string symbol in FunSymbols)
            {
                if (At(text, i, end, symbol))
                {
                    return symbol.Length;
                }
            }
        }

        foreach (string symbol in Symbols)
        {
            if (At(text, i, end, symbol))
            {
                return symbol.Length;
            }
        }

        return char.IsHighSurrogate(text[i]) && i + 1 < end && char.IsLowSurrogate(text[i + 1]) ? 2 : 1;
    }

    private static bool At(string text, int i, int end, string symbol) =>
        end - i >= symbol.Length && string.CompareOrdinal(text, i, symbol, 0, symbol.Length) == 0;
}
