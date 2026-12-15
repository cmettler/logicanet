namespace Logicanet.Syntax.Tests;

/// <summary>
/// The grammar parser (<see cref="ParserKind.Grammar"/>) against the faithful one on every program of both corpora
/// and the quirk corpus: where the faithful parser accepts a file, the grammar parser gives the same tree, byte for
/// byte as JSON; where it rejects one, the grammar parser rejects it too, unless the file is one of the cases the
/// grammar parser accepts on purpose (<c>docs/grammar.md</c>).
/// </summary>
public sealed class GrammarParserTests
{
    private const string Missing = "(reference output missing)";
    private static readonly Lazy<ReferenceCorpus?> Logica = new Lazy<ReferenceCorpus?>(() => ReferenceCorpus.Load("parse"));
    private static readonly Lazy<ReferenceCorpus?> Quirks = new Lazy<ReferenceCorpus?>(() => ReferenceCorpus.Load("quirks"));

    public static TheoryData<string> LogicaFiles() => Files(Logica.Value);

    public static TheoryData<string> QuirkFiles() => Files(Quirks.Value);

    [Theory]
    [MemberData(nameof(LogicaFiles))]
    public void GivesTheFaithfulTrees(string path)
    {
        Assert.True(path != Missing && Logica.Value is not null, ReferenceCorpus.Instructions("parse"));
        Check(Logica.Value!, path);
    }

    [Theory]
    [MemberData(nameof(QuirkFiles))]
    public void GivesTheFaithfulTreesOnTheQuirks(string path)
    {
        Assert.True(path != Missing && Quirks.Value is not null, ReferenceCorpus.Instructions("quirks"));
        Check(Quirks.Value!, path);
    }

    /// <summary>
    /// The programs of the quirk corpus the reference rejects only because it splits text, which the grammar parser
    /// accepts (<c>docs/grammar.md</c>, "What it accepts beyond the reference"): each with the same program as the
    /// reference spells it, and the replacements that turn that spelling's text back into the quirk's.
    /// </summary>
    public static TheoryData<string, string, string[]> Accepted() => new()
    {
        { "name_space_before_paren.l", "Q(x) :- T(x);", ["Q(x) :- T(x)", "Q (x) :- T(x)"] },
        { "op_minus_times.l", "Q(x) :- T(x), y == a * (-b);", ["a * (-b)", "a * -b"] },
        { "op_in_needs_spaces.l", "Q(y) :- y in [1];", ["y in [1]", "y in[1]"] },
        // The reference reads a '?' outside brackets as an aggregated field, parentheses stripped first: its spelling
        // names the fields by their positions.
        { "rec_question_in_positional.l", "Q(0: a ++? b);", ["Q(0: a ++? b)", "Q(a ++? b)", "\"field\": \"0\"", "\"field\": 0"] },
        {
            "lit_bool_null_nil.l",
            "Q(0: true, 1: false, 2: null, 3: nil, 4: ++?, 5: P, 6: Pq_1);",
            [
                "Q(0: true, 1: false, 2: null, 3: nil, 4: ++?, 5: P, 6: Pq_1)", "Q(true, false, null, nil, ++?, P, Pq_1)",
                .. Enumerable.Range(0, 7).SelectMany(i => (string[])[$"\"field\": \"{i}\"", $"\"field\": {i}"]),
            ]
        },
        { "sub_after_array.l", "Q(Element(a.b, 0)) :- T(a);", ["Element(a.b, 0)", "a.b[0]"] },
        { "sub_spaced.l", "Q(r.a) :- T(r);", ["r.a", "r . a"] },
        { "head_denotation_order.l", "Q(x) order_by(x) limit(10) :- T(x);", ["order_by(x) limit(10)", "limit(10) order_by(x)"] },
        { "head_keyword_underscore.l", "SpeedXlimit(x) :- T(x);", ["SpeedXlimit", "Speed_limit"] },
        { "head_keyword_distinct_var.l", "Q(x) = distinctx :- T(distinctx);", ["distinctx", "distinct_x"] },
        { "if_keyword_underscore.l", "Q(y) :- T(a, b, elsexvalue), y == if a then b else elsexvalue;", ["elsexvalue", "else_value"] },
        {
            "if_nested_unparenthesised.l",
            "Q(y) :- T(x), y == if x > 0 then (if x > 1 then 2 else 1) else 0;",
            ["(if x > 1 then 2 else 1)", "if x > 1 then 2 else 1"]
        },
    };

    [Theory]
    [MemberData(nameof(Accepted))]
    public void AcceptsWhatTheReferenceRejectsOnlyBecauseItSplitsText(string quirk, string spelledAsTheReference, string[] replacements)
    {
        ReferenceCorpus corpus = Quirks.Value ?? throw new InvalidOperationException(ReferenceCorpus.Instructions("quirks"));
        Assert.Equal("parsing_exception", corpus.Outcomes[quirk]);
        string? grammar = Parse(corpus, quirk, ParserKind.Grammar, out LogicaParseException? error);
        Assert.True(grammar is not null, error?.Message);
        string expected = AstJsonWriter.Write(LogicaParser.ParseFile(spelledAsTheReference).Rules);
        for (int i = 0; i < replacements.Length; i += 2)
        {
            expected = expected.Replace(replacements[i], replacements[i + 1], StringComparison.Ordinal);
        }

        Assert.Equal(expected, grammar);
    }

    private static readonly HashSet<string> AcceptedQuirks =
        new HashSet<string>(Accepted().Select(row => row.Data.Item1), StringComparer.Ordinal);

    private static TheoryData<string> Files(ReferenceCorpus? corpus) =>
        corpus is null ? [Missing] : new TheoryData<string>(corpus.Outcomes.Keys.Order(StringComparer.Ordinal));

    private static void Check(ReferenceCorpus corpus, string path)
    {
        string? faithful = Parse(corpus, path, ParserKind.Faithful, out LogicaParseException? faithfulError);
        string? grammar = Parse(corpus, path, ParserKind.Grammar, out LogicaParseException? grammarError);
        if (faithful is null && corpus.Name == "quirks" && AcceptedQuirks.Contains(path))
        {
            // Checked by AcceptsWhatTheReferenceRejectsOnlyBecauseItSplitsText.
            return;
        }

        if (faithful is null)
        {
            Assert.True(
                grammar is null,
                $"{path}: the faithful parser rejects it ({faithfulError!.Message}), the grammar parser accepts it.");
            return;
        }

        Assert.True(grammar is not null, $"{path}: the faithful parser accepts it, the grammar parser rejects it: {grammarError?.Message}");
        if (!string.Equals(faithful, grammar, StringComparison.Ordinal))
        {
            string saved = corpus.SaveActual("grammar/" + path, grammar);
            Assert.Fail($"{path}: the grammar parser's tree differs (saved to {saved}).\n" + ReferenceCorpus.FirstDifference(faithful, grammar));
        }
    }

    private static string? Parse(ReferenceCorpus corpus, string path, ParserKind parser, out LogicaParseException? error)
    {
        string source = PhysicalFileSystem.ReadLikePython(Path.Combine(corpus.SourceRoot, path));
        var options = new ParseOptions { ImportRoots = [""], FileSystem = new PhysicalFileSystem(corpus.ImportRoot), Parser = parser };
        try
        {
            error = null;
            return AstJsonWriter.Write(LogicaParser.ParseFile(source, options).Rules);
        }
        catch (LogicaParseException e)
        {
            error = e;
            return null;
        }
    }
}
