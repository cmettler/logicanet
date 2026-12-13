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
// Ported to C# for Logicanet from compiler/universe.py (Annotations.ExtractAnnotations) and
// compiler/expr_translate.py (QL.ConvertToSql with convert_to_json); changed from the original: a constant
// evaluator replaces the round trip through JSON text.

using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;
using Logicanet.Compiler.Core;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Model;

/// <summary>
/// Evaluates the arguments of one annotation clause to constants, as the reference does by printing them as JSON in
/// its SQL translator and reading the text back with <c>json.loads</c>.
/// </summary>
/// <remarks>
/// <para>Accepted: numbers in JSON syntax (so <c>1_000</c>, <c>+1</c>, <c>.5</c>, <c>inf</c> are not), strings,
/// booleans, <c>null</c>, lists, records, predicate literals, <c>FlagValue("name")</c>, and a field of a record
/// literal (<c>{a: 1}.a</c>, which the translator simplifies).</para>
/// <para>Errors come in the reference's order: while walking the arguments, a variable raises "Annotation may not use
/// variables" (for <c>@Make</c> the functor syntax message), an aggregation term or negation "Can not understand
/// annotation."; only after the walk does anything that would not have printed as JSON (a call, an <c>if</c>, a
/// field access on something else) raise "Could not understand arguments of annotation.". Not reproduced: the
/// reference also reports a built-in call with the wrong number of arguments as "Can not understand annotation."
/// rather than as invalid JSON.</para>
/// </remarks>
internal sealed class AnnotationEvaluator
{
    private const string FunctorSyntax =
        "Incorrect syntax for functor call. Functor call to be made as\n  R := F(A: V, ...)\nor\n  @Make(R, F, {A: V, ...})\n"
        + "Where R, F, A's and V's are all predicate names.";

    private readonly string annotation;
    private readonly SourceSpan ruleText;
    private readonly IReadOnlyDictionary<string, AnnotationValue>? flagValues;
    private bool notJson;

    /// <param name="annotation">The annotation, e.g. <c>@Ground</c>.</param>
    /// <param name="ruleText">The clause's text, where errors point.</param>
    /// <param name="flagValues">The flags <c>FlagValue</c> may read; null while the flags themselves are being
    /// collected, when reading one is an error.</param>
    public AnnotationEvaluator(string annotation, SourceSpan ruleText, IReadOnlyDictionary<string, AnnotationValue>? flagValues)
    {
        this.annotation = annotation;
        this.ruleText = ruleText;
        this.flagValues = flagValues;
    }

    /// <summary>The head's arguments as a record: positional arguments under <c>"0"</c>, <c>"1"</c>, ...</summary>
    public RecordValue EvaluateHead(Arguments head)
    {
        foreach (Argument argument in head.Items)
        {
            if (argument.Aggregate is not null)
            {
                throw new LogicaCompileException(
                    $"Annotation may not use aggregation, but field {argument.Key} is aggregated.", ruleText);
            }
        }

        RecordValue? arguments = EvaluateFields(head);
        if (notJson || arguments is null)
        {
            throw new LogicaCompileException("Could not understand arguments of annotation.", ruleText);
        }

        return arguments;
    }

    private RecordValue? EvaluateFields(Arguments fields)
    {
        var values = new List<KeyValuePair<string, AnnotationValue>>(fields.Items.Length);
        foreach (Argument field in fields.Items)
        {
            string key = field.Key.ToString();
            AnnotationValue? value = Evaluate(field.Value!);
            if (!IsJsonText(key) || value is null)
            {
                notJson = true;
                continue;
            }

            int existing = values.FindIndex(kv => string.Equals(kv.Key, key, StringComparison.Ordinal));
            if (existing >= 0)
            {
                values[existing] = KeyValuePair.Create(key, value);
            }
            else
            {
                values.Add(KeyValuePair.Create(key, value));
            }
        }

        return notJson ? null : new RecordValue([.. values]);
    }

    // Null when the term would not have printed as JSON (the walk goes on: later errors still fire).
    private AnnotationValue? Evaluate(Term term)
    {
        switch (term)
        {
            case VariableTerm variable:
                throw annotation == "@Make"
                    ? new LogicaCompileException(FunctorSyntax, ruleText)
                    : new LogicaCompileException(
                        $"Annotation may not use variables, but this one uses variable {variable.Name}.", ruleText);
            case NumberTerm number:
                return Number(number.Text);
            case StringTerm text:
                return new StringValue(text.Value);
            case BoolTerm boolean:
                return new BoolValue(boolean.Value);
            case NullTerm:
                return NullValue.Instance;
            case PredicateTerm predicate:
                return IsJsonText(predicate.Predicate) ? new PredicateValue(predicate.Predicate) : null;
            case ListTerm list:
            {
                var elements = ImmutableArray.CreateBuilder<AnnotationValue>(list.Elements.Length);
                bool ok = true;
                foreach (Term element in list.Elements)
                {
                    if (Evaluate(element) is { } value)
                    {
                        elements.Add(value);
                    }
                    else
                    {
                        ok = false;
                    }
                }

                return ok ? new ListValue(elements.MoveToImmutable()) : null;
            }

            case RecordTerm record:
                return EvaluateFields(record.Fields);
            case SubscriptTerm { Record: RecordTerm record } subscript
                when record.Fields.Items.FirstOrDefault(f => f.Key.IsName(subscript.Field)) is { } field:
                // The translator returns the field's expression directly.
                return Evaluate(field.Value!);
            case SubscriptTerm subscript:
                Evaluate(subscript.Record);
                return null;
            case CallTerm { Function: "FlagValue" } call:
                return FlagValue(call);
            case CallTerm call:
                foreach (Argument argument in call.Arguments.Items)
                {
                    Evaluate(argument.Value!);
                }

                return null;
            case IfTerm @if:
                foreach (IfBranch branch in @if.Branches)
                {
                    Evaluate(branch.Condition);
                    Evaluate(branch.Consequence);
                }

                Evaluate(@if.Otherwise);
                return null;
            case AggregateTerm or NotTerm:
                // The translator hands an aggregation to its subquery translator, which for annotations raises.
                throw annotation == "@Make"
                    ? new LogicaCompileException(FunctorSyntax, ruleText)
                    : new LogicaCompileException("Can not understand annotation.", ruleText);
            default:
                throw new InvalidOperationException($"Unexpected term {term.GetType().Name}.");
        }
    }

    // FlagValue("name"): its arguments are translated first, then it must be one string literal naming a flag.
    private AnnotationValue? FlagValue(CallTerm call)
    {
        foreach (Argument argument in call.Arguments.Items)
        {
            Evaluate(argument.Value!);
        }

        if (call.Arguments.Items is not [{ Value: StringTerm { Value: var flag } }])
        {
            throw CannotUnderstand();
        }

        if (flagValues is null)
        {
            // While the flags are collected, the reference's flag table is the object that rejects variables.
            throw new LogicaCompileException($"Annotation may not use variables, but this one uses variable {flag}.", ruleText);
        }

        return flagValues.TryGetValue(flag, out AnnotationValue? value) ? value : throw CannotUnderstand();
    }

    private LogicaCompileException CannotUnderstand() =>
        annotation == "@Make"
            ? new LogicaCompileException(FunctorSyntax, ruleText)
            : new LogicaCompileException("Can not understand annotation.", ruleText);

    // A name printed between double quotes stays the same JSON string only without quotes, backslashes and controls.
    private static bool IsJsonText(string text)
    {
        foreach (char c in text)
        {
            if (c is '"' or '\\' or < ' ')
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>A number literal as Python's <c>json.loads</c> reads its text: JSON's number syntax, plus
    /// <c>NaN</c>, <c>Infinity</c> and <c>-Infinity</c>; an integer unless it has a fraction or an exponent.</summary>
    internal static AnnotationValue? Number(string text)
    {
        switch (text)
        {
            case "NaN":
                return new FloatValue(double.NaN);
            case "Infinity":
                return new FloatValue(double.PositiveInfinity);
            case "-Infinity":
                return new FloatValue(double.NegativeInfinity);
        }

        int i = 0;
        if (i < text.Length && text[i] == '-')
        {
            i++;
        }

        int digits = i;
        if (i < text.Length && text[i] == '0')
        {
            i++;
        }
        else
        {
            while (i < text.Length && char.IsAsciiDigit(text[i]))
            {
                i++;
            }
        }

        if (i == digits)
        {
            return null;
        }

        bool isFloat = false;
        if (i < text.Length && text[i] == '.')
        {
            int fraction = ++i;
            while (i < text.Length && char.IsAsciiDigit(text[i]))
            {
                i++;
            }

            if (i == fraction)
            {
                return null;
            }

            isFloat = true;
        }

        if (i < text.Length && text[i] is 'e' or 'E')
        {
            i++;
            if (i < text.Length && text[i] is '+' or '-')
            {
                i++;
            }

            int exponent = i;
            while (i < text.Length && char.IsAsciiDigit(text[i]))
            {
                i++;
            }

            if (i == exponent)
            {
                return null;
            }

            isFloat = true;
        }

        if (i != text.Length)
        {
            return null;
        }

        return isFloat
            ? new FloatValue(double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture))
            : new IntegerValue(BigInteger.Parse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture));
    }
}
