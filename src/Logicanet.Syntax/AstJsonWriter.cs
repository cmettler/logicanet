using System.Globalization;
using System.Text;

namespace Logicanet.Syntax;

/// <summary>
/// The syntax tree as the reference's dicts, in JSON: exactly what <c>logica.py &lt;file&gt; parse</c> prints, i.e.
/// <c>json.dumps(rules, sort_keys=True, indent=' ')</c> without the trailing newline.
/// </summary>
/// <remarks>Keys appear in ordinal order, one space of indent per level, <c>", "</c> and <c>": "</c>
/// separators, <c>[]</c> and <c>{}</c> for empty containers, and every character outside printable ASCII as a
/// lower-case <c>\uXXXX</c> escape (surrogate pairs for characters beyond the BMP).</remarks>
public static class AstJsonWriter
{
    /// <summary>The rules, as the reference prints them.</summary>
    public static string Write(IEnumerable<Rule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        var writer = new PythonJsonWriter();
        writer.StartArray();
        foreach (Rule rule in rules)
        {
            WriteRule(writer, rule);
        }

        writer.EndArray();
        return writer.ToString();
    }

    private static void WriteRule(PythonJsonWriter w, Rule rule)
    {
        w.StartObject();
        if (rule.Body is not null)
        {
            w.Key("body");
            WriteProposition(w, rule.Body);
        }

        WriteFlag(w, rule, RuleDenotations.CantBe, "cantbe_denoted");
        WriteFlag(w, rule, RuleDenotations.CouldBe, "couldbe_denoted");
        WriteFlag(w, rule, RuleDenotations.Distinct, "distinct_denoted");
        w.Key("full_text");
        w.String(rule.FullText.Text);
        w.Key("head");
        WriteCall(w, rule.Head);
        if (rule.Limit is not null)
        {
            w.Key("limit_denoted");
            WriteRecord(w, rule.Limit);
        }

        if (rule.OrderBy is not null)
        {
            w.Key("orderby_denoted");
            WriteRecord(w, rule.OrderBy);
        }

        WriteFlag(w, rule, RuleDenotations.ShouldBe, "shouldbe_denoted");
        w.EndObject();
    }

    private static void WriteFlag(PythonJsonWriter w, Rule rule, RuleDenotations flag, string key)
    {
        if ((rule.Denotations & flag) != 0)
        {
            w.Key(key);
            w.True();
        }
    }

    private static void WriteCall(PythonJsonWriter w, Call call)
    {
        w.StartObject();
        w.Key("predicate_name");
        w.String(call.PredicateName);
        w.Key("record");
        WriteRecord(w, call.Record);
        w.EndObject();
    }

    private static void WriteRecord(PythonJsonWriter w, Record record)
    {
        w.StartObject();
        w.Key("field_value");
        w.StartArray();
        foreach (FieldValue fieldValue in record.FieldValues)
        {
            WriteFieldValue(w, fieldValue);
        }

        w.EndArray();
        w.EndObject();
    }

    private static void WriteFieldValue(PythonJsonWriter w, FieldValue fieldValue)
    {
        w.StartObject();
        if (!fieldValue.Except.IsDefaultOrEmpty)
        {
            w.Key("except");
            w.StartArray();
            foreach (string field in fieldValue.Except)
            {
                w.String(field);
            }

            w.EndArray();
        }

        w.Key("field");
        WriteKey(w, fieldValue.Field);
        w.Key("value");
        w.StartObject();
        if (fieldValue.Aggregation is { } aggregation)
        {
            w.Key("aggregation");
            w.StartObject();
            w.Key("expression");
            WriteExpression(w, aggregation.Expression);
            w.Key("expression_heritage");
            w.String(aggregation.Heritage.Text);
            w.EndObject();
        }
        else
        {
            w.Key("expression");
            WriteExpression(w, fieldValue.Expression!);
        }

        w.EndObject();
        w.EndObject();
    }

    private static void WriteKey(PythonJsonWriter w, FieldKey key)
    {
        if (key.IsIndex)
        {
            w.Number(key.Index);
        }
        else
        {
            w.String(key.Name);
        }
    }

    // Keys sort as: call, combine, expression_heritage, implication, literal, record, subscript, variable.
    private static void WriteExpression(PythonJsonWriter w, Expression expression)
    {
        w.StartObject();
        switch (expression)
        {
            case CallExpression call:
                w.Key("call");
                WriteCall(w, call.Call);
                WriteHeritage(w, expression);
                break;
            case CombineExpression combine:
                w.Key("combine");
                WriteRule(w, combine.Rule);
                WriteHeritage(w, expression);
                break;
            case ImplicationExpression implication:
                WriteHeritage(w, expression);
                w.Key("implication");
                w.StartObject();
                w.Key("if_then");
                w.StartArray();
                foreach (IfThen ifThen in implication.IfThens)
                {
                    w.StartObject();
                    w.Key("condition");
                    WriteExpression(w, ifThen.Condition);
                    w.Key("consequence");
                    WriteExpression(w, ifThen.Consequence);
                    w.EndObject();
                }

                w.EndArray();
                w.Key("otherwise");
                WriteExpression(w, implication.Otherwise);
                w.EndObject();
                break;
            case LiteralExpression literal:
                WriteHeritage(w, expression);
                w.Key("literal");
                WriteLiteral(w, literal.Literal);
                break;
            case RecordExpression record:
                WriteHeritage(w, expression);
                w.Key("record");
                WriteRecord(w, record.Record);
                break;
            case SubscriptExpression subscript:
                WriteHeritage(w, expression);
                w.Key("subscript");
                w.StartObject();
                w.Key("record");
                WriteExpression(w, subscript.Record);
                w.Key("subscript");
                w.StartObject();
                w.Key("literal");
                w.StartObject();
                w.Key("the_symbol");
                w.StartObject();
                w.Key("symbol");
                w.String(subscript.Symbol);
                w.EndObject();
                w.EndObject();
                w.EndObject();
                w.EndObject();
                break;
            case VariableExpression variable:
                WriteHeritage(w, expression);
                w.Key("variable");
                w.StartObject();
                w.Key("var_name");
                WriteKey(w, variable.Name);
                w.EndObject();
                break;
            default:
                throw new InvalidOperationException($"Unexpected expression {expression.GetType().Name}.");
        }

        w.EndObject();
    }

    private static void WriteHeritage(PythonJsonWriter w, Expression expression)
    {
        if (expression.Heritage is { } heritage)
        {
            w.Key("expression_heritage");
            w.String(heritage.Text);
        }
    }

    private static void WriteLiteral(PythonJsonWriter w, Literal literal)
    {
        w.StartObject();
        switch (literal)
        {
            case BoolLiteral b:
                WriteWrapped(w, "the_bool", "the_bool", b.Value ? "true" : "false");
                break;
            case ListLiteral list:
                w.Key("the_list");
                w.StartObject();
                w.Key("element");
                w.StartArray();
                foreach (Expression element in list.Elements)
                {
                    WriteExpression(w, element);
                }

                w.EndArray();
                w.EndObject();
                break;
            case NullLiteral:
                WriteWrapped(w, "the_null", "the_null", "null");
                break;
            case NumberLiteral number:
                WriteWrapped(w, "the_number", "number", number.Number);
                break;
            case PredicateLiteral predicate:
                WriteWrapped(w, "the_predicate", "predicate_name", predicate.PredicateName);
                break;
            case StringLiteral text:
                WriteWrapped(w, "the_string", "the_string", text.Value);
                break;
            default:
                throw new InvalidOperationException($"Unexpected literal {literal.GetType().Name}.");
        }

        w.EndObject();
    }

    private static void WriteWrapped(PythonJsonWriter w, string outer, string inner, string value)
    {
        w.Key(outer);
        w.StartObject();
        w.Key(inner);
        w.String(value);
        w.EndObject();
    }

    // Keys sort as: conjunction, disjunction, inclusion, predicate, unification.
    private static void WriteProposition(PythonJsonWriter w, Proposition proposition)
    {
        w.StartObject();
        switch (proposition)
        {
            case ConjunctionProposition conjunction:
                WritePropositions(w, "conjunction", "conjunct", conjunction.Conjuncts);
                break;
            case DisjunctionProposition disjunction:
                WritePropositions(w, "disjunction", "disjunct", disjunction.Disjuncts);
                break;
            case InclusionProposition inclusion:
                w.Key("inclusion");
                w.StartObject();
                w.Key("element");
                WriteExpression(w, inclusion.Element);
                w.Key("list");
                WriteExpression(w, inclusion.List);
                w.EndObject();
                break;
            case PredicateProposition predicate:
                w.Key("predicate");
                WriteCall(w, predicate.Call);
                break;
            case UnificationProposition unification:
                w.Key("unification");
                w.StartObject();
                w.Key("left_hand_side");
                WriteExpression(w, unification.Left);
                w.Key("right_hand_side");
                WriteExpression(w, unification.Right);
                w.EndObject();
                break;
            default:
                throw new InvalidOperationException($"Unexpected proposition {proposition.GetType().Name}.");
        }

        w.EndObject();
    }

    private static void WritePropositions(
        PythonJsonWriter w, string outer, string inner, System.Collections.Immutable.ImmutableArray<Proposition> propositions)
    {
        w.Key(outer);
        w.StartObject();
        w.Key(inner);
        w.StartArray();
        foreach (Proposition proposition in propositions)
        {
            WriteProposition(w, proposition);
        }

        w.EndArray();
        w.EndObject();
    }
}

/// <summary>
/// Python's <c>json.dumps(..., sort_keys=True, indent=' ')</c> output format; the caller writes keys in sorted
/// order.
/// </summary>
internal sealed class PythonJsonWriter
{
    private readonly StringBuilder builder = new StringBuilder();
    private readonly List<bool> containerHasItems = [];
    private bool afterKey;

    public void StartObject() => Open('{');

    public void EndObject() => Close('}');

    public void StartArray() => Open('[');

    public void EndArray() => Close(']');

    public void Key(string key)
    {
        NextItem();
        WriteString(key);
        builder.Append(": ");
        afterKey = true;
    }

    public void String(ReadOnlySpan<char> value)
    {
        BeforeValue();
        WriteString(value);
    }

    public void Number(int value)
    {
        BeforeValue();
        builder.Append(value.ToString(CultureInfo.InvariantCulture));
    }

    public void True()
    {
        BeforeValue();
        builder.Append("true");
    }

    public override string ToString() => builder.ToString();

    private void Open(char bracket)
    {
        BeforeValue();
        builder.Append(bracket);
        containerHasItems.Add(false);
    }

    private void Close(char bracket)
    {
        bool hadItems = containerHasItems[^1];
        containerHasItems.RemoveAt(containerHasItems.Count - 1);
        if (hadItems)
        {
            builder.Append('\n').Append(' ', containerHasItems.Count);
        }

        builder.Append(bracket);
    }

    private void BeforeValue()
    {
        if (afterKey)
        {
            afterKey = false;
        }
        else if (containerHasItems.Count > 0)
        {
            NextItem();
        }
    }

    private void NextItem()
    {
        builder.Append(containerHasItems[^1] ? ",\n" : "\n");
        containerHasItems[^1] = true;
        builder.Append(' ', containerHasItems.Count);
    }

    // Printable ASCII except '"' and '\': written as is.
    private static readonly System.Buffers.SearchValues<char> Plain = System.Buffers.SearchValues.Create(
        " !#$%&'()*+,-./0123456789:;<=>?@ABCDEFGHIJKLMNOPQRSTUVWXYZ[]^_`abcdefghijklmnopqrstuvwxyz{|}~");

    // ensure_ascii: printable ASCII except '"' and '\' as is, short escapes for the usual controls, \uXXXX else.
    private void WriteString(ReadOnlySpan<char> value)
    {
        builder.Append('"');
        while (!value.IsEmpty)
        {
            int run = value.IndexOfAnyExcept(Plain);
            if (run < 0)
            {
                builder.Append(value);
                break;
            }

            builder.Append(value[..run]);
            char c = value[run];
            value = value[(run + 1)..];
            switch (c)
            {
                case '"':
                    builder.Append("\\\"");
                    break;
                case '\\':
                    builder.Append("\\\\");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\r':
                    builder.Append("\\r");
                    break;
                case '\t':
                    builder.Append("\\t");
                    break;
                case '\b':
                    builder.Append("\\b");
                    break;
                case '\f':
                    builder.Append("\\f");
                    break;
                default:
                    builder.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    break;
            }
        }

        builder.Append('"');
    }
}
