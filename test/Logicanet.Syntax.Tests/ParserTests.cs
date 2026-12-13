namespace Logicanet.Syntax.Tests;

/// <summary>The public surface, and where Logicanet deliberately differs from the reference.</summary>
public sealed class ParserTests
{
    [Fact]
    public void FunModeLastsOneParseOnly()
    {
        // The reference keeps fun mode for the rest of the process once any main file enables it.
        ParsedFile fun = LogicaParser.ParseFile("# " + LogicaParser.Incantation + "\nQ(x) :- T(a, b), x == a -+- b;");
        var unification = Assert.IsType<UnificationProposition>(((ConjunctionProposition)fun.Rules[0].Body!).Conjuncts[1]);
        Assert.Equal("-+-", Assert.IsType<CallExpression>(unification.Right).Call.PredicateName);

        Assert.Throws<LogicaParseException>(() => LogicaParser.ParseFile("Q(x) :- T(a, b), x == a -+- b;"));
    }

    [Fact]
    public void ReferenceCrashesAreNamed()
    {
        LogicaParseException e = Assert.Throws<LogicaParseException>(() => LogicaParser.ParseFile("Q(x) order_by(a: 1) :- T(x);"));
        Assert.Equal("TypeError", e.ReferenceCrash);

        e = Assert.Throws<LogicaParseException>(() => LogicaParser.ParseFile("Q(x) :- T(x), y == a * -b;"));
        Assert.Null(e.ReferenceCrash);
        Assert.Equal("Could not parse expression of a value.", e.RawMessage);
    }

    [Fact]
    public void ShowMessageMatchesTheReference()
    {
        // Report 01 §2.5: the reference's exact output for this program.
        LogicaParseException e = Assert.Throws<LogicaParseException>(() => LogicaParser.ParseFile("Q(x) :- T(x), y == a * -b;"));
        Assert.Equal(
            "\u001b[4mParsing\u001b[0m:\nQ(x) :- T(x), y == a *\u001b[1m<EMPTY>\u001b[0m -b\n\n[ \u001b[91mError\u001b[0m ] Could not parse expression of a value.\n",
            e.ShowMessage());
    }

    [Fact]
    public void LongInfixChainsParse()
    {
        // The reference raises RecursionError at about 100 terms.
        string chain = string.Join(" + ", Enumerable.Repeat("a", 200));
        ParsedFile parsed = LogicaParser.ParseFile($"Q(x) :- T(a), x == {chain};");
        Assert.Single(parsed.Rules);
    }

    [Fact]
    public void NestingTooDeepForTheStackIsAParseError()
    {
        // On a small stack the guard trips after a few hundred levels; without it the process would die.
        string nested = string.Concat(Enumerable.Repeat("F(", 5_000)) + "a" + new string(')', 5_000);
        Exception? caught = null;
        var thread = new Thread(
            () =>
            {
                try
                {
                    LogicaParser.ParseFile($"Q(x) :- x == {nested};");
                }
                catch (Exception e)
                {
                    caught = e;
                }
            },
            maxStackSize: 256 * 1024);
        thread.Start();
        thread.Join();
        Assert.Equal("RecursionError", Assert.IsType<LogicaParseException>(caught).ReferenceCrash);
    }

    [Fact]
    public void HeritageIsTheStatementWithoutComments()
    {
        ParsedFile parsed = LogicaParser.ParseFile("# head\nQ(x) :- T(x) /* body */, S(x);\nR(1);");
        SourceSpan fullText = parsed.Rules[0].FullText;
        Assert.Equal("Q(x) :- T(x) , S(x)", fullText.ToString());
        Assert.Equal(fullText.Heritage, fullText.ToString());

        Expression x = ((PredicateProposition)((ConjunctionProposition)parsed.Rules[0].Body!).Conjuncts[1]).Call.Record.FieldValues[0].Expression!;
        SourceSpan heritage = x.Heritage!.Value;
        Assert.Same(fullText.Heritage, heritage.Heritage);
        Assert.Equal(("Q(x) :- T(x) , S(", "x", ")"), heritage.Pieces());
    }

    [Fact]
    public void ParseRuleParsesOneStatementWithoutFileRewrites()
    {
        Rule rule = LogicaParser.ParseRule("Q(x) :- A(x) | B(x)");
        Assert.IsType<DisjunctionProposition>(rule.Body);
    }

    [Fact]
    public void JsonUsesPythonFormatting()
    {
        ParsedFile parsed = LogicaParser.ParseFile("Q([], \"\u00e9\U0001F600\\\");");
        string json = AstJsonWriter.Write(parsed.Rules);
        Assert.Contains("\"element\": []", json, StringComparison.Ordinal);
        Assert.Contains("\"the_string\": \"\\u00e9\\ud83d\\ude00\\\\\"", json, StringComparison.Ordinal);
        Assert.StartsWith("[\n {\n  \"distinct_denoted\"", AstJsonWriter.Write([parsed.Rules[0] with { Denotations = RuleDenotations.Distinct }]), StringComparison.Ordinal);
        Assert.Equal("[]", AstJsonWriter.Write([]));
    }
}
