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
// Ported to C# for Logicanet from parser_py/parse.py (HeritageAwareString); changed from the original.

namespace Logicanet.Syntax;

/// <summary>
/// A piece of text that remembers the text it was cut from: the reference's <c>HeritageAwareString</c>.
/// </summary>
/// <remarks>
/// <para>16 bytes: a reference to the heritage string and two offsets. Slicing never copies characters.</para>
/// <para>The heritage of a node is what the reference makes it: the comment-free text of the statement the node
/// belongs to (each statement starts a new heritage), or a string the parser synthesised, such as the text of a
/// rewritten function rule. Offsets count UTF-16 code units, where the reference counts code points; the two
/// differ only after a character outside the Basic Multilingual Plane, and only in offsets, never in text.</para>
/// </remarks>
public readonly struct SourceSpan : IEquatable<SourceSpan>
{
    private readonly string? heritage;

    /// <summary>A span covering all of <paramref name="heritage"/>, which becomes its own heritage.</summary>
    public SourceSpan(string heritage)
        : this(heritage, 0, heritage.Length)
    {
    }

    /// <summary>A span of <paramref name="length"/> characters of <paramref name="heritage"/> from <paramref name="start"/>.</summary>
    public SourceSpan(string heritage, int start, int length)
    {
        ArgumentNullException.ThrowIfNull(heritage);
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(start, heritage.Length - length);
        this.heritage = heritage;
        Start = start;
        Length = length;
    }

    /// <summary>The whole text this span was cut from.</summary>
    public string Heritage => heritage ?? string.Empty;

    /// <summary>Offset of the first character in <see cref="Heritage"/>.</summary>
    public int Start { get; }

    /// <summary>Number of characters.</summary>
    public int Length { get; }

    /// <summary>Offset just past the last character in <see cref="Heritage"/> (the reference's <c>stop</c>).</summary>
    public int End => Start + Length;

    /// <summary>True when the span holds no characters.</summary>
    public bool IsEmpty => Length == 0;

    /// <summary>The characters of the span.</summary>
    public ReadOnlySpan<char> Text => heritage.AsSpan(Start, Length);

    /// <summary>The character at <paramref name="index"/>, counted from <see cref="Start"/>.</summary>
    public char this[int index]
    {
        get
        {
            if ((uint)index >= (uint)Length)
            {
                ThrowIndexOutOfRange();
            }

            return Heritage[Start + index];
        }
    }

    /// <summary>The span from <paramref name="start"/> to the end, in the same heritage.</summary>
    public SourceSpan Slice(int start) => Slice(start, Length - start);

    /// <summary>A sub-span in the same heritage. Together with <see cref="Length"/> this gives range syntax: <c>s[1..^1]</c>.</summary>
    public SourceSpan Slice(int start, int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(start, Length - length);
        return new SourceSpan(Heritage, Start + start, length);
    }

    /// <summary>The text before the span, the span, and the text after it (the reference's <c>Pieces()</c>).</summary>
    public (string Before, string Text, string After) Pieces() =>
        (Heritage[..Start], Heritage[Start..End], Heritage[End..]);

    /// <summary>Ordinal comparison of the text with <paramref name="other"/>.</summary>
    public bool TextEquals(ReadOnlySpan<char> other) => Text.SequenceEqual(other);

    /// <summary>Ordinal prefix test.</summary>
    public bool StartsWith(ReadOnlySpan<char> prefix) => Text.StartsWith(prefix, StringComparison.Ordinal);

    /// <summary>The text of the span.</summary>
    public override string ToString() => Heritage.Substring(Start, Length);

    /// <summary>Same heritage instance, same offsets.</summary>
    public bool Equals(SourceSpan other) =>
        ReferenceEquals(heritage, other.heritage) && Start == other.Start && Length == other.Length;

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is SourceSpan other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() =>
        HashCode.Combine(heritage is null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(heritage), Start, Length);

    /// <summary>Same heritage instance, same offsets.</summary>
    public static bool operator ==(SourceSpan left, SourceSpan right) => left.Equals(right);

    /// <summary>Different heritage instance or offsets.</summary>
    public static bool operator !=(SourceSpan left, SourceSpan right) => !left.Equals(right);

    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void ThrowIndexOutOfRange() => throw new IndexOutOfRangeException();
}
