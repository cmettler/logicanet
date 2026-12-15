using System.Text;

namespace Logicanet.Syntax.Tests;

/// <summary>
/// Random Logica rules for comparing the two parsers. Written as people write Logica: spaces around binary
/// operators, none between a name and its parenthesis, a unary minus after a looser operator only. Some rules carry
/// one of the forms the grammar parser accepts beyond the reference (<see cref="Rule.Extension"/>).
/// </summary>
internal sealed class ProgramGenerator(int seed)
{
    private static readonly string[] Variables = ["x", "y", "z", "a", "b", "n", "w_1"];
    private static readonly string[] Predicates = ["P", "Q", "T", "R", "Foo", "Bar_2"];
    private static readonly string[] Numbers = ["0", "1", "2", "42", "2.5", "1e3", ".5", "1_000", "-3", "inf"];
    private static readonly string[] Strings = ["\"a\"", "\"two words\"", "'it\\'s'", "\"\"", "\"\"\"raw\"\"\""];
    private static readonly string[] Fields = ["f", "g", "col", "logica_x"];

    // The binary operators of the expression list, with the comparisons used in propositions.
    private static readonly string[] Binary = ["->", "<=", ">=", "<", ">", "!=", "in", "is", "is not", "++", "+", "-", "*", "/", "%", "^"];
    private static readonly string[] Comparisons = ["<", ">", "<=", ">=", "!="];
    private static readonly string[] AggregationOperators = ["Max", "Min", "Sum", "List", "Set", "Count", "ArgMax", "+", "++"];

    private readonly Random random = new Random(seed);

    /// <summary>A generated rule.</summary>
    /// <param name="Text">The statement.</param>
    /// <param name="Extension">Which form beyond the reference it uses, or null for none.</param>
    public sealed record Rule(string Text, string? Extension);

    private string? extension;

    public Rule Next()
    {
        extension = null;
        var text = new StringBuilder();
        bool distinct = Chance(0.3);
        bool aggregatingValue = Chance(0.15);
        text.Append(Pick(Predicates));
        if (Chance(0.02))
        {
            text.Append(' ');
            Mark("space before (");
        }

        text.Append('(').Append(HeadArguments(distinct || aggregatingValue)).Append(')');
        if (aggregatingValue)
        {
            text.Append(' ').Append(Pick(AggregationOperators)).Append("= ").Append(Value(2));
        }
        else if (Chance(0.25))
        {
            text.Append(" = ").Append(Value(2));
        }

        List<string> denotations = [];
        if (distinct)
        {
            denotations.Add("distinct");
        }

        if (Chance(0.05))
        {
            denotations.Add("order_by(" + Pick(Variables) + ")");
        }

        if (Chance(0.05))
        {
            denotations.Add("limit(" + random.Next(1, 9) + ")");
        }

        if (denotations.Count > 1 && Chance(0.3))
        {
            denotations.Reverse();
            Mark("denotations in any order");
        }

        foreach (string denotation in denotations)
        {
            text.Append(' ').Append(denotation);
        }

        if (Chance(0.85))
        {
            text.Append(" :- ").Append(Body(3));
        }

        return new Rule(text.ToString(), extension);
    }

    private string HeadArguments(bool distinct)
    {
        var arguments = new List<string>();
        int positional = random.Next(0, 3);
        for (int i = 0; i < positional; i++)
        {
            arguments.Add(Positional(2));
        }

        int named = random.Next(0, 3);
        for (int i = 0; i < named; i++)
        {
            string field = Fields[i];
            arguments.Add(random.Next(4) switch
            {
                0 => field + ":",
                1 when distinct => field + "? " + Pick(AggregationOperators) + "= " + Value(2),
                _ => field + ": " + Expression(2),
            });
        }

        return string.Join(", ", arguments);
    }

    private string Body(int depth)
    {
        int count = random.Next(1, depth > 1 ? 4 : 2);
        var conjuncts = new List<string>();
        for (int i = 0; i < count; i++)
        {
            conjuncts.Add(Proposition(depth));
        }

        return string.Join(", ", conjuncts);
    }

    private string Proposition(int depth)
    {
        switch (random.Next(depth > 1 ? 12 : 6))
        {
            case 0 or 1:
                return Call(depth);
            case 2:
                return Expression(depth) + " " + Pick(Comparisons) + " " + Expression(depth);
            case 3:
                return Pick(Variables) + " == " + Expression(depth);
            case 4:
                return Pick(Variables) + " in " + (Chance(0.5) ? List(depth) : Pick(Variables));
            case 5:
                return "~" + Call(depth);
            case 6:
                return "~(" + Body(depth - 1) + ")";
            case 7:
                return "(" + Body(depth - 1) + " | " + Body(depth - 1) + ")";
            case 8:
                // The reference wants one '=' in the whole proposition.
                string value;
                do
                {
                    value = Chance(0.5) ? "(" + Expression(depth - 1) + " :- " + Body(depth - 1) + ")" : Expression(depth - 1);
                }
                while (value.Contains('='));

                return Pick(Variables) + " " + Pick(AggregationOperators) + "= " + value;
            case 9:
                return "(" + Call(depth) + " => " + Call(depth) + ")";
            case 10:
                return Expression(depth - 1) + (Chance(0.5) ? " && " : " || ") + Expression(depth - 1);
            default:
                if (Chance(0.05))
                {
                    Mark("in without spaces");
                    return Pick(Variables) + " in" + List(depth);
                }

                return Expression(depth) + " " + Pick(Comparisons) + " " + Expression(depth);
        }
    }

    private string Call(int depth)
    {
        int count = random.Next(0, 4);
        var arguments = new List<string>();
        bool named = false;
        for (int i = 0; i < count; i++)
        {
            if (named || Chance(0.25))
            {
                named = true;
                arguments.Add(Fields[i] + (Chance(0.3) ? ":" : ": " + Expression(depth - 1)));
            }
            else
            {
                arguments.Add(Positional(depth - 1));
            }
        }

        if (Chance(0.05) && count > 0)
        {
            arguments.Add(".." + Pick(Variables));
        }

        return Pick(Predicates) + "(" + string.Join(", ", arguments) + ")";
    }

    private string List(int depth)
    {
        int count = random.Next(0, 4);
        var elements = new List<string>();
        for (int i = 0; i < count; i++)
        {
            elements.Add(Expression(depth - 1));
        }

        return "[" + string.Join(", ", elements) + "]";
    }

    private string Expression(int depth)
    {
        string left = Term(depth);
        int operators = depth > 0 ? random.Next(0, 3) : 0;
        for (int i = 0; i < operators; i++)
        {
            string op = Pick(Binary);
            string right = Term(depth - 1);
            if (right.StartsWith('-') && op is "-" or "*" or "/" or "%" or "^")
            {
                // A unary minus right after '-', '*', '/', '%' or '^': the reference splits on that minus.
                if (Chance(0.85))
                {
                    right = "(" + right + ")";
                }
                else
                {
                    Mark("unary minus after a tighter operator");
                }
            }

            left = left + " " + op + " " + right;
        }

        return left;
    }

    private string Term(int depth)
    {
        if (depth <= 0)
        {
            return random.Next(3) switch { 0 => Pick(Numbers), 1 => Pick(Strings), _ => Pick(Variables) };
        }

        switch (random.Next(19))
        {
            case 0 or 1 or 2:
                return Pick(Variables);
            case 3:
                return Pick(Numbers);
            case 4:
                return Pick(Strings);
            case 5:
                return Call(depth);
            case 6:
                return List(depth);
            case 7:
                return "{" + string.Join(", ", Enumerable.Range(0, random.Next(0, 3)).Select(i => Fields[i] + ": " + Expression(depth - 1))) + "}";
            case 8:
                return "-" + Operand(depth - 1);
            case 9:
                return "!" + Operand(depth - 1);
            case 10:
                return Pick(Variables) + "." + Pick(Fields);
            case 11:
                return Pick(Variables) + "[" + random.Next(3) + "]";
            case 12:
                return "(" + Expression(depth - 1) + ")";
            case 13:
                if (Chance(0.05))
                {
                    Mark("nested if in a then branch");
                    return "(if " + Expression(depth - 1) + " then if " + Expression(depth - 1) + " then " + Expression(depth - 1)
                        + " else " + Expression(depth - 1) + " else " + Expression(depth - 1) + ")";
                }

                return "(if " + Expression(depth - 1) + " then " + Expression(depth - 1) + " else if " + Expression(depth - 1)
                    + " then " + Expression(depth - 1) + " else " + Expression(depth - 1) + ")";
            case 14:
                return "(combine " + Pick(AggregationOperators) + "= " + Value(depth - 1) + " :- " + Body(depth - 1) + ")";
            case 15:
                return Pick(["Sum", "Max", "List"]) + "{" + Expression(depth - 1) + " :- " + Body(depth - 1) + "}";
            case 16:
                return Pick(["nil", "true", "false", "null", "Q"]);
            case 17:
                if (Chance(0.05))
                {
                    Mark("subscript of a field");
                    return Pick(Variables) + "." + Pick(Fields) + "[0]";
                }

                return Pick(Variables) + "[" + random.Next(3) + "]." + Pick(Fields);
            default:
                return "(" + Call(depth) + " => " + Call(depth) + ")";
        }
    }

    // A positional argument. Not a parenthesised combine: the reference strips the parentheses and takes the ':' of
    // ':-' for a field name (docs/grammar.md).
    private string Positional(int depth)
    {
        string expression;
        do
        {
            expression = Expression(depth);
        }
        while (expression.TrimStart('(').StartsWith("combine ", StringComparison.Ordinal));

        return expression;
    }

    // The operand of a prefix operator: parenthesised when it starts with another prefix operator. Not a combine:
    // -(combine ...) is a call of '-' whose argument has a ':-'.
    private string Operand(int depth)
    {
        string term;
        do
        {
            term = Term(depth);
        }
        while (term.StartsWith("(combine ", StringComparison.Ordinal));

        return term.StartsWith('-') || term.StartsWith('!') ? "(" + term + ")" : term;
    }

    // The value after 'Op=' or '=': in parentheses when it has an '=' of its own, which the reference would count.
    private string Value(int depth)
    {
        string expression = Expression(depth);
        return expression.Contains('=') ? "(" + expression + ")" : expression;
    }

    private void Mark(string form) => extension ??= form;

    private bool Chance(double p) => random.NextDouble() < p;

    private string Pick(string[] items) => items[random.Next(items.Length)];
}
