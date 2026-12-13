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
// Ported to C# for Logicanet from parser_py/parse.py (Strip, Split, SplitInTwo, SplitInOneOrTwo,
// SplitOnWhitespace); changed from the original: answered from a structure map instead of re-traversing.

namespace Logicanet.Syntax.Internal;

/// <summary>
/// The splitting functions the parser uses: the same answers as <see cref="Splitting"/>, taken from a
/// <see cref="StructureMap"/> of the span's heritage when the span is regular, and from <see cref="Splitting"/>
/// otherwise.
/// </summary>
/// <remarks>Maps are cached by heritage instance (a parse works on one statement's heritage at a time, plus the
/// texts it synthesises from it) and released by <see cref="Clear"/>, which the parser calls after each statement.
/// Not thread-safe: one per parse.</remarks>
/// <param name="minimumMappedLength">Heritages shorter than this are always traversed; <see cref="int.MaxValue"/>
/// maps nothing (tests compare the two paths with it).</param>
internal sealed class Splitter(int minimumMappedLength = Splitter.DefaultMinimumMappedLength)
{
    /// <summary>Map every statement: even the shortest are asked enough questions to repay the one traversal
    /// (MappedLengthBenchmarks, corpus: 31.0 ms mapping all, 37.2 ms from 64 characters, 57.5 ms mapping none).</summary>
    public const int DefaultMinimumMappedLength = 0;

    private const int Capacity = 4;

    private readonly string?[] heritages = new string?[Capacity];
    private readonly StructureMap?[] maps = new StructureMap?[Capacity];
    private int next;

    /// <summary>Releases every cached map.</summary>
    public void Clear()
    {
        for (int k = 0; k < Capacity; k++)
        {
            maps[k]?.Release();
            maps[k] = null;
            heritages[k] = null;
        }

        next = 0;
    }

    public bool IsWhole(SourceSpan s) => Map(s) is { } map ? map.IsWhole(s.Start, s.End) : Splitting.IsWhole(s);

    public SourceSpan Strip(SourceSpan s)
    {
        while (true)
        {
            s = Splitting.StripSpaces(s);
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

    public List<SourceSpan> SplitRaw(SourceSpan s, string separator)
    {
        var parts = new List<SourceSpan>();
        if (Map(s) is { } map && StructureMap.CanSearch(separator)
            && map.SplitRaw(s, separator, parts, out _) != StructureMap.Irregular)
        {
            return parts;
        }

        parts.Clear();
        Splitting.SplitRawCore(s, separator, parts, out _);
        return parts;
    }

    /// <summary>How many times <see cref="SplitRaw"/> would split, and the offset of the last separator (-1 if
    /// none), without building the parts.</summary>
    public int SplitCount(SourceSpan s, string separator, out int lastMatch)
    {
        if (Map(s) is { } map && StructureMap.CanSearch(separator))
        {
            int count = map.SplitRaw(s, separator, null, out lastMatch);
            if (count != StructureMap.Irregular)
            {
                return count;
            }
        }

        return Splitting.SplitRawCore(s, separator, null, out lastMatch);
    }

    public List<SourceSpan> Split(SourceSpan s, string separator)
    {
        List<SourceSpan> parts = SplitRaw(s, separator);
        for (int i = 0; i < parts.Count; i++)
        {
            parts[i] = Strip(parts[i]);
        }

        return parts;
    }

    public (SourceSpan First, SourceSpan Second) SplitInTwo(SourceSpan s, string separator) =>
        SplitCount(s, separator, out int last) == 1 ? Halves(s, last, separator) : throw Splitting.NotInTwo(s, separator);

    /// <summary>True with the two parts when <paramref name="s"/> splits in two; false when it does not split (the
    /// reference's single part is then <c>Strip(s)</c>, which no caller uses).</summary>
    public bool SplitInOneOrTwo(SourceSpan s, string separator, out SourceSpan first, out SourceSpan second)
    {
        switch (SplitCount(s, separator, out int last))
        {
            case 0:
                first = s;
                second = default;
                return false;
            case 1:
                (first, second) = Halves(s, last, separator);
                return true;
            default:
                throw Splitting.NotInOneOrTwo(s, separator);
        }
    }

    /// <summary>The reference's two parts around the one separator at offset <paramref name="last"/>, stripped.</summary>
    public (SourceSpan First, SourceSpan Second) Halves(SourceSpan s, int last, string separator) =>
        (Strip(s[..last]), Strip(s[(last + separator.Length)..]));

    /// <summary>Splits on whitespace (space, newline, tab, in that order) at depth 0; only non-empty parts.</summary>
    public List<SourceSpan> SplitOnWhitespace(SourceSpan s)
    {
        var parts = new List<SourceSpan>();
        CollectWhitespaceParts(s, 0, parts);
        return parts;
    }

    // The reference splits the whole list on ' ', then every part on '\n', then on '\t'; depth first gives the same
    // order without the intermediate lists.
    private void CollectWhitespaceParts(SourceSpan s, int level, List<SourceSpan> output)
    {
        if (level == 3)
        {
            if (!s.IsEmpty)
            {
                output.Add(s);
            }

            return;
        }

        string separator = level switch { 0 => " ", 1 => "\n", _ => "\t" };
        if (SplitCount(s, separator, out _) == 0)
        {
            CollectWhitespaceParts(Strip(s), level + 1, output);
            return;
        }

        foreach (SourceSpan part in Split(s, separator))
        {
            CollectWhitespaceParts(part, level + 1, output);
        }
    }

    /// <summary><see cref="Splitting.CallOpenIndex"/>: an offset in <paramref name="s"/>, or -1.</summary>
    public int CallOpenIndex(SourceSpan s, char opening)
    {
        if (Map(s) is { } map)
        {
            int index = map.CallOpenIndex(s.Start, s.End, opening);
            if (index != StructureMap.Irregular)
            {
                return index < 0 ? -1 : index - s.Start;
            }
        }

        return Splitting.CallOpenIndex(s, opening);
    }

    /// <summary><see cref="Splitting.HeadCallEnd"/>: an offset in <paramref name="s"/>.</summary>
    public int HeadCallEnd(SourceSpan s)
    {
        if (Map(s) is { } map)
        {
            int index = map.HeadCallEnd(s.Start, s.End);
            if (index == StructureMap.NotFound)
            {
                throw Splitting.NoHeadCall(s);
            }

            if (index != StructureMap.Irregular)
            {
                return index - s.Start;
            }
        }

        return Splitting.HeadCallEnd(s);
    }

    // The map of the span's heritage, if there is one and the span is regular in it.
    private StructureMap? Map(SourceSpan s)
    {
        string heritage = s.Heritage;
        if (heritage.Length < minimumMappedLength)
        {
            return null;
        }

        StructureMap? map = null;
        bool cached = false;
        for (int k = 0; k < Capacity; k++)
        {
            if (ReferenceEquals(heritages[k], heritage))
            {
                map = maps[k];
                cached = true;
                break;
            }
        }

        if (!cached)
        {
            // A text without a map is remembered too, so that it is not traversed again to find that out.
            map = StructureMap.TryBuild(heritage);
            maps[next]?.Release();
            heritages[next] = heritage;
            maps[next] = map;
            next = (next + 1) % Capacity;
        }

        return map is not null && map.IsRegular(s.Start, s.End) ? map : null;
    }
}
