namespace Logicanet.Syntax.Tests;

/// <summary>What the grammar parser does beyond giving the faithful parser's trees: where its errors are, the
/// whitespace it does not mind, and the trees where it differs from the reference on purpose (<c>docs/grammar.md</c>).</summary>
public sealed class GrammarParserBehaviourTests
{
    private static readonly ParseOptions Grammar = new ParseOptions { Parser = ParserKind.Grammar };

    [Fact]
    public void AnErrorHasItsLineAndColumn()
    {
        string program = "Q(x) :- T(x);\n# a comment; with a semicolon\nR(y) :- T(y), /* gone */ y == (1 + );\n";
        LogicaParseException e = Assert.Throws<LogicaParseException>(() => LogicaParser.ParseFile(program, Grammar));
        Assert.Equal("main", e.File);
        Assert.Equal(3, e.Line);
        Assert.Equal(36, e.Column);
        Assert.StartsWith("Line 3, column 36: ", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnErrorInAnImportedFileNamesTheFile()
    {
        var files = new MemoryFileSystem { ["lib/util.l"] = "\n\nHelper(x) :- T(x), x ==;\n" };
        var options = new ParseOptions { Parser = ParserKind.Grammar, FileSystem = files };
        LogicaParseException e = Assert.Throws<LogicaParseException>(
            () => LogicaParser.ParseFile("import lib.util.Helper;\nQ(x) :- Helper(x);", options));
        Assert.Equal("lib.util", e.File);
        Assert.Equal(3, e.Line);
        Assert.StartsWith("lib.util, line 3, column ", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnUnclosedBracketIsLocated()
    {
        LogicaParseException e = Assert.Throws<LogicaParseException>(() => LogicaParser.ParseFile("Q(x) :-\n  T(x, (y);", Grammar));
        Assert.Equal((2, 4), (e.Line, e.Column));
    }

    [Fact]
    public void TheFaithfulParsersErrorsKeepTheReferencesWords()
    {
        LogicaParseException e = Assert.Throws<LogicaParseException>(() => LogicaParser.ParseFile("Q(x) :- T(x), x ==;"));
        Assert.Null(e.File);
        Assert.Equal(0, e.Line);
        Assert.Equal("Could not parse expression of a value.", e.Message);
    }

    [Theory]
    [InlineData("Q(y) :- y == (combine\nSum= x :- T(x));", "Q(y) :- y == (combine Sum= x :- T(x));")]
    [InlineData("Q(y) :- T(x), y == (if x > 0 then 1 else\nif x < 0 then -1 else 0);", "Q(y) :- T(x), y == (if x > 0 then 1 else if x < 0 then -1 else 0);")]
    [InlineData("Q(y) :- T(y), y\nin [1, 2];", "Q(y) :- T(y), y in [1, 2];")]
    [InlineData("Q(y) :- T(y), y is\nnull;", "Q(y) :- T(y), y is null;")]
    public void ALineBreakServesAsTheSpaceTheReferenceWants(string program, string spelledAsTheReference)
    {
        Assert.Throws<LogicaParseException>(() => LogicaParser.ParseFile(program));
        Assert.Equal(WithoutText(Faithful(spelledAsTheReference)), WithoutText(Parse(program)));
    }

    [Fact]
    public void ANameGluedToAnOperatorIsNotACall()
    {
        // The reference reads y+F(1) as a call of a predicate named 'y+F'.
        const string program = "Q(x) :- T(y), x == y+F(1);";
        Assert.Contains("\"predicate_name\": \"y+F\"", Faithful(program), StringComparison.Ordinal);
        Assert.Equal(WithoutText(Faithful("Q(x) :- T(y), x == y + F(1);")), WithoutText(Parse(program)));
    }

    [Fact]
    public void AGluedComparisonIsNotAnAggregation()
    {
        // The reference reads a +b!= c as the aggregation 'a +b!= c', operator '+b!'.
        const string program = "Q(a) :- T(a, b, c), a +b!= c;";
        Assert.Contains("\"predicate_name\": \"+b!\"", Faithful(program), StringComparison.Ordinal);
        Assert.Equal(WithoutText(Faithful("Q(a) :- T(a, b, c), a + b != c;")), WithoutText(Parse(program)));
    }

    [Fact]
    public void AParenthesisedCombineIsAPositionalArgument()
    {
        // The reference strips the parentheses, then reads 'combine Sum= x' before the ':' of ':-' as a field name.
        const string program = "Q(s) :- s == F(1, (combine Sum= x :- T(x)));";
        Assert.Contains("\"field\": \"combine Sum= x\"", Faithful(program), StringComparison.Ordinal);
        string tree = Parse(program);
        Assert.Contains("\"combine\":", tree, StringComparison.Ordinal);
        Assert.DoesNotContain("\"field\": \"combine Sum= x\"", tree, StringComparison.Ordinal);
    }

    [Fact]
    public void ParseRuleTakesEitherParser()
    {
        Rule faithful = LogicaParser.ParseRule("Q(x) :- T(x), x > 1");
        Rule grammar = LogicaParser.ParseRule("Q(x) :- T(x), x > 1", parser: ParserKind.Grammar);
        Assert.Equal(AstJsonWriter.Write([faithful]), AstJsonWriter.Write([grammar]));
    }

    private static string Parse(string program) => AstJsonWriter.Write(LogicaParser.ParseFile(program, Grammar).Rules);

    private static string Faithful(string program) => AstJsonWriter.Write(LogicaParser.ParseFile(program).Rules);

    // The tree without its source text: expression_heritage and full_text lines dropped.
    private static string WithoutText(string json) =>
        string.Join('\n', json.Split('\n').Where(line => !line.Contains("\"expression_heritage\":", StringComparison.Ordinal)
            && !line.Contains("\"full_text\":", StringComparison.Ordinal)));

    private sealed class MemoryFileSystem : Dictionary<string, string>, ILogicaFileSystem
    {
        public bool FileExists(string path) => ContainsKey(path);

        public string ReadAllText(string path) => this[path];
    }
}
