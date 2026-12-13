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
// Ported to C# for Logicanet from parser_py/parse.py (RemoveComments, IsWhole, Strip, StripSpaces, SplitRaw,
// Split, SplitInTwo, SplitInOneOrTwo, SplitMany, SplitOnWhitespace, and the Traverse loops of ParseGenericCall and
// ParseHeadCall); changed from the original.

using System.Text;

namespace Logicanet.Syntax.Internal;

/// <summary>
/// Splitting text at bracket depth 0, the cornerstone of the reference parser, exactly as the reference does it:
/// every function re-traverses its argument from an empty state. This is the specification of
/// <see cref="Splitter"/>, which answers the same questions from a <see cref="StructureMap"/>, and its fallback
/// wherever the map does not apply.
/// </summary>
internal static class Splitting
{
    /// <summary>The text without comments. A <c>/* */</c> comment leaves nothing behind; a <c>#</c> comment leaves its newline.</summary>
    public static string RemoveComments(SourceSpan s)
    {
        var builder = new StringBuilder(s.Length);
        ReadOnlySpan<char> text = s.Text;
        Span<char> buffer = stackalloc char[Traversal.InlineDepth];
        using var traverse = new Traversal(text, buffer);
        while (traverse.MoveNext())
        {
            int idx = traverse.Index;
            if (traverse.Status == TraversalStatus.Unmatched)
            {
                throw new LogicaParseException("Parenthesis matches nothing.", s.Slice(idx, 1));
            }

            if (traverse.Status == TraversalStatus.EndOfLineInString)
            {
                throw new LogicaParseException("End of line in string.", s.Slice(idx, 0));
            }

            builder.Append(text[idx]);
        }

        return builder.ToString();
    }

    /// <summary>True if all brackets match and no string is left open.</summary>
    public static bool IsWhole(SourceSpan s)
    {
        Span<char> buffer = stackalloc char[Traversal.InlineDepth];
        using var traverse = new Traversal(s.Text, buffer);
        bool ok = true;
        bool topLevel = true;
        while (traverse.MoveNext())
        {
            ok = traverse.Status == TraversalStatus.Ok;
            topLevel = traverse.IsTopLevel;
        }

        return ok && topLevel;
    }

    /// <summary>Removes surrounding whitespace and redundant outer parentheses, repeatedly.</summary>
    public static SourceSpan Strip(SourceSpan s)
    {
        while (true)
        {
            s = StripSpaces(s);
            if (s.Length >= 2 && s[0] == '(' && s[^1] == ')' && IsWhole(s[1..^1]))
            {
                s = s[1..^1];
            }
            else
            {
                return s;
            }
        }
    }

    public static SourceSpan StripSpaces(SourceSpan s)
    {
        int left = 0;
        int right = s.Length - 1;
        while (left < s.Length && PythonText.IsSpace(s[left]))
        {
            left++;
        }

        while (right > left && PythonText.IsSpace(s[right]))
        {
            right--;
        }

        return s[left..Math.Max(left, right + 1)];
    }

    /// <summary><see cref="SplitRawCore"/>, collecting the parts.</summary>
    public static List<SourceSpan> SplitRaw(SourceSpan s, string separator)
    {
        var parts = new List<SourceSpan>();
        SplitRawCore(s, separator, parts, out _);
        return parts;
    }

    /// <summary>
    /// Splits <paramref name="s"/> on <paramref name="separator"/> at depth 0. A separator next to <c>|</c> does not
    /// split (the reference's hack for <c>||</c>, applied to every separator), and an alphanumeric separator does
    /// not split inside a word (<c>_</c> is not alphanumeric, so <c>Speed_limit</c> splits on <c>limit</c>).
    /// </summary>
    /// <param name="s">The text.</param>
    /// <param name="separator">The separator.</param>
    /// <param name="parts">Receives the parts, if not null.</param>
    /// <param name="lastMatch">The offset in <paramref name="s"/> of the last separator, or -1.</param>
    /// <returns>The number of separators split on: one less than the number of parts.</returns>
    public static int SplitRawCore(SourceSpan s, string separator, List<SourceSpan>? parts, out int lastMatch)
    {
        ReadOnlySpan<char> text = s.Text;
        int l = separator.Length;
        int partStart = 0;
        int count = 0;
        lastMatch = -1;
        bool separatorAlphanumeric = PythonText.IsAlnum(separator);
        Span<char> buffer = stackalloc char[Traversal.InlineDepth];
        using var traverse = new Traversal(text, buffer);
        while (traverse.MoveNext())
        {
            int idx = traverse.Index;
            if (traverse.Status != TraversalStatus.Ok)
            {
                throw new LogicaParseException("Parenthesis matches nothing.", s.Slice(idx, 1));
            }

            if (traverse.IsTopLevel
                && text[idx..].StartsWith(separator, StringComparison.Ordinal)
                && (text.Length == idx + l || text[idx + l] != '|')
                && (idx == 0 || text[idx - 1] != '|'))
            {
                if (separatorAlphanumeric
                    && ((idx > 0 && PythonText.IsAlnumBefore(text, idx))
                        || (idx + l < text.Length && PythonText.IsAlnumAt(text, idx + l))))
                {
                    continue;
                }

                parts?.Add(s[partStart..idx]);
                lastMatch = idx;
                count++;
                for (int i = 0; i < l - 1; i++)
                {
                    traverse.MoveNext();
                }

                partStart = traverse.Index + 1;
            }
        }

        parts?.Add(s[partStart..]);
        return count;
    }

    /// <summary><see cref="SplitRaw"/>, then <see cref="Strip"/> on every part.</summary>
    public static List<SourceSpan> Split(SourceSpan s, string separator)
    {
        List<SourceSpan> parts = SplitRaw(s, separator);
        for (int i = 0; i < parts.Count; i++)
        {
            parts[i] = Strip(parts[i]);
        }

        return parts;
    }

    public static (SourceSpan First, SourceSpan Second) SplitInTwo(SourceSpan s, string separator)
    {
        List<SourceSpan> parts = Split(s, separator);
        return parts.Count == 2 ? (parts[0], parts[1]) : throw NotInTwo(s, separator);
    }

    public static LogicaParseException NotInTwo(SourceSpan s, string separator) =>
        new LogicaParseException($"I expected string to be split by >>{separator}<< in two.", s);

    public static LogicaParseException NotInOneOrTwo(SourceSpan s, string separator) =>
        new LogicaParseException($"String should have been split by >>{separator}<< in 1 or 2 pieces.", s);

    /// <summary>
    /// The scan of the reference's <c>ParseGenericCall</c>: the offset of the first <paramref name="opening"/>
    /// reached at depth 0 while nothing but braces and backticks is open, or -1 if the scan gives up or ends.
    /// </summary>
    public static int CallOpenIndex(SourceSpan s, char opening)
    {
        Span<char> buffer = stackalloc char[Traversal.InlineDepth];
        using var traverse = new Traversal(s.Text, buffer);
        while (traverse.MoveNext())
        {
            int idx = traverse.Index;
            if (traverse.Status != TraversalStatus.Ok)
            {
                throw LogicaParseException.Crash("AssertionError", "Parenthesis matches nothing.", s.Slice(idx, 1));
            }

            if (traverse.StateIs(opening))
            {
                return idx;
            }

            if (!traverse.IsTopLevel && !traverse.StateIs('{') && traverse.Outermost != '`')
            {
                return -1;
            }
        }

        return -1;
    }

    /// <summary>
    /// The scan of the reference's <c>ParseHeadCall</c>: the offset of the character that closes the first
    /// <c>(</c> opened at depth 0.
    /// </summary>
    public static int HeadCallEnd(SourceSpan s)
    {
        Span<char> buffer = stackalloc char[Traversal.InlineDepth];
        using var traverse = new Traversal(s.Text, buffer);
        bool sawOpen = false;
        while (traverse.MoveNext())
        {
            int idx = traverse.Index;
            if (traverse.Status != TraversalStatus.Ok)
            {
                throw new LogicaParseException("Parenthesis matches nothing.", s.Slice(idx, 1));
            }

            if (traverse.StateIs('('))
            {
                sawOpen = true;
            }

            if (sawOpen && traverse.IsTopLevel)
            {
                return idx;
            }
        }

        throw NoHeadCall(s);
    }

    public static LogicaParseException NoHeadCall(SourceSpan s) => new LogicaParseException("Found no call in rule head.", s);

    /// <summary>Splits on whitespace (space, newline, tab, in that order) at depth 0; only non-empty parts.</summary>
    public static List<SourceSpan> SplitOnWhitespace(SourceSpan s, Func<SourceSpan, string, List<SourceSpan>> split)
    {
        List<SourceSpan> parts = [s];
        foreach (string separator in (ReadOnlySpan<string>)[" ", "\n", "\t"])
        {
            var next = new List<SourceSpan>();
            foreach (SourceSpan part in parts)
            {
                next.AddRange(split(part, separator));
            }

            parts = next;
        }

        parts.RemoveAll(static part => part.IsEmpty);
        return parts;
    }
}
