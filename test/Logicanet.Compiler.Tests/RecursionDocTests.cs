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
/// The examples of <c>docs/recursion.md</c> run: each <c>```logica</c> block whose first line is <c># goal: P</c> is
/// compiled and run on DuckDB 2.0.1, its rows (sorted, cells as DuckDB's JSON, joined by <c> | </c>) equal to the
/// <c>```text</c> block after it; a block whose first line is <c># error</c> must fail to compile with a message that
/// contains the text block. Where the plan fits one statement it is run that way too.
/// </summary>
public sealed partial class RecursionDocTests
{
    public static TheoryData<int> Examples() => new(Enumerable.Range(0, Parse().Count));

    [Theory]
    [MemberData(nameof(Examples))]
    public void TheExampleIsRight(int index)
    {
        var (header, program, expected) = Parse()[index];
        ProgramModel model;
        try
        {
            model = ProgramModel.Build(CoreLowering.Lower(LogicaParser.ParseFile("@Engine(\"duckdb\");\n" + program).Rules));
        }
        catch (LogicaCompileException e) when (header == "# error")
        {
            Assert.Contains(expected.Trim(), e.Message, StringComparison.Ordinal);
            return;
        }

        string goal = header.StartsWith("# goal: ", StringComparison.Ordinal) ? header[8..].Trim() : throw new InvalidOperationException($"Example {index}: {header}");
        ProgramTypes types = ProgramTypes.Infer(model);
        ExecutionPlan plan = new SqlCompiler(model, types, new ProgramAlgebra(model, types), Materialization.Temporary).Compile(goal);
        Assert.True(plan.Error is null, plan.Error?.Message);
        string want = string.Join('\n', expected.Split('\n').Select(static l => l.TrimEnd()).Where(static l => l.Length > 0));
        using (var host = new DuckDbHost())
        {
            PlanRunner.Run(plan, host);
            Assert.Equal(want, Rows(host, SqlPrinter.Print(plan.Result!)));
        }

        if (!plan.IsSingleStatement && OneStatement.Fits(plan))
        {
            string sql;
            using (var probe = new DuckDbHost())
            {
                sql = OneStatement.Lower(plan, OneStatement.ProbeTypes(plan, probe.Execute, probe.Describe)!);
            }

            using var host = new DuckDbHost();
            Assert.Equal(want, Rows(host, sql));
        }
    }

    private static string Rows(DuckDbHost host, string sql)
    {
        var (_, _, rows) = host.Query(sql);
        return string.Join('\n', rows.Select(static r => string.Join(" | ", r.Select(static c => c.ValueKind == JsonValueKind.Undefined ? "null" : c.GetRawText()))).Order(StringComparer.Ordinal));
    }

    private static List<(string Header, string Program, string Expected)> Parse()
    {
        string text = File.ReadAllText(Path.Combine(Corpus.RepositoryRoot, "docs", "recursion.md")).Replace("\r\n", "\n", StringComparison.Ordinal);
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
