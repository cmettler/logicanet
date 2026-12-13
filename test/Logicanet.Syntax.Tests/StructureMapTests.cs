using System.Globalization;
using System.Text;
using Logicanet.Syntax.Internal;

namespace Logicanet.Syntax.Tests;

/// <summary>
/// Symmetry of the two splitting paths: for every function, on every span tried, answering from a structure map
/// gives the same result, or the same exception, as re-traversing the span as the reference does.
/// </summary>
public sealed class StructureMapTests
{
    /// <summary>Every separator the parser splits on, and the fun-mode operators.</summary>
    private static readonly string[] Separators =
    [
        ";", ",", ":", "?", "=", ":-", "|", "=>", "<=>", "==", "~", ".", " in ", "-->", ":=", "else if", "else", "then",
        "distinct", "couldbe", "cantbe", "shouldbe", "limit", "order_by", " as ", " ", "\n", "\t", "||", "&&", "->",
        "<=", ">=", "<", ">", "!=", " is not ", " is ", "++?", "++", "+", "-", "*", "/", "%", "^", "!", "---", "-+-",
        "◇",
    ];

    private static readonly string[] Tokens =
    [
        "a", "b", "Q", "x_1", "Speed_limit", " ", "  ", ",", ":", ":-", "=", "==", "|", "||", "=>", "<=>", "->", "-->",
        "<", ">", "!", "~", ".", "?", "+", "++", "++?", "-", "*", "/", "%", "^", " in ", " is ", " is not ", "else if",
        "else", "then", "if ", "distinct", "limit", "order_by", "couldbe", "\n", "\t", "◇", "é", "\U0001F600",
    ];

    [Theory]
    [InlineData("Q(x) :- T(x), y == a * -b")]
    [InlineData("Q(\"a;b\", 'c\\'d', `e f`) :- \"\"\"g\"h\"\"\" == x")]
    [InlineData("\"\"\"\"\"\" + '' + \"\"")]
    [InlineData("'\\(' + x")]
    [InlineData("a/* x */b")]
    [InlineData("a//* x */*b")]
    [InlineData("x == \"a\nb\"")]
    [InlineData("F(x)) + G(y")]
    [InlineData("a===b +++ c ||| d")]
    [InlineData("Speed_limit(x) limit(10) order_by(x) distinct")]
    [InlineData("if a then b else if c then d else e")]
    [InlineData("Foo{bar}(x) + `a.b`(y) + {a: (1, [2])}[0]")]
    [InlineData("((((a))))")]
    [InlineData("(a)(b)")]
    [InlineData("x # comment\n, y")]
    public void AgreesOnEverySpanOf(string text) => Assert.Equal(0, Compare(text, AllSpans(text.Length), Separators).Failures);

    [Fact]
    public void AgreesOnGeneratedTexts()
    {
        var random = new Random(20261213);
        var total = new Stats();
        for (int t = 0; t < 600; t++)
        {
            string text = Generate(random);
            IEnumerable<(int, int)> spans = text.Length <= 20 ? AllSpans(text.Length) : RandomSpans(random, text, 150);
            total += Compare(text, spans, SeparatorsFor(text, random));
        }

        Report("generated texts", total);
        Assert.Equal(0, total.Failures);
        // Not vacuous: many texts have maps, and many spans in them are answered from the map.
        Assert.True(total.Mapped > 200, $"only {total.Mapped} of 600 texts have a map");
        Assert.True(total.Regular > 10_000, $"only {total.Regular} of {total.Spans} spans were answered from a map");
    }

    [Fact]
    public void AgreesOnCorpusStatements()
    {
        var corpora = new[] { ReferenceCorpus.Load("parse"), ReferenceCorpus.Load("quirks") };
        Assert.All(corpora, c => Assert.NotNull(c));
        var random = new Random(13);
        var total = new Stats();
        foreach (ReferenceCorpus corpus in corpora!)
        {
            foreach (string path in corpus!.Outcomes.Keys.Order(StringComparer.Ordinal))
            {
                foreach (string statement in Statements(Path.Combine(corpus.SourceRoot, path)))
                {
                    total += Compare(statement, RandomSpans(random, statement, 16), SeparatorsFor(statement, random));
                }
            }
        }

        Report("corpus statements", total);
        Assert.Equal(0, total.Failures);
        Assert.True(total.Mapped > 3000, $"only {total.Mapped} statements have a map");
        Assert.True(total.Regular * 2 > total.Spans, $"only {total.Regular} of {total.Spans} spans were answered from a map");
    }

    // The comment-free statements of a file, as the parser sees them.
    private static IEnumerable<string> Statements(string path)
    {
        string text;
        try
        {
            text = Splitting.RemoveComments(new SourceSpan(PhysicalFileSystem.ReadLikePython(path)));
        }
        catch (LogicaParseException)
        {
            return [];
        }

        return Splitting.Split(new SourceSpan(text), ";").Where(static s => !s.IsEmpty).Select(static s => s.ToString());
    }

    private static Stats Compare(string text, IEnumerable<(int A, int B)> spans, string[] separators)
    {
        var stats = new Stats();
        var splitter = new Splitter(minimumMappedLength: 0);
        StructureMap? map = StructureMap.TryBuild(text);
        stats.Texts = 1;
        stats.Mapped = map is null ? 0 : 1;
        var failures = new StringBuilder();
        try
        {
            foreach ((int a, int b) in spans)
            {
                stats.Spans++;
                if (map?.IsRegular(a, b) == true)
                {
                    stats.Regular++;
                }

                var s = new SourceSpan(text, a, b - a);
                Same(failures, text, s, "IsWhole", () => Splitting.IsWhole(s).ToString(), () => splitter.IsWhole(s).ToString());
                Same(failures, text, s, "Strip", () => Describe(Splitting.Strip(s)), () => Describe(splitter.Strip(s)));
                Same(failures, text, s, "HeadCallEnd", () => Splitting.HeadCallEnd(s).ToString(CultureInfo.InvariantCulture),
                    () => splitter.HeadCallEnd(s).ToString(CultureInfo.InvariantCulture));
                foreach (char opening in "([{")
                {
                    Same(failures, text, s, $"CallOpenIndex {opening}",
                        () => Splitting.CallOpenIndex(s, opening).ToString(CultureInfo.InvariantCulture),
                        () => splitter.CallOpenIndex(s, opening).ToString(CultureInfo.InvariantCulture));
                }

                Same(failures, text, s, "SplitOnWhitespace", () => Describe(ReferenceSplitOnWhitespace(s)),
                    () => Describe(splitter.SplitOnWhitespace(s)));
                foreach (string separator in (ReadOnlySpan<string>)["=", ":-", ":", "else"])
                {
                    Same(failures, text, s, $"SplitInTwo {separator}", () => Describe(Splitting.SplitInTwo(s, separator)),
                        () => Describe(splitter.SplitInTwo(s, separator)));
                    Same(failures, text, s, $"SplitInOneOrTwo {separator}", () => ReferenceSplitInOneOrTwo(s, separator),
                        () => splitter.SplitInOneOrTwo(s, separator, out SourceSpan first, out SourceSpan second)
                            ? $"two {Describe(first)} {Describe(second)}"
                            : "one");
                }

                foreach (string separator in separators)
                {
                    Same(failures, text, s, $"SplitRaw {Escape(separator)}",
                        () => Describe(Splitting.SplitRaw(s, separator)), () => Describe(splitter.SplitRaw(s, separator)));
                    Same(failures, text, s, $"SplitCount {Escape(separator)}",
                        () => $"{Splitting.SplitRawCore(s, separator, null, out int last)} {last}",
                        () => $"{splitter.SplitCount(s, separator, out int last)} {last}");
                }

                if (failures.Length > 0)
                {
                    break;
                }
            }
        }
        finally
        {
            splitter.Clear();
            map?.Release();
        }

        Assert.True(failures.Length == 0, failures.ToString());
        return stats;
    }

    private static void Same(StringBuilder failures, string text, SourceSpan s, string what, Func<string> slow, Func<string> fast)
    {
        string expected = Outcome(slow);
        string actual = Outcome(fast);
        if (expected != actual && failures.Length < 4000)
        {
            failures.Append(CultureInfo.InvariantCulture,
                $"{what} on [{s.Start}, {s.End}) of \"{Escape(text)}\":\n  traversal: {expected}\n  map:       {actual}\n");
        }
    }

    private static string Outcome(Func<string> f)
    {
        try
        {
            return f();
        }
        catch (LogicaParseException e)
        {
            return $"throws {e.ReferenceCrash} '{e.RawMessage}' at [{e.Location.Start}, {e.Location.End}) of \"{Escape(e.Location.Heritage)}\"";
        }
    }

    private static string Describe(SourceSpan s) => $"[{s.Start}, {s.End})";

    private static string Describe((SourceSpan First, SourceSpan Second) parts) => $"{Describe(parts.First)} {Describe(parts.Second)}";

    // The reference's SplitInOneOrTwo, written from its Split.
    private static string ReferenceSplitInOneOrTwo(SourceSpan s, string separator)
    {
        List<SourceSpan> parts = Splitting.Split(s, separator);
        return parts.Count switch
        {
            1 => "one",
            2 => $"two {Describe(parts[0])} {Describe(parts[1])}",
            _ => throw Splitting.NotInOneOrTwo(s, separator),
        };
    }

    // The reference's SplitOnWhitespace: split the whole list on ' ', then on '\n', then on '\t'; drop empty parts.
    private static List<SourceSpan> ReferenceSplitOnWhitespace(SourceSpan s)
    {
        List<SourceSpan> parts = [s];
        foreach (string separator in (ReadOnlySpan<string>)[" ", "\n", "\t"])
        {
            parts = [.. parts.SelectMany(part => Splitting.Split(part, separator))];
        }

        return [.. parts.Where(static part => !part.IsEmpty)];
    }

    private static string Describe(List<SourceSpan> parts) => string.Join(" ", parts.Select(Describe));

    private static string Escape(string text) =>
        text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal)
            .Replace("\t", "\\t", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);

    private static IEnumerable<(int, int)> AllSpans(int n)
    {
        for (int a = 0; a <= n; a++)
        {
            for (int b = a; b <= n; b++)
            {
                yield return (a, b);
            }
        }
    }

    // The whole text, and spans with ends drawn mostly from positions next to structural characters and
    // separators, where the parser cuts.
    private static List<(int, int)> RandomSpans(Random random, string text, int count)
    {
        var cuts = new List<int> { 0, text.Length };
        for (int i = 0; i < text.Length; i++)
        {
            if ("()[]{}\"'`,:;=| .".Contains(text[i], StringComparison.Ordinal))
            {
                cuts.Add(i);
                cuts.Add(i + 1);
            }
        }

        var spans = new List<(int, int)> { (0, text.Length) };
        for (int k = 0; k < count; k++)
        {
            int x = random.Next(4) == 0 ? random.Next(text.Length + 1) : cuts[random.Next(cuts.Count)];
            int y = random.Next(4) == 0 ? random.Next(text.Length + 1) : cuts[random.Next(cuts.Count)];
            spans.Add((Math.Min(x, y), Math.Max(x, y)));
        }

        return spans;
    }

    // Separators that occur in the text, plus two that may not (a split must still fail on unmatched brackets).
    private static string[] SeparatorsFor(string text, Random random) =>
        [.. Separators.Where(s => text.Contains(s, StringComparison.Ordinal)).Append(";").Append(Separators[random.Next(Separators.Length)]).Distinct()];

    // Mostly well-formed Logica-like text: nested groups, all four kinds of strings, escapes; then, for a fifth of the
    // texts, mutations that unbalance brackets, cut strings and form comments.
    private static string Generate(Random random)
    {
        var builder = new StringBuilder();
        Sequence(builder, random, 0);
        if (random.Next(5) == 0)
        {
            for (int m = random.Next(1, 3); m > 0 && builder.Length > 0; m--)
            {
                int at = random.Next(builder.Length);
                if (random.Next(2) == 0)
                {
                    builder.Remove(at, 1);
                }
                else
                {
                    builder.Insert(at, "()[]{}\"'`\\#/*\n"[random.Next(14)]);
                }
            }
        }

        return builder.ToString();
    }

    private static void Sequence(StringBuilder builder, Random random, int depth)
    {
        for (int k = random.Next(depth == 0 ? 2 : 0, 6); k > 0; k--)
        {
            Item(builder, random, depth);
        }
    }

    private static void Item(StringBuilder builder, Random random, int depth)
    {
        int r = random.Next(100);
        if (depth < 4 && r < 25)
        {
            int kind = random.Next(3);
            builder.Append("([{"[kind]);
            Sequence(builder, random, depth + 1);
            builder.Append(")]}"[kind]);
        }
        else if (r < 32)
        {
            builder.Append('"').Append(Word(random, "ab ,()=#'`")).Append('"');
        }
        else if (r < 37)
        {
            builder.Append('\'').Append(Word(random, "ab ,(=\"")).Append(random.Next(3) == 0 ? "\\'" : "").Append(random.Next(4) == 0 ? "\\\\" : "").Append('\'');
        }
        else if (r < 40)
        {
            builder.Append('`').Append(Word(random, "a.b- (\"")).Append('`');
        }
        else if (r < 43)
        {
            builder.Append("\"\"\"").Append(Word(random, "ab\"\n(,")).Append("\"\"\"");
        }
        else
        {
            builder.Append(Tokens[random.Next(Tokens.Length)]);
        }
    }

    private static string Word(Random random, string alphabet)
    {
        var builder = new StringBuilder();
        for (int k = random.Next(5); k > 0; k--)
        {
            builder.Append(alphabet[random.Next(alphabet.Length)]);
        }

        return builder.ToString();
    }

    private static void Report(string what, Stats stats) =>
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"{what}: {stats.Texts} texts, {stats.Mapped} with a map; {stats.Spans} spans, {stats.Regular} answered from a map");

    private struct Stats
    {
        public int Texts;
        public int Failures;
        public int Mapped;
        public int Spans;
        public int Regular;

        public static Stats operator +(Stats x, Stats y) => new Stats
        {
            Texts = x.Texts + y.Texts,
            Failures = x.Failures + y.Failures,
            Mapped = x.Mapped + y.Mapped,
            Spans = x.Spans + y.Spans,
            Regular = x.Regular + y.Regular,
        };
    }
}
