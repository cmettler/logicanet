using System.Collections.Immutable;
using System.Numerics;

namespace Logicanet.Compiler.Model;

/// <summary>
/// A constant argument of an annotation: the value the reference's <c>json.loads</c> returns for it, with its type.
/// </summary>
public abstract record AnnotationValue;

/// <summary>An integer: a number written without fraction or exponent (Python <c>int</c>, unbounded).</summary>
public sealed record IntegerValue(BigInteger Value) : AnnotationValue;

/// <summary>A number written with a fraction or exponent, or <c>NaN</c>, <c>Infinity</c>, <c>-Infinity</c>.</summary>
public sealed record FloatValue(double Value) : AnnotationValue;

/// <summary>A string.</summary>
public sealed record StringValue(string Value) : AnnotationValue;

/// <summary><c>true</c> or <c>false</c>.</summary>
public sealed record BoolValue(bool Value) : AnnotationValue;

/// <summary><c>null</c>.</summary>
public sealed record NullValue : AnnotationValue
{
    /// <summary>The one instance.</summary>
    public static NullValue Instance { get; } = new NullValue();
}

/// <summary>A list.</summary>
public sealed record ListValue(ImmutableArray<AnnotationValue> Elements) : AnnotationValue;

/// <summary>A predicate literal, the reference's <c>{"predicate_name": "P"}</c>.</summary>
public sealed record PredicateValue(string Predicate) : AnnotationValue;

/// <summary>
/// A record, and the arguments of an annotation: keys are field names, positional arguments are <c>"0"</c>,
/// <c>"1"</c>, ... As in a Python <c>dict</c>, a repeated key keeps its first position and its last value.
/// </summary>
public sealed record RecordValue(ImmutableArray<KeyValuePair<string, AnnotationValue>> Fields) : AnnotationValue
{
    /// <summary>The value of <paramref name="key"/>, or null.</summary>
    public AnnotationValue? this[string key]
    {
        get
        {
            foreach (var (k, v) in Fields)
            {
                if (string.Equals(k, key, StringComparison.Ordinal))
                {
                    return v;
                }
            }

            return null;
        }
    }

    /// <summary>The reference's <c>FieldValuesAsList</c>: the values of keys <c>"1"</c>, <c>"2"</c>, ..., or null if
    /// the keys are not exactly those.</summary>
    public ImmutableArray<AnnotationValue>? Positional()
    {
        var values = ImmutableArray.CreateBuilder<AnnotationValue>(Fields.Length);
        for (int i = 1; i <= Fields.Length; i++)
        {
            if (this[i.ToString(System.Globalization.CultureInfo.InvariantCulture)] is not { } value)
            {
                return null;
            }

            values.Add(value);
        }

        return values.MoveToImmutable();
    }
}
