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
// Ported to C# for Logicanet from parser_py/parse.py (the shape of its syntax dicts); changed from the original.

using System.Collections.Immutable;
using System.Globalization;

namespace Logicanet.Syntax;

/// <summary>A predicate call: <c>{'predicate_name': ..., 'record': ...}</c>.</summary>
/// <param name="PredicateName">The name as written, backticks included; synthesised calls use names such as
/// <c>IsNull</c>, <c>Element</c>, <c>Combine</c>, <c>@Make</c>, <c>Agg+</c>.</param>
/// <param name="Record">The arguments.</param>
public sealed record Call(string PredicateName, Record Record);

/// <summary>The fields of a call, record literal or denotation: <c>{'field_value': [...]}</c>.</summary>
public sealed record Record(ImmutableArray<FieldValue> FieldValues)
{
    /// <summary>A record with no fields.</summary>
    public static Record Empty { get; } = new Record(ImmutableArray<FieldValue>.Empty);
}

/// <summary>
/// One field of a record: a key and either an expression or an aggregation.
/// </summary>
/// <param name="Field">The key: a 0-based position, a name, <c>*</c> for <c>..rest</c>, <c>logica_value</c>,
/// <c>left</c>/<c>right</c> for infix operands.</param>
/// <param name="Expression">The value, unless the field aggregates.</param>
/// <param name="Aggregation">The aggregation, for <c>field? Op= value</c> and aggregating head values.</param>
/// <param name="Except">For the <c>*</c> field only: the fields listed before it (<c>colN</c> for positional ones).
/// Empty when there are none, as the reference then has no <c>except</c> key.</param>
public sealed record FieldValue(FieldKey Field, Expression? Expression, Aggregation? Aggregation, ImmutableArray<string> Except)
{
    /// <summary>A field holding an expression.</summary>
    public static FieldValue Of(FieldKey field, Expression expression) =>
        new FieldValue(field, expression, null, ImmutableArray<string>.Empty);

    /// <summary>A field holding an aggregation.</summary>
    public static FieldValue Of(FieldKey field, Aggregation aggregation) =>
        new FieldValue(field, null, aggregation, ImmutableArray<string>.Empty);
}

/// <summary>
/// An aggregation, in the form the reference's <c>AggergationsAsExpressions</c> rewrite leaves it: the operator
/// applied as a call to the argument, <c>{'expression': {'call': Op'(0: argument)}, 'expression_heritage': h}</c>.
/// </summary>
/// <remarks>The operators <c>+</c>, <c>++</c> and <c>*</c> are called as <c>Agg+</c>, <c>Agg++</c> and
/// <c>`*`</c>; every other operator (<c>Max</c>, <c>ArgMin</c>, a user predicate) is called by its own name.</remarks>
/// <param name="Expression">The call of the aggregating function; its heritage equals <paramref name="Heritage"/>.</param>
/// <param name="Heritage">The text of the aggregation, e.g. <c>+= 1</c> (<c>expression_heritage</c>).</param>
public sealed record Aggregation(CallExpression Expression, SourceSpan Heritage)
{
    /// <summary>The operator as written; multi-body aggregation compares it across the bodies of a predicate.</summary>
    internal string Operator { get; init; } = Expression.Call.PredicateName;

    /// <summary>The aggregated expression: argument 0 of <see cref="Expression"/>.</summary>
    public Expression Argument => Expression.Call.Record.FieldValues[0].Expression!;

    internal static Aggregation Create(string op, Expression argument, SourceSpan heritage)
    {
        string function = op switch
        {
            "+" => "Agg+",
            "++" => "Agg++",
            "*" => "`*`",
            _ => op,
        };
        var call = new Call(function, new Record([FieldValue.Of(FieldKey.Of(0), argument)]));
        return new Aggregation(new CallExpression(call, heritage), heritage) { Operator = op };
    }
}

/// <summary>
/// A field key or variable name: a 0-based position or a name. The reference uses the same Python value
/// (<c>int</c> or <c>str</c>) for both, and multi-body aggregation turns positional fields into variables
/// named by their position, so a <see cref="VariableExpression"/> can be named <c>0</c>.
/// </summary>
public readonly struct FieldKey : IEquatable<FieldKey>
{
    private readonly string? name;
    private readonly int index;

    private FieldKey(string? name, int index)
    {
        this.name = name;
        this.index = index;
    }

    /// <summary>The functional value of a predicate, <c>logica_value</c>.</summary>
    public static FieldKey LogicaValue { get; } = Of("logica_value");

    /// <summary>The rest-of field, <c>*</c>.</summary>
    public static FieldKey Rest { get; } = Of("*");

    /// <summary>Left operand of an infix call.</summary>
    public static FieldKey Left { get; } = Of("left");

    /// <summary>Right operand of an infix call.</summary>
    public static FieldKey Right { get; } = Of("right");

    /// <summary>True for a positional key.</summary>
    public bool IsIndex => name is null;

    /// <summary>The position of a positional key.</summary>
    public int Index => name is null ? index : throw new InvalidOperationException($"Field '{name}' is named.");

    /// <summary>The name of a named key.</summary>
    public string Name => name ?? throw new InvalidOperationException($"Field {index} is positional.");

    /// <summary>A positional key.</summary>
    public static FieldKey Of(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        return new FieldKey(null, index);
    }

    /// <summary>A named key.</summary>
    public static FieldKey Of(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return new FieldKey(name, 0);
    }

    /// <summary>True when this is the named key <paramref name="other"/> (the reference's <c>field == name</c>).</summary>
    public bool IsName(string other) => name is not null && string.Equals(name, other, StringComparison.Ordinal);

    /// <summary>The name, or the position in decimal (the reference's <c>str(field)</c>).</summary>
    public override string ToString() => name ?? index.ToString(CultureInfo.InvariantCulture);

    /// <inheritdoc/>
    public bool Equals(FieldKey other) => string.Equals(name, other.name, StringComparison.Ordinal) && index == other.index;

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is FieldKey other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => name is null ? index : StringComparer.Ordinal.GetHashCode(name);

    /// <summary>Equal keys.</summary>
    public static bool operator ==(FieldKey left, FieldKey right) => left.Equals(right);

    /// <summary>Different keys.</summary>
    public static bool operator !=(FieldKey left, FieldKey right) => !left.Equals(right);
}
