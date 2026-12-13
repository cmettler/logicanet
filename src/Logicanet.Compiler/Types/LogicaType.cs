// Copyright 2023 Google LLC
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
// Ported to C# for Logicanet from type_inference/research/reference_algebra.py (RenderType, IsFullyDefined,
// StrIntKey) and type_inference/research/infer.py (RecordTypeName, PsqlType); changed from the original.

using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Types;

/// <summary>
/// A resolved type: what an expression or a predicate column is once inference is over. Immutable.
/// </summary>
/// <remarks>
/// The reference's concrete types (<c>reference_algebra.VeryConcreteType</c>): an atom, a list of one element type,
/// an open or closed record, or a conflict. There is no integer/float distinction, no null type and no type variable
/// other than an atom that says what is not known (<see cref="AtomType.Any"/>, <see cref="AtomType.Singular"/>,
/// <see cref="AtomType.Sequential"/>).
/// </remarks>
public abstract class LogicaType
{
    private string? rendered;

    /// <summary>True when the type says everything SQL needs: no unknown part and no conflict
    /// (<c>IsFullyDefined</c>).</summary>
    public abstract bool IsFullyDefined { get; }

    /// <summary>The reference's text of the type (<c>RenderType</c>): <c>Num</c>, <c>[Str]</c>,
    /// <c>{a: Num, b: [Str]}</c> with fields in <see cref="FieldKeyOrder"/>, <c>(Num != Str)</c> for a conflict. Open and
    /// closed records render alike.</summary>
    public string Render()
    {
        if (rendered is null)
        {
            var builder = new StringBuilder();
            Render(builder);
            rendered = builder.ToString();
        }

        return rendered;
    }

    /// <inheritdoc/>
    public override string ToString() => Render();

    internal abstract void Render(StringBuilder builder);
}

/// <summary>An atomic type, or one of the three that say what is not known.</summary>
public sealed class AtomType : LogicaType
{
    private AtomType(string name, bool isFullyDefined)
    {
        Name = name;
        IsFullyDefined = isFullyDefined;
    }

    /// <summary>Nothing is known.</summary>
    public static AtomType Any { get; } = new AtomType("Any", false);

    /// <summary>Not a list: an element of a list.</summary>
    public static AtomType Singular { get; } = new AtomType("Singular", false);

    /// <summary>A string or a list: an operand of <c>++</c>.</summary>
    public static AtomType Sequential { get; } = new AtomType("Sequential", false);

    /// <summary>A number.</summary>
    public static AtomType Num { get; } = new AtomType("Num", true);

    /// <summary>A string.</summary>
    public static AtomType Str { get; } = new AtomType("Str", true);

    /// <summary>A boolean.</summary>
    public static AtomType Bool { get; } = new AtomType("Bool", true);

    /// <summary>A timestamp.</summary>
    public static AtomType Time { get; } = new AtomType("Time", true);

    /// <summary>What a type that contains itself shows where it recurs (the reference's <c>'...'</c>).</summary>
    internal static AtomType Ellipsis { get; } = new AtomType("...", false);

    /// <summary>The name: <c>Any</c>, <c>Num</c>, ...</summary>
    public string Name { get; }

    /// <inheritdoc/>
    public override bool IsFullyDefined { get; }

    internal override void Render(StringBuilder builder) => builder.Append(Name);
}

/// <summary>A list: <c>[element]</c>.</summary>
public sealed class ListType(LogicaType element) : LogicaType
{
    /// <summary>The type of every element.</summary>
    public LogicaType Element { get; } = element;

    /// <inheritdoc/>
    public override bool IsFullyDefined => Element.IsFullyDefined;

    internal override void Render(StringBuilder builder)
    {
        builder.Append('[');
        Element.Render(builder);
        builder.Append(']');
    }
}

/// <summary>A record: <c>{a: Num, b: Str}</c>. An open record has at least its fields, a closed one exactly
/// them.</summary>
/// <param name="fields">The fields, in the order the inference added them.</param>
/// <param name="isClosed">True for a closed record.</param>
public sealed class RecordType(ImmutableArray<KeyValuePair<FieldKey, LogicaType>> fields, bool isClosed) : LogicaType
{
    /// <summary>The fields, in the order the inference added them (rendering sorts them).</summary>
    public ImmutableArray<KeyValuePair<FieldKey, LogicaType>> Fields { get; } = fields;

    /// <summary>True for a closed record (exactly these fields), false for an open one (at least these).</summary>
    public bool IsClosed { get; } = isClosed;

    /// <summary>The fields sorted as the reference sorts them (<see cref="FieldKeyOrder"/>).</summary>
    public IEnumerable<KeyValuePair<FieldKey, LogicaType>> SortedFields =>
        Fields.OrderBy(static f => f.Key, FieldKeyOrder.Instance);

    /// <inheritdoc/>
    public override bool IsFullyDefined => Fields.All(static f => f.Value.IsFullyDefined);

    /// <summary>The type of field <paramref name="key"/>, or null.</summary>
    public LogicaType? this[FieldKey key]
    {
        get
        {
            foreach (var (k, v) in Fields)
            {
                if (k == key)
                {
                    return v;
                }
            }

            return null;
        }
    }

    internal override void Render(StringBuilder builder)
    {
        builder.Append('{');
        bool first = true;
        foreach (var (key, value) in SortedFields)
        {
            if (!first)
            {
                builder.Append(", ");
            }

            first = false;
            builder.Append(key.ToString()).Append(": ");
            value.Render(builder);
        }

        builder.Append('}');
    }
}

/// <summary>A conflict: two constraints on one expression that no type satisfies. Each side is what the expression
/// was and what the other was when they met.</summary>
public sealed class BadType : LogicaType
{
    internal BadType(LogicaType mine, LogicaType other, BadKind kind = BadKind.Conflict)
    {
        Mine = mine;
        Other = other;
        Kind = kind;
    }

    /// <summary>What the expression was.</summary>
    public LogicaType Mine { get; }

    /// <summary>What it met.</summary>
    public LogicaType Other { get; }

    internal BadKind Kind { get; }

    /// <inheritdoc/>
    public override bool IsFullyDefined => false;

    internal override void Render(StringBuilder builder)
    {
        builder.Append('(');
        Mine.Render(builder);
        builder.Append(" != ");
        Other.Render(builder);
        builder.Append(')');
    }
}

/// <summary>A complete error message carried by a conflict: the reference's <c>'VERBATIM:'</c> strings, made for
/// "is not a function" and "does not have argument".</summary>
public sealed class MessageType(string message) : LogicaType
{
    /// <summary>The message.</summary>
    public string Message { get; } = message;

    /// <inheritdoc/>
    public override bool IsFullyDefined => false;

    internal override void Render(StringBuilder builder) => builder.Append("VERBATIM:").Append(Message);
}

internal enum BadKind
{
    Conflict,

    // Unification found that a type would contain itself (defect D5 of report 08, fixed).
    Cyclic,
}

/// <summary>
/// The reference's order of record fields (<c>StrIntKey</c>): a named field sorts as its name, a positional one as its
/// position in three digits (<c>0</c> as <c>000</c>), compared by code point. So positions come first, then upper
/// case, <c>_</c>, lower case.
/// </summary>
public sealed class FieldKeyOrder : IComparer<FieldKey>
{
    private FieldKeyOrder()
    {
    }

    /// <summary>The comparer.</summary>
    public static FieldKeyOrder Instance { get; } = new FieldKeyOrder();

    /// <summary>The text a key sorts as.</summary>
    public static string SortText(FieldKey key) =>
        key.IsIndex ? key.Index.ToString("D3", CultureInfo.InvariantCulture) : key.Name;

    /// <inheritdoc/>
    public int Compare(FieldKey x, FieldKey y) => CompareCodePoints(SortText(x), SortText(y));

    /// <summary>Python's string order: by code point, where <see cref="string.CompareOrdinal(string, string)"/> compares
    /// UTF-16 code units (they differ after a surrogate).</summary>
    internal static int CompareCodePoints(string a, string b)
    {
        int i = 0;
        int j = 0;
        while (i < a.Length && j < b.Length)
        {
            Rune.DecodeFromUtf16(a.AsSpan(i), out Rune x, out int dx);
            Rune.DecodeFromUtf16(b.AsSpan(j), out Rune y, out int dy);
            if (x.Value != y.Value)
            {
                return x.Value.CompareTo(y.Value);
            }

            i += dx;
            j += dy;
        }

        return (a.Length - i).CompareTo(b.Length - j);
    }
}

/// <summary>Names and SQL types of resolved types on DuckDB.</summary>
public static class TypeNames
{
    /// <summary>The name of the empty record's type, which the engine's own preamble creates.</summary>
    public const string EmptyRecord = "logicarecord893574736";

    /// <summary>The DuckDB type name of a record type (<c>RecordTypeName</c>): <c>logicarecord</c> and the first 8 bytes
    /// of the MD5 of its rendering, as an unsigned big-endian number, modulo 10⁹.</summary>
    /// <param name="rendered">The record type's <see cref="LogicaType.Render"/>.</param>
    public static string RecordTypeName(string rendered)
    {
        ArgumentNullException.ThrowIfNull(rendered);
        Span<byte> hash = stackalloc byte[16];
        MD5.HashData(Encoding.UTF8.GetBytes(rendered), hash);
        ulong value = BinaryPrimitives.ReadUInt64BigEndian(hash);
        return "logicarecord" + (value % 1_000_000_000UL).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>The DuckDB SQL type of a fully defined type (<c>PsqlType</c>): <c>text</c>, <c>double</c>,
    /// <c>bool</c>, <c>timestamp</c>, a record's <see cref="RecordTypeName"/>, an element type with <c>[]</c>.</summary>
    public static string SqlType(LogicaType type) =>
        type switch
        {
            AtomType { Name: "Str" } => "text",
            AtomType { Name: "Num" } => "double",
            AtomType { Name: "Bool" } => "bool",
            AtomType { Name: "Time" } => "timestamp",
            RecordType record => RecordTypeName(record.Render()),
            ListType list => SqlType(list.Element) + "[]",
            _ => throw new ArgumentException($"Type {type} has no SQL type.", nameof(type)),
        };
}
