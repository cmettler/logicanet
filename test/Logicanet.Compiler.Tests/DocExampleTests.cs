using System.Text.Json;
using System.Text.RegularExpressions;
using Logicanet.Compiler.Algebra;
using Logicanet.Compiler.Core;
using Logicanet.Compiler.Model;
using Logicanet.Compiler.Sql;
using Logicanet.Compiler.Types;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Tests;

/// <summary>
/// The examples of the user guides run (<c>docs/recursion.md</c>, <c>docs/duckdb-functions.md</c>): each
/// <c>```logica</c> block whose first line is <c># goal: P</c> is compiled and run on DuckDB 2.0.1, its rows (sorted,
/// cells as DuckDB's JSON, joined by <c> | </c>) equal to the <c>```text</c> block after it; a block whose first line is
/// <c># error</c> must fail to compile (goal <c>Test</c>) with a message that contains the text block. Lines <c># setup: SQL</c> after the
/// first run in the database before the program is compiled, which is compiled for that database's functions. Where
/// the plan fits one statement it is run that way too.
/// </summary>
public sealed partial class DocExampleTests
{
    private static readonly string[] Documents = ["recursion.md", "duckdb-functions.md"];

    public static TheoryData<string, int> Examples()
    {
        var data = new TheoryData<string, int>();
        foreach (string document in Documents)
        {
            for (int i = 0; i < Parse(document).Count; i++)
            {
                data.Add(document, i);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Examples))]
    public void TheExampleIsRight(string document, int index)
    {
        var (header, program, expected) = Parse(document)[index];
        var setup = program.Split('\n').TakeWhile(static l => l.StartsWith("# setup: ", StringComparison.Ordinal)).Select(static l => l[9..]).ToList();
        using var host = new DuckDbHost();
        setup.ForEach(host.Execute);
        DuckDbCatalog catalog = DuckDbCatalog.FromRows(host.FunctionRows(DuckDbCatalogTests.Rows));
        ExecutionPlan plan;
        try
        {
            ProgramModel model = ProgramModel.Build(CoreLowering.Lower(LogicaParser.ParseFile("@Engine(\"duckdb\");\n" + program).Rules), null, catalog);
            string goal = header.StartsWith("# goal: ", StringComparison.Ordinal) ? header[8..].Trim() : "Test";
            ProgramTypes types = ProgramTypes.Infer(model);
            plan = new SqlCompiler(model, types, new ProgramAlgebra(model, types), Materialization.Temporary).Compile(goal);
            if (plan.Error is { } error)
            {
                throw error;
            }
        }
        catch (LogicaCompileException e) when (header == "# error")
        {
            Assert.Contains(expected.Trim(), e.Message, StringComparison.Ordinal);
            return;
        }

        Assert.StartsWith("# goal: ", header, StringComparison.Ordinal);
        string want = string.Join('\n', expected.Split('\n').Select(static l => l.TrimEnd()).Where(static l => l.Length > 0));
        PlanRunner.Run(plan, host);
        Assert.Equal(want, Rows(host, SqlPrinter.Print(plan.Result!)));

        if (!plan.IsSingleStatement && OneStatement.Fits(plan))
        {
            string sql;
            using (var probe = new DuckDbHost())
            {
                setup.ForEach(probe.Execute);
                sql = OneStatement.Lower(plan, OneStatement.ProbeTypes(plan, probe.Execute, probe.Describe)!);
            }

            using var fresh = new DuckDbHost();
            setup.ForEach(fresh.Execute);
            Assert.Equal(want, Rows(fresh, sql));
        }
    }

    private static string Rows(DuckDbHost host, string sql)
    {
        var (_, _, rows) = host.Query(sql);
        return string.Join('\n', rows.Select(static r => string.Join(" | ", r.Select(static c => c.ValueKind == JsonValueKind.Undefined ? "null" : c.GetRawText()))).Order(StringComparer.Ordinal));
    }

    private static List<(string Header, string Program, string Expected)> Parse(string document)
    {
        string text = File.ReadAllText(Path.Combine(Corpus.RepositoryRoot, "docs", document)).Replace("\r\n", "\n", StringComparison.Ordinal);
        var examples = new List<(string, string, string)>();
        foreach (Match match in Example().Matches(text))
        {
            string program = match.Groups[1].Value;
            int newline = program.IndexOf('\n', StringComparison.Ordinal);
            examples.Add((program[..newline].Trim(), program[(newline + 1)..], match.Groups[2].Value));
        }

        return examples;
    }

    [GeneratedRegex(@"```logica\n(# (?:goal: \w+|error)\n.*?)```\s*(?:[^`]*?)```text\n(.*?)```", RegexOptions.Singleline)]
    private static partial Regex Example();
}
