using System.Text;
using Logicanet.Compiler.Dbsp;
using Logicanet.Compiler.Sql;
using Logicanet.Compiler.Tests;

namespace Logicanet.Dbsp.Tests;

/// <summary>
/// Every goal the reference runs on DuckDB (the results oracle, <c>tools/reference/dump_results.py --goals own</c>) as a
/// DbspNet program, stepped once, against rung 7's plan run on DuckDB 2.0.1: the same rows, as DuckDB's JSON of each row
/// (DbspNet's rows are written back into DuckDB as literals of rung 7's column types, so both sides are rendered by the
/// same code). Goals whose results are not reproducible (volatile, or the reference's own two runs differ) are left out.
/// Each goal's outcome is checked against <c>Expected/goals.tsv</c> (<see cref="Harness.Check"/>); with
/// <c>LOGICANET_DBSP_DUMP</c> set, the program of each goal that is not "ok" to a file in that folder.
/// </summary>
public sealed class CorpusTests
{
    public static TheoryData<string> Programs() => Corpus.Names();

    [Theory]
    [MemberData(nameof(Programs))]
    public void GoalsOnDbspNet(string name)
    {
        if (Harness.Goals(name) is not { Count: > 0 } goals)
        {
            // No lines in the ledger (and an old line of the program shows).
            Harness.Check("goals.tsv", name, "");
            return;
        }

        Built built = Harness.Build(name);
        var rung7 = new SqlCompiler(built.Model, built.Types, built.Algebra, Materialization.Temporary);
        var dbsp = new DbspCompiler(built.Model, built.Types, built.Algebra) { ViewColumns = Harness.ViewColumns };
        var report = new StringBuilder();
        foreach (string goal in goals)
        {
            DbspProgram program = dbsp.Compile(goal);
            string outcome = Harness.Outcome(rung7.Compile(goal), program, built.ImportRoot);
            report.Append(name).Append('\t').Append(goal).Append('\t').Append(outcome.ReplaceLineEndings(" ")).Append('\n');
            if (outcome != "ok" && Environment.GetEnvironmentVariable("LOGICANET_DBSP_DUMP") is { Length: > 0 } dump)
            {
                Directory.CreateDirectory(dump);
                File.WriteAllText(
                    Path.Combine(dump, name.Replace('/', '_') + "." + goal + ".sql"),
                    "-- " + outcome + "\n" + string.Join(";\n\n", program.Statements) + ";\n");
            }
        }

        Harness.Check("goals.tsv", name, report.ToString());
    }
}
