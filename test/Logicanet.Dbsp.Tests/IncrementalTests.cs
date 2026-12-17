using System.Collections.Immutable;
using System.Text;
using DbspNet.Core.Algebra;
using DbspNet.Core.Collections;
using DbspNet.Sql.Compiler;
using Logicanet.Compiler.Core;
using Logicanet.Compiler.Dbsp;
using Logicanet.Compiler.Sql;
using Logicanet.Compiler.Tests;

namespace Logicanet.Dbsp.Tests;

/// <summary>
/// The corpus incrementally: each predicate made only of facts becomes a table of the database (its facts removed
/// from the program, its column types DbspNet's of the facts), filled and emptied in random steps. After every step
/// DbspNet's view of each goal equals rung 7's rows of the same program run on DuckDB 2.0.1 over the tables as they
/// stand. Both lowerings read the same changed program, so they must give one result (the symmetry of the other
/// rungs). Each goal's outcome is checked against <c>Expected/incremental.tsv</c>.
/// </summary>
public sealed class IncrementalTests
{
    private const int Steps = 5;

    public static TheoryData<string> Programs() => Corpus.Names();

    [Theory]
    [MemberData(nameof(Programs))]
    public void FactsChangeStepByStep(string name)
    {
        if (Harness.Goals(name) is not { Count: > 0 } goals)
        {
            return;
        }

        Built original = Harness.Build(name);
        ImmutableHashSet<string> facts = Facts(original);
        if (facts.IsEmpty)
        {
            return;
        }

        // The facts as DbspNet rows, and their types.
        var dbspOriginal = new DbspCompiler(original.Model, original.Types, original.Algebra);
        var tables = new Dictionary<string, (StructuralRow[] Rows, DbspNet.Sql.Plan.Schema Schema)>(StringComparer.Ordinal);
        foreach (string fact in facts)
        {
            if (FactRows(dbspOriginal, fact) is { } rows)
            {
                tables[fact] = rows;
            }
        }

        Built changed;
        try
        {
            changed = Harness.Build(name, core => new CoreProgram([.. core.Clauses.Where(c => !tables.ContainsKey(c.Predicate))]));
        }
        catch (Logicanet.Compiler.LogicaCompileException e)
        {
            // Facts that make a functor (@Make) cannot leave the program.
            Harness.Check("incremental.tsv", name, $"{name}\t*\tskipped: without its facts: {e.Message}\n");
            return;
        }

        var dbsp = new DbspCompiler(changed.Model, changed.Types, changed.Algebra)
        {
            Tables = tables.ToDictionary(t => t.Key, t => Columns(t.Value.Schema), StringComparer.Ordinal),
        };
        var rung7 = new SqlCompiler(changed.Model, changed.Types, changed.Algebra, Materialization.Temporary);

        var report = new StringBuilder();
        foreach (string goal in goals.Where(g => !tables.ContainsKey(g)))
        {
            string outcome = Run(name, goal, dbsp.Compile(goal), rung7.Compile(goal), tables, changed.ImportRoot);
            report.Append(name).Append('\t').Append(goal).Append('\t').Append(outcome.ReplaceLineEndings(" ")).Append('\n');
        }

        Harness.Check("incremental.tsv", name, report.ToString());
    }

    // One goal over random steps: "ok", or the first step where the two differ.
    private static string Run(
        string name,
        string goal,
        DbspProgram program,
        ExecutionPlan plan,
        Dictionary<string, (StructuralRow[] Rows, DbspNet.Sql.Plan.Schema Schema)> tables,
        string importRoot)
    {
        if (program.Error is not null || plan.Error is not null)
        {
            return "skipped: " + (program.Error ?? plan.Error)!.Message;
        }

        CompiledProgram compiled;
        try
        {
            compiled = SqlProgram.Compile(program.Statements, new HashSet<string>([program.Output!], StringComparer.Ordinal));
        }
        catch (Exception e)
        {
            return $"skipped: dbspnet {e.GetType().Name}: {e.Message}";
        }

        // How many copies of each fact are in its table now (a fact written twice may be there twice).
        var random = new Random(Seed(name + "/" + goal));
        var counts = tables.ToDictionary(t => t.Key, t => new int[t.Value.Rows.Length], StringComparer.Ordinal);
        var maxima = tables.ToDictionary(
            t => t.Key,
            t => t.Value.Rows.Select(r => t.Value.Rows.Count(o => o.Equals(r))).ToArray(),
            StringComparer.Ordinal);
        var history = new List<string>();
        for (int step = 0; step < Steps; step++)
        {
            var changes = new List<string>();
            foreach (var (table, (rows, _)) in tables)
            {
                if (!program.Inputs.Contains(SqlPrinter.TableName(table), StringComparer.Ordinal) || rows.Length == 0)
                {
                    continue;
                }

                var deltas = new List<(object?[] Values, long Weight)>();
                int[] count = counts[table];
                IEnumerable<int> picks = step == 0
                    ? Enumerable.Range(0, rows.Length).Where(_ => random.NextDouble() < 0.6)
                    : Enumerable.Range(0, random.Next(1, 4)).Select(_ => random.Next(rows.Length));
                foreach (int i in picks)
                {
                    bool insert = step == 0 || (count[i] < maxima[table][i] && (count[i] == 0 || random.Next(2) == 0));
                    if (!insert && count[i] == 0)
                    {
                        continue;
                    }

                    count[i] += insert ? 1 : -1;
                    deltas.Add(([.. Enumerable.Range(0, rows[i].Count).Select(c => rows[i][c])], insert ? 1 : -1));
                    changes.Add($"{table}[{i}]{(insert ? "+" : "-")}");
                }

                if (deltas.Count > 0)
                {
                    Input(compiled, table).Push(deltas);
                }
            }

            history.Add($"step {step}: {string.Join(" ", changes)}");
            string outcome;
            try
            {
                compiled.Step();
                outcome = Compare(compiled.Outputs[program.Output!], plan, tables, counts, importRoot);
            }
            catch (Exception e)
            {
                outcome = $"{e.GetType().Name}: {e.Message}";
            }

            if (!outcome.StartsWith("ok", StringComparison.Ordinal))
            {
                return $"step {step}: {outcome} ({string.Join("; ", history)})";
            }
        }

        return "ok";
    }

    // DbspNet's view against rung 7's rows over the tables as they stand.
    private static string Compare(
        ProgramOutput output,
        ExecutionPlan plan,
        Dictionary<string, (StructuralRow[] Rows, DbspNet.Sql.Plan.Schema Schema)> tables,
        Dictionary<string, int[]> counts,
        string importRoot)
    {
        using var host = new DuckDbHost(importRoot);
        foreach (var (table, (rows, schema)) in tables)
        {
            string name = SqlPrinter.TableName(table);
            host.Execute($"CREATE TABLE {name} ({Columns(schema)})");
            var values = new List<string>();
            for (int i = 0; i < rows.Length; i++)
            {
                for (int n = 0; n < counts[table][i]; n++)
                {
                    values.Add("(" + string.Join(", ", Enumerable.Range(0, rows[i].Count).Select(c => Harness.Literal(rows[i][c], schema[c].Type))) + ")");
                }
            }

            foreach (var chunk in values.Chunk(500))
            {
                host.Execute($"INSERT INTO {name} VALUES {string.Join(", ", chunk)}");
            }
        }

        PlanRunner.Run(plan, host);
        string result = SqlPrinter.Print(plan.Result!);
        List<ColumnType> columns = host.DescribeQuery(result);
        List<string> theirs = [.. host.Lines($"SELECT CAST(to_json(t) AS VARCHAR) FROM ({result}) AS t").Select(static r => r ?? "null")];
        return Harness.Compare(theirs, Harness.Json(host, output.CurrentView, output.Schema, columns));
    }

    private static DbspNet.Sql.Compiler.TableInput Input(CompiledProgram program, string table)
    {
        string name = SqlPrinter.TableName(table);
        string key = program.Inputs.Keys.First(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase));
        return program.Inputs[key];
    }

    // The predicates made only of facts (no body, not distinct), that no annotation names.
    private static ImmutableHashSet<string> Facts(Built built)
    {
        var annotated = built.Core.Clauses.Where(static c => c.IsAnnotation).Select(static c => c.Predicate).Distinct()
            .SelectMany(a => built.Model.Annotations.All(a)).Select(static a => a.Subject)
            .ToHashSet(StringComparer.Ordinal);
        return [.. built.Core.Clauses.Where(static c => !c.IsAnnotation).GroupBy(static c => c.Predicate)
            .Where(g => g.All(static c => c.Body is null && !c.IsDistinct) && !annotated.Contains(g.Key))
            .Select(static g => g.Key)];
    }

    // The rows of a predicate of facts on DbspNet, and their schema; null when it does not run there.
    private static (StructuralRow[] Rows, DbspNet.Sql.Plan.Schema Schema)? FactRows(DbspCompiler dbsp, string fact)
    {
        DbspProgram program = dbsp.Compile(fact);
        if (program.Error is not null)
        {
            return null;
        }

        try
        {
            CompiledProgram compiled = SqlProgram.Compile(program.Statements, new HashSet<string>([program.Output!], StringComparer.Ordinal));
            compiled.Step();
            ProgramOutput output = compiled.Outputs[program.Output!];
            var rows = new List<StructuralRow>();
            foreach (var (row, weight) in output.CurrentView)
            {
                for (long n = 0; n < weight.Value; n++)
                {
                    rows.Add(row);
                }
            }

            return ([.. rows], output.Schema);
        }
        catch (Exception)
        {
            return null;
        }
    }

    // A seed that is the same in every process (string.GetHashCode is not): FNV-1a of the text.
    private static int Seed(string text)
    {
        uint hash = 2166136261;
        foreach (char c in text)
        {
            hash = (hash ^ c) * 16777619;
        }

        return (int)(hash & 0x7fffffff);
    }

    // A schema as the columns of CREATE TABLE, in DbspNet's type names (which DuckDB reads too).
    private static string Columns(DbspNet.Sql.Plan.Schema schema) =>
        string.Join(", ", schema.Columns.Select(static c => SqlPrinter.Name(c.Name) + " " + c.Type.Name));
}
