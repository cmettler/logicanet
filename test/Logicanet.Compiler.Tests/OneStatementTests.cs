using System.Text;
using System.Text.Json;
using Logicanet.Compiler.Algebra;
using Logicanet.Compiler.Model;
using Logicanet.Compiler.Sql;
using Logicanet.Compiler.Types;

namespace Logicanet.Compiler.Tests;

/// <summary>
/// F2 and T2 of the review (docs/deferred.md): a plan of several statements as one SELECT (<see cref="OneStatement"/>)
/// gives the rows of the host loop. For every goal the results oracle runs whose plan (temporary materialisation) is
/// more than the result's query and needs no setup: the plan run statement by statement on one DuckDB 2.0.1 database,
/// and its one statement on another, its column types probed on a third; header, column types and rows compared.
/// </summary>
public sealed class OneStatementTests
{
    public static TheoryData<string> Programs() => Corpus.Names();

    [Theory]
    [MemberData(nameof(Programs))]
    public void OneStatementGivesTheLoopsRows(string name)
    {
        if (ResultsCorrespondenceTests.Reference(name) is not { } expected)
        {
            return;
        }

        var goals = expected.GetProperty("goals").EnumerateArray()
            .Where(static g => g.GetProperty("outcome").GetString() == "ok"
                && !(g.TryGetProperty("volatile", out JsonElement v) && v.GetBoolean())
                && (g.TryGetProperty("second", out JsonElement s) ? s.GetString() : "same") is not "differs")
            .Select(static g => g.GetProperty("goal").GetString()!)
            .ToList();
        if (goals.Count == 0)
        {
            return;
        }

        ProgramModel model = TypesCorrespondenceTests.Model(name);
        ProgramTypes types = ProgramTypes.Infer(model);
        var compiler = new SqlCompiler(model, types, new ProgramAlgebra(model, types), Materialization.Temporary);
        var failures = new StringBuilder();
        foreach (string goal in goals)
        {
            ExecutionPlan plan = compiler.Compile(goal);
            if (plan.IsSingleStatement || !OneStatement.Fits(plan))
            {
                continue;
            }

            Compare(failures, goal, plan);
        }

        Assert.True(failures.Length == 0, failures.ToString());
    }

    internal static void Compare(StringBuilder failures, string goal, ExecutionPlan plan)
    {
        (string[] Header, string[] Types, List<string> Rows) loop;
        using (var host = new DuckDbHost())
        {
            PlanRunner.Run(plan, host);
            loop = Rows(host, SqlPrinter.Print(plan.Result!));
        }

        IReadOnlyDictionary<string, System.Collections.Immutable.ImmutableArray<ColumnType>>? columns;
        using (var probe = new DuckDbHost())
        {
            columns = OneStatement.ProbeTypes(plan, probe.Execute, probe.Describe);
        }

        if (columns is null)
        {
            failures.AppendLine($"goal {goal}: the loop's types do not settle");
            return;
        }

        string sql = OneStatement.Lower(plan, columns);
        (string[] Header, string[] Types, List<string> Rows) one;
        try
        {
            using var host = new DuckDbHost();
            one = Rows(host, sql);
        }
        catch (Exception e) when (e is not Xunit.Sdk.XunitException)
        {
            string shown = sql.Length > 6000 ? sql[..6000] : sql;
            failures.AppendLine($"goal {goal}: the one statement fails: {e.Message.Split('\n')[0]}\n    {shown.Replace("\n", "\n    ", StringComparison.Ordinal)}");
            return;
        }

        if (!loop.Header.SequenceEqual(one.Header) || !loop.Types.SequenceEqual(one.Types))
        {
            failures.AppendLine($"goal {goal}: columns differ\n  loop {string.Join(", ", loop.Header.Zip(loop.Types, static (h, t) => $"{h} {t}"))}"
                + $"\n  one  {string.Join(", ", one.Header.Zip(one.Types, static (h, t) => $"{h} {t}"))}");
        }

        if (!loop.Rows.SequenceEqual(one.Rows))
        {
            int at = Enumerable.Range(0, Math.Min(loop.Rows.Count, one.Rows.Count)).FirstOrDefault(i => loop.Rows[i] != one.Rows[i], Math.Min(loop.Rows.Count, one.Rows.Count));
            failures.AppendLine($"goal {goal}: rows differ ({loop.Rows.Count} against {one.Rows.Count}), first at {at}:"
                + $"\n  loop {(at < loop.Rows.Count ? loop.Rows[at] : "-")}\n  one  {(at < one.Rows.Count ? one.Rows[at] : "-")}");
        }
    }

    private static (string[] Header, string[] Types, List<string> Rows) Rows(DuckDbHost host, string sql)
    {
        var (header, types, rows) = host.Query(sql);
        return (header, types, [.. rows.Select(static r => string.Join(" | ", r.Select(static c => c.ValueKind == JsonValueKind.Undefined ? "null" : c.GetRawText()))).Order(StringComparer.Ordinal)]);
    }
}
