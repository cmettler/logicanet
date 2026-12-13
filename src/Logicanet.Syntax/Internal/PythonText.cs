using System.Globalization;
using System.Text;

namespace Logicanet.Syntax.Internal;

/// <summary>
/// The parts of CPython 3.12's string semantics the reference parser depends on, so that the port accepts and
/// rejects the same text: <c>str.isspace</c>, <c>str.isalnum</c>, <c>str.islower</c>, <c>float(s)</c> and the
/// escapes of <c>ast.literal_eval</c> on a single-quoted string.
/// </summary>
/// <remarks>
/// Known gaps, all outside the corpus: <c>\N{name}</c> escapes (no Unicode name table in .NET) are rejected;
/// <c>islower</c> ignores the Other_Lowercase property; case mappings are .NET's simple ones, where Python's
/// <c>upper()</c>/<c>capitalize()</c> use full and title-case mappings (ß, ligatures, digraphs).
/// </remarks>
internal static class PythonText
{
    // Every ASCII character that can occur in a string float() accepts: digits, signs, point, underscore, exponent,
    // the whitespace it strips, and the letters of inf, infinity and nan.
    private static readonly System.Buffers.SearchValues<char> FloatAscii =
        System.Buffers.SearchValues.Create("0123456789+-._eE \t\n\v\f\riInNfFtTyYaA");

    private static readonly System.Buffers.SearchValues<char> HexDigits =
        System.Buffers.SearchValues.Create("0123456789abcdefABCDEF");

    /// <summary><c>str.isspace</c> for one UTF-16 unit; whitespace is never outside the BMP.</summary>
    public static bool IsSpace(char c) => char.IsWhiteSpace(c) || c is >= '\u001c' and <= '\u001f';

    /// <summary><c>str.isalnum</c> for one code point: a letter (Lu, Ll, Lt, Lm, Lo) or a number (Nd, Nl, No).</summary>
    public static bool IsAlnum(Rune rune) => Rune.IsLetter(rune) || Rune.IsNumber(rune);

    /// <summary><c>s.isalnum()</c>: non-empty and every code point alphanumeric.</summary>
    public static bool IsAlnum(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty)
        {
            return false;
        }

        while (!text.IsEmpty)
        {
            Rune.DecodeFromUtf16(text, out Rune rune, out int consumed);
            if (!IsAlnum(rune))
            {
                return false;
            }

            text = text[consumed..];
        }

        return true;
    }

    /// <summary><c>s[i - 1].isalnum()</c>: the code point that ends just before UTF-16 offset <paramref name="index"/>.</summary>
    public static bool IsAlnumBefore(ReadOnlySpan<char> text, int index)
    {
        Rune.DecodeLastFromUtf16(text[..index], out Rune rune, out _);
        return IsAlnum(rune);
    }

    /// <summary><c>s[i].isalnum()</c>: the code point that starts at UTF-16 offset <paramref name="index"/>.</summary>
    public static bool IsAlnumAt(ReadOnlySpan<char> text, int index)
    {
        Rune.DecodeFromUtf16(text[index..], out Rune rune, out _);
        return IsAlnum(rune);
    }

    /// <summary><c>s[0].islower()</c> for the first code point of <paramref name="text"/>.</summary>
    public static bool IsLowerFirst(ReadOnlySpan<char> text)
    {
        Rune.DecodeFromUtf16(text, out Rune rune, out _);
        return Rune.IsLower(rune);
    }

    /// <summary><c>c.upper() == c</c> for the first code point of <paramref name="text"/>.</summary>
    public static bool IsUpperInvariantFirst(ReadOnlySpan<char> text)
    {
        Rune.DecodeFromUtf16(text, out Rune rune, out _);
        return Rune.ToUpperInvariant(rune) == rune;
    }

    /// <summary><c>str.capitalize()</c>: first code point upper case, the rest lower case.</summary>
    public static string Capitalize(string text)
    {
        if (text.Length == 0)
        {
            return text;
        }

        Rune.DecodeFromUtf16(text, out Rune first, out int consumed);
        return Rune.ToUpperInvariant(first).ToString() + text[consumed..].ToLowerInvariant();
    }

    /// <summary>
    /// True when CPython's <c>float(s)</c> accepts <paramref name="text"/>: optional whitespace, sign, digits with
    /// single underscores between them, fraction, exponent; or <c>inf</c>, <c>infinity</c>, <c>nan</c> in any case.
    /// Any Unicode decimal digit counts as a digit.
    /// </summary>
    public static bool IsFloat(ReadOnlySpan<char> text)
    {
        // Quick rejection, sound because it only rejects: after leading whitespace and one sign, a float starts with
        // a digit, '.', or the 'i' or 'n' of inf and nan. Most expressions start with a letter.
        int start = 0;
        while (start < text.Length && IsSpace(text[start]))
        {
            start++;
        }

        if (start < text.Length && text[start] is '+' or '-')
        {
            start++;
        }

        if (start < text.Length && !(char.IsDigit(text[start]) || text[start] is '.' or 'i' or 'I' or 'n' or 'N' || char.IsSurrogate(text[start])))
        {
            return false;
        }

        // _PyUnicode_TransformDecimalAndSpaceToASCII: ASCII below DEL is kept, Unicode whitespace becomes ' ',
        // a decimal digit becomes its ASCII digit, anything else makes the conversion fail.
        const int StackLimit = 128;
        byte[]? rented = null;
        Span<byte> ascii = text.Length <= StackLimit
            ? stackalloc byte[StackLimit]
            : (rented = System.Buffers.ArrayPool<byte>.Shared.Rent(text.Length));
        try
        {
            int length = 0;
            bool hasUnderscore = false;
            while (!text.IsEmpty)
            {
                Rune.DecodeFromUtf16(text, out Rune rune, out int consumed);
                text = text[consumed..];
                if (rune.Value < 127)
                {
                    if (!FloatAscii.Contains((char)rune.Value))
                    {
                        // No float contains this character anywhere.
                        return false;
                    }

                    ascii[length++] = (byte)rune.Value;
                    hasUnderscore |= rune.Value == '_';
                }
                else if (rune.IsBmp && IsSpace((char)rune.Value))
                {
                    ascii[length++] = (byte)' ';
                }
                else if (Rune.GetUnicodeCategory(rune) == UnicodeCategory.DecimalDigitNumber)
                {
                    ascii[length++] = (byte)('0' + (int)Rune.GetNumericValue(rune));
                }
                else
                {
                    return false;
                }
            }

            Span<byte> s = ascii[..length];
            if (hasUnderscore && !RemoveUnderscores(ref s))
            {
                return false;
            }

            return IsAsciiFloat(s);
        }
        finally
        {
            if (rented is not null)
            {
                System.Buffers.ArrayPool<byte>.Shared.Return(rented);
            }
        }
    }

    // _Py_string_to_number_with_underscores: an underscore must follow a digit and precede a digit.
    private static bool RemoveUnderscores(ref Span<byte> s)
    {
        int write = 0;
        byte previous = 0;
        foreach (byte b in s)
        {
            if (b == '_')
            {
                if (previous is < (byte)'0' or > (byte)'9')
                {
                    return false;
                }
            }
            else
            {
                if (previous == '_' && b is < (byte)'0' or > (byte)'9')
                {
                    return false;
                }

                s[write++] = b;
            }

            previous = b;
        }

        if (previous == '_')
        {
            return false;
        }

        s = s[..write];
        return true;
    }

    // float_from_string_inner + _PyOS_ascii_strtod + _Py_parse_inf_or_nan.
    private static bool IsAsciiFloat(ReadOnlySpan<byte> s)
    {
        int start = 0;
        int end = s.Length;
        while (start < end && IsAsciiSpace(s[start]))
        {
            start++;
        }

        while (start < end - 1 && IsAsciiSpace(s[end - 1]))
        {
            end--;
        }

        s = s[start..end];
        int i = 0;
        if (i < s.Length && s[i] is (byte)'+' or (byte)'-')
        {
            i++;
        }

        int digits = 0;
        while (i < s.Length && IsDigit(s[i]))
        {
            i++;
            digits++;
        }

        if (i < s.Length && s[i] == '.')
        {
            i++;
            while (i < s.Length && IsDigit(s[i]))
            {
                i++;
                digits++;
            }
        }

        if (digits == 0)
        {
            return IsInfOrNan(s);
        }

        if (i < s.Length && s[i] is (byte)'e' or (byte)'E')
        {
            int j = i + 1;
            if (j < s.Length && s[j] is (byte)'+' or (byte)'-')
            {
                j++;
            }

            int exponentDigits = 0;
            while (j < s.Length && IsDigit(s[j]))
            {
                j++;
                exponentDigits++;
            }

            if (exponentDigits > 0)
            {
                i = j;
            }
        }

        return i == s.Length;
    }

    private static bool IsInfOrNan(ReadOnlySpan<byte> s)
    {
        if (!s.IsEmpty && s[0] is (byte)'+' or (byte)'-')
        {
            s = s[1..];
        }

        return Ascii.EqualsIgnoreCase(s, "inf"u8)
            || Ascii.EqualsIgnoreCase(s, "infinity"u8)
            || Ascii.EqualsIgnoreCase(s, "nan"u8);
    }

    private static bool IsAsciiSpace(byte b) => b is (byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'\v' or (byte)'\f' or (byte)'\r';

    private static bool IsDigit(byte b) => b is >= (byte)'0' and <= (byte)'9';

    /// <summary>
    /// The value of a single-quoted Python string literal, as <c>ast.literal_eval</c> computes it, or null with an
    /// error text where Python raises <c>SyntaxError</c>. <paramref name="literal"/> includes the quotes.
    /// </summary>
    public static string? EvalSingleQuoted(ReadOnlySpan<char> literal, out string? error)
    {
        error = null;
        ReadOnlySpan<char> meat = literal[1..^1];
        var builder = new StringBuilder(meat.Length);
        for (int i = 0; i < meat.Length; i++)
        {
            char c = meat[i];
            if (c is '\n' or '\r')
            {
                error = "unterminated string literal";
                return null;
            }

            if (c == '\0')
            {
                error = "source code string cannot contain null bytes";
                return null;
            }

            if (c != '\\')
            {
                builder.Append(c);
                continue;
            }

            if (i + 1 >= meat.Length)
            {
                // The closing quote is escaped.
                error = "unterminated string literal";
                return null;
            }

            char e = meat[++i];
            switch (e)
            {
                case '\n':
                    break;
                case '\\':
                case '\'':
                case '"':
                    builder.Append(e);
                    break;
                case 'a':
                    builder.Append('\a');
                    break;
                case 'b':
                    builder.Append('\b');
                    break;
                case 'f':
                    builder.Append('\f');
                    break;
                case 'n':
                    builder.Append('\n');
                    break;
                case 'r':
                    builder.Append('\r');
                    break;
                case 't':
                    builder.Append('\t');
                    break;
                case 'v':
                    builder.Append('\v');
                    break;
                case >= '0' and <= '7':
                {
                    int value = e - '0';
                    for (int k = 0; k < 2 && i + 1 < meat.Length && meat[i + 1] is >= '0' and <= '7'; k++)
                    {
                        value = (value * 8) + (meat[++i] - '0');
                    }

                    builder.Append((char)value);
                    break;
                }

                case 'x':
                case 'u':
                case 'U':
                {
                    int width = e switch { 'x' => 2, 'u' => 4, _ => 8 };
                    ReadOnlySpan<char> hex = meat.Slice(i + 1, Math.Min(width, meat.Length - i - 1));
                    if (hex.Length < width || hex.ContainsAnyExcept(HexDigits))
                    {
                        error = $"truncated \\{e}{new string('X', width)} escape";
                        return null;
                    }

                    uint value = uint.Parse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);

                    if (value > 0x10FFFF)
                    {
                        error = "illegal Unicode character";
                        return null;
                    }

                    if (value <= 0xFFFF)
                    {
                        builder.Append((char)value);
                    }
                    else
                    {
                        builder.Append(char.ConvertFromUtf32((int)value));
                    }

                    i += width;
                    break;
                }

                case 'N':
                    error = "\\N{...} escapes are not supported by Logicanet";
                    return null;
                default:
                    // Unknown escape: Python keeps the backslash (with a SyntaxWarning).
                    builder.Append('\\').Append(e);
                    break;
            }
        }

        return builder.ToString();
    }

    /// <summary>Python's <c>repr()</c> of a string, for messages that embed one.</summary>
    public static string Repr(string text)
    {
        char quote = text.Contains('\'') && !text.Contains('"') ? '"' : '\'';
        var builder = new StringBuilder(text.Length + 2).Append(quote);
        foreach (char c in text)
        {
            switch (c)
            {
                case '\\':
                    builder.Append(@"\\");
                    break;
                case '\n':
                    builder.Append(@"\n");
                    break;
                case '\r':
                    builder.Append(@"\r");
                    break;
                case '\t':
                    builder.Append(@"\t");
                    break;
                default:
                    if (c == quote)
                    {
                        builder.Append('\\').Append(c);
                    }
                    else if (c < ' ' || c == '\u007f')
                    {
                        builder.Append(CultureInfo.InvariantCulture, $"\\x{(int)c:x2}");
                    }
                    else
                    {
                        builder.Append(c);
                    }

                    break;
            }
        }

        return builder.Append(quote).ToString();
    }
}
