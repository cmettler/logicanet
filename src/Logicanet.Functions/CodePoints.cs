namespace Logicanet.Functions;

/// <summary>
/// Strings compared by code point, as the reference's extensions compare them: Python compares code points, and the
/// C++ they are compiled to compares UTF-8 bytes, which is the same order. C#'s ordinal comparison of UTF-16 code
/// units differs where a character above U+FFFF meets one of U+E000–U+FFFF.
/// </summary>
public sealed class CodePoints : IComparer<string>
{
    private CodePoints()
    {
    }

    /// <summary>The comparer.</summary>
    public static CodePoints Order { get; } = new CodePoints();

    /// <inheritdoc/>
    public int Compare(string? x, string? y)
    {
        if (x is null || y is null)
        {
            return x is null ? (y is null ? 0 : -1) : 1;
        }

        int n = Math.Min(x.Length, y.Length);
        for (int i = 0; i < n; i++)
        {
            if (x[i] != y[i])
            {
                return Fix(x[i]).CompareTo(Fix(y[i]));
            }
        }

        return x.Length.CompareTo(y.Length);
    }

    // A code unit lifted so that UTF-16 order is code point order: surrogates (U+D800–U+DFFF, the halves of a character
    // above U+FFFF) after U+E000–U+FFFF.
    private static int Fix(char c) => c >= 0xE000 ? c - 0x800 : c >= 0xD800 ? c + 0x2000 : c;
}
