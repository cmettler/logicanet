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
// Split, SplitInTwo, SplitInOneOrTwo, SplitMany, SplitOnWhitespace); changed from the original.

using System.Text;

namespace Logicanet.Syntax.Internal;

/// <summary>
/// Splitting text at bracket depth 0, the cornerstone of the reference parser. Every function re-traverses its
/// argument, as the reference does: this is the faithful (quadratic) algorithm, kept until a structure map can
/// replace it behind the same differential tests.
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

    /// <summary>
    /// Splits <paramref name="s"/> on <paramref name="separator"/> at depth 0. A separator next to <c>|</c> does not
    /// split (the reference's hack for <c>||</c>, applied to every separator), and an alphanumeric separator does
    /// not split inside a word (<c>_</c> is not alphanumeric, so <c>Speed_limit</c> splits on <c>limit</c>).
    /// </summary>
    public static List<SourceSpan> SplitRaw(SourceSpan s, string separator)
    {
        var parts = new List<SourceSpan>();
        ReadOnlySpan<char> text = s.Text;
        int l = separator.Length;
        int partStart = 0;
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

                parts.Add(s[partStart..idx]);
                for (int i = 0; i < l - 1; i++)
                {
                    traverse.MoveNext();
                }

                partStart = traverse.Index + 1;
            }
        }

        parts.Add(s[partStart..]);
        return parts;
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
        if (parts.Count != 2)
        {
            throw new LogicaParseException($"I expected string to be split by >>{separator}<< in two.", s);
        }

        return (parts[0], parts[1]);
    }

    /// <summary>True with the two parts when <paramref name="s"/> splits in two; false when it does not split.</summary>
    public static bool SplitInOneOrTwo(SourceSpan s, string separator, out SourceSpan first, out SourceSpan second)
    {
        List<SourceSpan> parts = Split(s, separator);
        switch (parts.Count)
        {
            case 1:
                first = parts[0];
                second = default;
                return false;
            case 2:
                first = parts[0];
                second = parts[1];
                return true;
            default:
                throw new LogicaParseException($"String should have been split by >>{separator}<< in 1 or 2 pieces.", s);
        }
    }

    /// <summary>Splits on whitespace (space, newline, tab, in that order) at depth 0; only non-empty parts.</summary>
    public static List<SourceSpan> SplitOnWhitespace(SourceSpan s)
    {
        List<SourceSpan> parts = [s];
        foreach (string separator in (ReadOnlySpan<string>)[" ", "\n", "\t"])
        {
            var next = new List<SourceSpan>();
            foreach (SourceSpan part in parts)
            {
                next.AddRange(Split(part, separator));
            }

            parts = next;
        }

        parts.RemoveAll(static part => part.IsEmpty);
        return parts;
    }
}
