namespace Logicanet.Syntax.Tests;

/// <summary>
/// The grammar parser against the faithful one on generated rules (<see cref="ProgramGenerator"/>): where the
/// faithful parser accepts a rule, the grammar parser gives the same tree; where it rejects one, the grammar parser
/// rejects it too unless the rule uses a form the grammar parser accepts on purpose.
/// </summary>
public sealed class GrammarDifferentialTests
{
    [Theory]
    [InlineData(20261215)]
    [InlineData(7)]
    public void GeneratedRulesParseAlike(int seed)
    {
        var generator = new ProgramGenerator(seed);
        int accepted = 0;
        int extended = 0;
        var failures = new List<string>();
        for (int i = 0; i < 4000; i++)
        {
            ProgramGenerator.Rule rule = generator.Next();
            string program = rule.Text + ";";
            string? faithful = Parse(program, ParserKind.Faithful, out LogicaParseException? faithfulError);
            string? grammar = Parse(program, ParserKind.Grammar, out LogicaParseException? grammarError);
            if (faithful is not null)
            {
                accepted++;
                if (grammar is null)
                {
                    failures.Add($"rejected: {rule.Text}\n  {grammarError!.Message}");
                }
                else if (!string.Equals(faithful, grammar, StringComparison.Ordinal))
                {
                    failures.Add($"different tree: {rule.Text}\n{ReferenceCorpus.FirstDifference(faithful, grammar)}");
                }
            }
            else if (grammar is not null)
            {
                if (rule.Extension is null)
                {
                    failures.Add($"accepted beyond the reference: {rule.Text}\n  faithful: {faithfulError!.Message}");
                }
                else
                {
                    extended++;
                }
            }
        }

        if (failures.Count > 0)
        {
            string saved = Path.Combine(ReferenceCorpus.RepositoryRoot, "artifacts", "actual", $"grammar-differences-{seed}.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(saved)!);
            File.WriteAllLines(saved, failures);
        }

        Assert.True(failures.Count == 0, $"{failures.Count} rules (all saved under artifacts/actual):\n" + string.Join("\n", failures.Take(8)));
        Assert.True(accepted > 2500, $"Only {accepted} of 4000 generated rules parse: the comparison is too thin.");
        Assert.True(extended > 50, $"Only {extended} generated rules use a form beyond the reference.");
    }

    private static string? Parse(string program, ParserKind parser, out LogicaParseException? error)
    {
        try
        {
            error = null;
            return AstJsonWriter.Write(LogicaParser.ParseFile(program, new ParseOptions { Parser = parser }).Rules);
        }
        catch (LogicaParseException e)
        {
            error = e;
            return null;
        }
    }
}
