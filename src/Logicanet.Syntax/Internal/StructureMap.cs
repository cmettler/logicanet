using System.Buffers;

namespace Logicanet.Syntax.Internal;

/// <summary>
/// The bracket and string structure of one heritage text, computed by a single <see cref="Traversal"/>, so that
/// the splitting functions can answer for any sub-span without re-traversing it.
/// </summary>
/// <remarks>
/// <para><b>Why this is exact.</b> The traversal's next state depends only on the innermost open thing and the
/// next characters. Take a sub-span [a, b) whose start is at code level: the state before a is empty or has a
/// bracket on top, and both behave alike (an opening bracket, quote or backtick is pushed, nothing else
/// changes). Then traversing the sub-span from an empty state gives, at every index, the whole traversal's state
/// minus the prefix open before a — until a closing character would pop into that prefix, where the sub-span's
/// traversal reports <c>Unmatched</c>. The only other differences come from the lookahead of <c>"""</c>, which the
/// sub-span cuts at b; a span that starts or ends inside a <c>"""</c> is not used. Comments, a newline inside
/// <c>"..."</c>, unmatched brackets and escaped brackets inside <c>'...'</c> (which the reference tracks as
/// brackets) never occur in parsed statements, which are comment-free by then; a text with any of them gets no
/// map, and everything about it is answered by <see cref="Splitting"/>.</para>
/// <para><b>Where the bytes live.</b> 5 bytes per character, in pooled arrays: <c>resume</c> (4) says, for every
/// position where something opens, where the traversal is back at the same depth (past the closing token);
/// <c>flags</c> (1) marks positions after which the state is at code level, and the characters of <c>"""</c>
/// tokens. Built in one pass; <see cref="Release"/> returns the arrays.</para>
/// <para><b>What a query costs.</b> Walking a span at depth 0 jumps over every bracketed group, string and backtick
/// name in O(1) via <c>resume</c>, and searches the runs between them with vectorised <c>IndexOf</c>. So a query
/// costs O(groups at depth 0 + characters at depth 0 / vector width) instead of a state-machine step per
/// character of the span.</para>
/// </remarks>
internal sealed class StructureMap
{
    public const int NotFound = -1;
    public const int Irregular = -2;

    private const byte CodeLevel = 1;
    private const byte TokenInterior = 2;
    private const byte TripleOpen = 4;

    private static readonly SearchValues<char> Structural = SearchValues.Create("()[]{}\"'`");

    private readonly string text;
    private int[] resume;
    private byte[] flags;

    private StructureMap(string text, int[] resume, byte[] flags)
    {
        this.text = text;
        this.resume = resume;
        this.flags = flags;
    }

    /// <summary>The map of <paramref name="text"/>, or null if the text has comments, a newline inside
    /// <c>"..."</c>, an unmatched bracket, or an escaped bracket inside <c>'...'</c>.</summary>
    public static StructureMap? TryBuild(string text)
    {
        int n = text.Length;
        int[] resume = ArrayPool<int>.Shared.Rent(Math.Max(n, 1));
        byte[] flags = ArrayPool<byte>.Shared.Rent(Math.Max(n, 1));
        int[] openIndex = ArrayPool<int>.Shared.Rent(n + 1);
        char[] openState = ArrayPool<char>.Shared.Rent(n + 1);
        bool built = false;
        try
        {
            Array.Clear(flags, 0, n);
            built = Build(text, resume, flags, openIndex, openState);
            return built ? new StructureMap(text, resume, flags) : null;
        }
        finally
        {
            ArrayPool<int>.Shared.Return(openIndex);
            ArrayPool<char>.Shared.Return(openState);
            if (!built)
            {
                ArrayPool<int>.Shared.Return(resume);
                ArrayPool<byte>.Shared.Return(flags);
            }
        }
    }

    private static bool Build(string text, int[] resume, byte[] flags, int[] openIndex, char[] openState)
    {
        Span<char> buffer = stackalloc char[Traversal.InlineDepth];
        using var traverse = new Traversal(text, buffer);
        int expected = 0;
        int previousDepth = 0;
        char previousTop = '\0';
        while (traverse.MoveNext())
        {
            int i = traverse.Index;

            // Every character must be reported exactly once and OK: no comments, no unmatched bracket, no newline
            // inside "...".
            if (traverse.Status != TraversalStatus.Ok || i != expected)
            {
                return false;
            }

            // An escaped bracket inside '...' is tracked as a bracket and can change the depth twice in one step.
            if (previousTop == '\\' && text[i] is '(' or ')' or '{' or '}' or '[' or ']')
            {
                return false;
            }

            expected = i + 1;
            int depth = traverse.Depth;
            char top = traverse.Top;
            if (depth == previousDepth + 1)
            {
                openIndex[previousDepth] = i;
                openState[previousDepth] = top;
                resume[i] = int.MaxValue;
                if (top == '3')
                {
                    // The three quotes are reported at i, i + 1, i + 2 with the same state.
                    flags[i] |= TripleOpen;
                    flags[i + 1] |= TokenInterior;
                    flags[i + 2] |= TokenInterior;
                }
            }
            else if (depth == previousDepth - 1)
            {
                int open = openIndex[depth];
                if (openState[depth] == '3')
                {
                    resume[open] = i + 3;
                    flags[i + 1] |= TokenInterior;
                    flags[i + 2] |= TokenInterior;
                }
                else
                {
                    resume[open] = i + 1;
                }
            }
            else if (depth != previousDepth)
            {
                return false;
            }

            if (top is '\0' or '(' or '{' or '[')
            {
                flags[i] |= CodeLevel;
            }

            previousDepth = depth;
            previousTop = top;
        }

        return expected == text.Length;
    }

    /// <summary>The heritage text this map describes.</summary>
    public string Text => text;

    /// <summary>Returns the arrays to the pool; the map must not be used afterwards.</summary>
    public void Release()
    {
        ArrayPool<int>.Shared.Return(resume);
        ArrayPool<byte>.Shared.Return(flags);
        resume = [];
        flags = [];
    }

    /// <summary>
    /// True when the span [<paramref name="a"/>, <paramref name="b"/>) traverses like the whole text: it starts
    /// at code level, and neither end cuts a <c>"""</c> token.
    /// </summary>
    public bool IsRegular(int a, int b) =>
        (a == 0 || (flags[a - 1] & CodeLevel) != 0)
        && (a == text.Length || (flags[a] & TokenInterior) == 0)
        && (b == text.Length || (flags[b] & TokenInterior) == 0);

    /// <summary><see cref="Splitting.IsWhole"/> for a regular span.</summary>
    public bool IsWhole(int a, int b)
    {
        int i = a;
        while (true)
        {
            int j = NextStructural(i, b);
            if (j < 0)
            {
                return true;
            }

            if (IsCloser(text[j]))
            {
                // Pops into what was open before the span: the span's own traversal reports Unmatched.
                return false;
            }

            int r = resume[j];
            if (r > b)
            {
                return false;
            }

            i = r;
        }
    }

    /// <summary><see cref="Splitting.SplitRawCore"/> for a regular span, or <see cref="Irregular"/> if the span pops
    /// below its start (the traversal would raise; the caller falls back to it).</summary>
    public int SplitRaw(SourceSpan s, string separator, List<SourceSpan>? parts, out int lastMatch)
    {
        ReadOnlySpan<char> all = text;
        int a = s.Start;
        int b = s.End;
        int l = separator.Length;
        bool alphanumeric = PythonText.IsAlnum(separator);
        int partStart = a;
        int count = 0;
        int last = -1;
        int i = a;
        while (true)
        {
            // [i, runEnd) is at depth 0: no state changes, so a separator may start at any of its positions (and,
            // having no structural character, cannot reach past it).
            int j = NextStructural(i, b);
            int runEnd = j < 0 ? b : j;
            int k = i;
            while (runEnd - k >= l)
            {
                int m = l == 1 ? all[k..runEnd].IndexOf(separator[0]) : all[k..runEnd].IndexOf(separator);
                if (m < 0)
                {
                    break;
                }

                int idx = k + m;
                if (IsSeparatorAt(all, a, b, idx, l, alphanumeric))
                {
                    parts?.Add(s[(partStart - a)..(idx - a)]);
                    partStart = idx + l;
                    last = idx;
                    count++;
                    k = idx + l;
                }
                else
                {
                    k = idx + 1;
                }
            }

            if (j < 0)
            {
                break;
            }

            if (IsCloser(all[j]))
            {
                lastMatch = -1;
                return Irregular;
            }

            // Jump over the group; the closing character (and the rest of a closing """) cannot start a separator.
            int r = resume[j];
            if (r >= b)
            {
                break;
            }

            i = r;
        }

        parts?.Add(s[(partStart - a)..]);
        lastMatch = last < 0 ? -1 : last - a;
        return count;
    }

    // The reference's conditions: not next to '|', and an alphanumeric separator not inside a word. The span's own
    // ends count as text boundaries.
    private static bool IsSeparatorAt(ReadOnlySpan<char> all, int a, int b, int idx, int l, bool alphanumeric)
    {
        if ((idx + l != b && all[idx + l] == '|') || (idx != a && all[idx - 1] == '|'))
        {
            return false;
        }

        if (alphanumeric)
        {
            ReadOnlySpan<char> span = all[a..b];
            if ((idx > a && PythonText.IsAlnumBefore(span, idx - a))
                || (idx + l < b && PythonText.IsAlnumAt(span, idx + l - a)))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary><see cref="Splitting.CallOpenIndex"/> for a regular span: an absolute index, <see cref="NotFound"/>,
    /// or <see cref="Irregular"/>.</summary>
    public int CallOpenIndex(int a, int b, char opening)
    {
        int i = a;
        while (true)
        {
            int j = NextStructural(i, b);
            if (j < 0)
            {
                return NotFound;
            }

            char c = text[j];
            if (IsCloser(c))
            {
                return Irregular;
            }

            char pushed = (flags[j] & TripleOpen) != 0 ? '3' : c;
            if (pushed == opening)
            {
                return j;
            }

            int r = resume[j];
            switch (pushed)
            {
                case '`':
                    // Inside backticks nothing else opens; the scan goes on after them.
                    if (r > b)
                    {
                        return NotFound;
                    }

                    i = r;
                    break;
                case '{':
                    // A brace alone is allowed, anything opened inside it ends the scan.
                    if (r > b || NextStructural(j + 1, b) != r - 1)
                    {
                        return NotFound;
                    }

                    i = r;
                    break;
                default:
                    return NotFound;
            }
        }
    }

    /// <summary><see cref="Splitting.HeadCallEnd"/> for a regular span: an absolute index, <see cref="NotFound"/>
    /// (no call), or <see cref="Irregular"/>.</summary>
    public int HeadCallEnd(int a, int b)
    {
        int i = a;
        while (true)
        {
            int j = NextStructural(i, b);
            if (j < 0)
            {
                return NotFound;
            }

            if (IsCloser(text[j]))
            {
                return Irregular;
            }

            int r = resume[j];
            if (text[j] == '(')
            {
                return r > b ? NotFound : r - 1;
            }

            if (r > b)
            {
                return NotFound;
            }

            i = r;
        }
    }

    private int NextStructural(int from, int to)
    {
        int k = text.AsSpan(from, to - from).IndexOfAny(Structural);
        return k < 0 ? -1 : from + k;
    }

    private static bool IsCloser(char c) => c is ')' or '}' or ']';

    /// <summary>True if <paramref name="separator"/> can be searched for in the runs between groups.</summary>
    public static bool CanSearch(string separator) => separator.Length > 0 && !separator.AsSpan().ContainsAny(Structural);
}
