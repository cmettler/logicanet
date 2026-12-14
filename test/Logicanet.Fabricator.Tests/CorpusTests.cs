using System.Text.Json;
using System.Text.RegularExpressions;
using Logicanet.Compiler.Algebra;
using Logicanet.Compiler.Core;
using Logicanet.Compiler.Model;
using Logicanet.Compiler.Sql;
using Logicanet.Compiler.Tests;
using Logicanet.Compiler.Types;
using Logicanet.Syntax;

namespace Logicanet.Fabricator.Tests;

/// <summary>
/// Every goal the reference runs on DuckDB (the results oracle, <c>tools/reference/dump_results.py --goals own</c>),
/// through the adapter in every way a plan of more than one SELECT can run (<c>run := 'execute'</c>, <c>'bind'</c>, and
/// <c>'statement'</c> where the plan fits one statement), against rung 7's plan run directly on DuckDB.NET: the same rows, as DuckDB's JSON of each row. Rung
/// 7's rows equal the reference's (the compiler's ResultsCorrespondenceTests), so these do too. Goals whose results
/// are not reproducible (volatile, or the reference's own two runs differ) are left out.
/// </summary>
public sealed partial class CorpusTests
{
    public static TheoryData<string> Programs() => Corpus.Names();

    [Theory]
    [MemberData(nameof(Programs))]
    public void GoalsThroughTheAdapter(string name)
    {
        Duck.Require();
        if (Goals(name) is not { Count: > 0 } goals)
        {
            return;
        }

        var (path, importRoot) = Corpus.Location(name);
        string text = EngineOf().Replace(PhysicalFileSystem.ReadLikePython(path), "@Engine(\"duckdb\"");
        var options = new ParseOptions { ImportRoots = [""], FileSystem = new PhysicalFileSystem(importRoot) };
        ProgramModel model = ProgramModel.Build(CoreLowering.Lower(LogicaParser.ParseFile(text, options).Rules));
        ProgramTypes types = ProgramTypes.Infer(model);
        var compiler = new SqlCompiler(model, types, new ProgramAlgebra(model, types), Materialization.Temporary);

        var script = new System.Text.StringBuilder();
        var expected = new List<(string Goal, string Run, List<string?> Rows)>();
        foreach (string goal in goals)
        {
            ExecutionPlan plan = compiler.Compile(goal);
            Assert.True(plan.Error is null, plan.Error?.Message);
            List<string?> rows;
            using (var host = new DuckDbHost())
            {
                PlanRunner.Run(plan, host);
                rows = host.Lines($"SELECT CAST(to_json(t) AS VARCHAR) FROM ({SqlPrinter.Print(plan.Result!)}) AS t");
            }

            string[] runs = plan.IsSingleStatement || !OneStatement.Fits(plan) ? ["execute", "bind"] : ["execute", "bind", "statement"];
            foreach (string run in runs)
            {
                script.Append("SELECT '#section ").Append(expected.Count).Append("';\n");
                script.Append($"SELECT CAST(to_json(t) AS VARCHAR) FROM logica({Duck.Literal(text)}, {Duck.Literal(goal)}, "
                    + $"import_root := {Duck.Literal(importRoot)}, run := '{run}') AS t UNION ALL SELECT '#done';\n");
                expected.Add((goal, run, rows));
            }
        }

        var (lines, errors) = Duck.Run(script.ToString());
        var sections = new List<List<string>>();
        foreach (string line in lines)
        {
            if (line.StartsWith("#section ", StringComparison.Ordinal))
            {
                sections.Add([]);
            }
            else if (sections.Count > 0)
            {
                sections[^1].Add(line);
            }
        }

        var failures = new System.Text.StringBuilder();
        for (int i = 0; i < expected.Count; i++)
        {
            var (goal, run, rows) = expected[i];
            List<string> section = i < sections.Count ? sections[i] : [];
            if (!section.Remove("#done"))
            {
                failures.AppendLine($"goal {goal}, run := '{run}': failed");
                continue;
            }

            List<string> theirs = [.. rows.Select(static r => r ?? "null").Order(StringComparer.Ordinal)];
            List<string> ours = [.. section.Order(StringComparer.Ordinal)];
            if (!theirs.SequenceEqual(ours))
            {
                int at = Enumerable.Range(0, Math.Min(theirs.Count, ours.Count)).FirstOrDefault(j => theirs[j] != ours[j], Math.Min(theirs.Count, ours.Count));
                failures.AppendLine($"goal {goal}, run := '{run}': rows differ ({theirs.Count} against {ours.Count}), first at {at}:"
                    + $"\n  rung 7   {(at < theirs.Count ? theirs[at] : "-")}\n  adapter  {(at < ours.Count ? ours[at] : "-")}");
            }
        }

        Assert.True(failures.Length == 0, failures + (failures.Length > 0 ? "\n" + errors : string.Empty));
    }

    // The goals the reference ran whose results are reproducible.
    private static List<string>? Goals(string name)
    {
        Assert.True(name != Corpus.Missing, Corpus.Instructions);
        int slash = name.IndexOf('/', StringComparison.Ordinal);
        string path = Path.Combine(Corpus.ReferenceDirectory, "results-own", name[..slash], name[(slash + 1)..] + ".json");
        if (!File.Exists(path))
        {
            return null;
        }

        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path), new JsonDocumentOptions { MaxDepth = 4096 });
        return [.. document.RootElement.GetProperty("goals").EnumerateArray()
            .Where(static g => g.GetProperty("outcome").GetString() == "ok"
                && !(g.TryGetProperty("volatile", out JsonElement v) && v.GetBoolean())
                && (g.TryGetProperty("second", out JsonElement s) ? s.GetString() : "same") is not ("differs" or "lists"))
            .Select(static g => g.GetProperty("goal").GetString()!)];
    }

    [GeneratedRegex(@"@Engine\(\s*""[^""]*""")]
    private static partial Regex EngineOf();
}
