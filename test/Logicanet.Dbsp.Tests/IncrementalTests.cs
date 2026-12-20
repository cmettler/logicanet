using System.Collections.Immutable;
using System.Text;
using DbspNet.Core.Algebra;
using DbspNet.Core.Collections;
using DbspNet.Sql.Compiler;
using Logicanet.Compiler.Core;
using Logicanet.Compiler.Dbsp;
using Logicanet.Compiler.Sql;
using Logicanet.Compiler.Tests;
using Logicanet.Compiler.Types;

namespace Logicanet.Dbsp.Tests;

/// <summary>
/// The corpus incrementally: each predicate made only of facts becomes a table of the database (its facts removed
/// from the program, its column types DbspNet's of the facts, and rung 4's: the signature its facts have in the
/// program as written, given to rung 4 as the table's types), filled and emptied in random steps. After every step
/// DbspNet's view of each goal equals rung 7's rows of the same program run on DuckDB 2.0.1 over the tables as they
/// stand. Both lowerings read the same changed program, so they must give one result (the symmetry of the other
/// rungs). The first step inserts some of the program's own facts; the later ones insert and delete facts, and, for a
/// goal with a loop, also rows the program never had, each column a value the column has (<see cref="Grow"/>): new
/// edges between known nodes lengthen paths and close cycles, so that the data can grow past the loop's bound. (Not for
/// the others: such rows make ties the program did not have, which SQL leaves open and DuckDB and DbspNet break
/// otherwise, an ArgMin's or a phone of two.) Each goal's outcome is checked against <c>Expected/incremental.tsv</c>.
/// </summary>
public sealed class IncrementalTests
{
    private const int Steps = 5;

    public static TheoryData<string> Programs() => Corpus.Names();

    [Theory]
    [MemberData(nameof(Programs))]
    public void FactsChangeStepByStep(string name)
    {
        // A program without goals or without facts has no lines in the ledger (and an old line of it shows).
        string report = Harness.Goals(name) is { Count: > 0 } goals
            ? Outcomes(name, goals, (change, tables) => Harness.Build(name, change, tables), Steps)
            : "";
        Harness.Check("incremental.tsv", name, report);
    }

    // Stops whose round moves with the data: no corpus program with stop: has facts. Ten steps each, the facts' rows
    // inserted and deleted and new ones grown (edges between known nodes).
    [Theory]
    // A transitive closure that stops once it has four paths, rounds before it is complete: sooner, later or never as
    // edges come and go.
    [InlineData("@Recursive(P, 20, stop: Found); " + Cycle + "P(x, y) distinct :- E(x, y); P(x, z) distinct :- P(x, y), E(y, z); Found() distinct :- Sum{1 :- P(x, y)} >= 4;", "P")]
    // The same, the stop looked at every third round.
    [InlineData("@Recursive(P, 20, stop: Found, stop_cadence: 3); " + Cycle + "P(x, y) distinct :- E(x, y); P(x, z) distinct :- P(x, y), E(y, z); Found() distinct :- Sum{1 :- P(x, y)} >= 4;", "P")]
    // The iterative style, its stop on the first path: the levels before its loop reach most of the closure here, so this
    // checks the gating under change more than the stop's cut.
    [InlineData("@Recursive(P, 20, mode: \"iterative\", stop: Found); " + Cycle + "P(x, y) distinct :- E(x, y); P(x, z) distinct :- P(x, y), E(y, z); Found() distinct :- P(x, y);", "P")]
    // Distances that stop in the first round: with the run after the stop and the final pass, 2 at most of 4.
    [InlineData("@Recursive(D, 20, stop: Far); " + Cycle + "D(1) Min= 0; D(y) Min= D(x) + 1 :- E(x, y); Far() distinct :- D(x) = d, d >= 0;", "D")]
    // The latch (DbspCompilerTests'), its threshold a table: whether and when S has a row moves with it.
    [InlineData("T(0); T(2); T(5); @Recursive(A, 9, stop: S, stop_cadence: 2); A() Max= 0; A() Max= A() + 1; A() Max= 0 :- S(); S() distinct :- ~S(), T(t), A() >= t; R(a, n) :- a = A(), n = Count{1 :- S()};", "R")]
    public void AStopMovesWithTheFacts(string program, string goal)
    {
        string name = $"text/{goal}/{program.Length}";
        Assert.Equal($"{name}\t{goal}\tok\n", Outcomes(name, [goal], (change, tables) => Harness.BuildText(program, change, tables), 10));
    }

    private const string Cycle = "E(1, 2); E(2, 3); E(3, 4); E(4, 5); E(5, 6); E(6, 7); E(7, 8); E(8, 1); E(2, 6); ";

    // The ledger's lines of a program: each goal's outcome over random steps of the program's facts, none without facts.
    private static string Outcomes(
        string name, List<string> goals, Func<Func<CoreProgram, CoreProgram>?, IEnumerable<PredicateSignature>?, Built> build, int steps)
    {
        Built original = build(null, null);
        ImmutableHashSet<string> facts = Facts(original);
        if (facts.IsEmpty)
        {
            return "";
        }

        // The facts as DbspNet rows, and their types.
        var dbspOriginal = new DbspCompiler(original.Model, original.Types, original.Algebra) { ViewColumns = Harness.ViewColumns };
        var tables = new Dictionary<string, (StructuralRow[] Rows, DbspNet.Sql.Plan.Schema Schema)>(StringComparer.Ordinal);
        // In ordinal order: a set's order changes with each process (string hashes are randomized), and with it the
        // order of the tables and so the random steps.
        foreach (string fact in facts.Order(StringComparer.Ordinal))
        {
            if (FactRows(dbspOriginal, fact) is { } rows)
            {
                tables[fact] = rows;
            }
        }

        // Rung 4 reads a table's columns as unknown, as the reference does, unless it is given their types: here the
        // signatures the facts had.
        PredicateSignature[] signatures = [.. tables.Keys.Where(original.Types.Signatures.ContainsKey).Select(t => original.Types.Signatures[t])];
        Built changed;
        try
        {
            changed = build(core => new CoreProgram([.. core.Clauses.Where(c => !tables.ContainsKey(c.Predicate))]), signatures);
        }
        catch (Logicanet.Compiler.LogicaCompileException e)
        {
            // Facts that make a functor (@Make) cannot leave the program.
            return $"{name}\t*\tskipped: without its facts: {e.Message}\n";
        }

        var dbsp = new DbspCompiler(changed.Model, changed.Types, changed.Algebra)
        {
            ViewColumns = Harness.ViewColumns,
            Tables = tables.ToDictionary(t => t.Key, t => Columns(t.Value.Schema), StringComparer.Ordinal),
        };
        var rung7 = new SqlCompiler(changed.Model, changed.Types, changed.Algebra, Materialization.Temporary);
        var originals = tables.ToDictionary(static t => t.Key, static t => t.Value.Rows.Length, StringComparer.Ordinal);
        var grown = tables.ToDictionary(
            t => t.Key, t => (Grow(t.Value.Rows, Seed(name + "/" + t.Key)), t.Value.Schema), StringComparer.Ordinal);

        var report = new StringBuilder();
        foreach (string goal in goals.Where(g => !tables.ContainsKey(g)))
        {
            ExecutionPlan plan = rung7.Compile(goal);
            string outcome = plan.Units.OfType<LoopUnit>().Any()
                ? Run(name, goal, dbsp.Compile(goal), plan, grown, originals, changed.ImportRoot, steps)
                : Run(name, goal, dbsp.Compile(goal), plan, tables, originals, changed.ImportRoot, steps);
            report.Append(name).Append('\t').Append(goal).Append('\t').Append(outcome.ReplaceLineEndings(" ")).Append('\n');
        }

        return report.ToString();
    }

    // One goal over random steps: "ok", or the first step where the two differ.
    private static string Run(
        string name,
        string goal,
        DbspProgram program,
        ExecutionPlan plan,
        Dictionary<string, (StructuralRow[] Rows, DbspNet.Sql.Plan.Schema Schema)> tables,
        Dictionary<string, int> originals,
        string importRoot,
        int steps)
    {
        if (program.Error is not null || plan.Error is not null)
        {
            return "skipped: " + (program.Error ?? plan.Error)!.Message;
        }

        CompiledProgram compiled;
        try
        {
            compiled = Harness.Compile(program);
        }
        catch (Exception e)
        {
            return $"skipped: dbspnet {e.GetType().Name}: {e.Message}";
        }

        // How many copies of each fact are in its table now (a fact written twice may be there twice).
        var random = new Random(Seed(name + "/" + goal));
        var counts = tables.ToDictionary(t => t.Key, t => new int[t.Value.Rows.Length], StringComparer.Ordinal);
        // A fact at most as often as the program has it; a grown row once.
        var maxima = tables.ToDictionary(
            t => t.Key,
            t => t.Value.Rows.Select((r, i) => i < originals[t.Key] ? t.Value.Rows.Take(originals[t.Key]).Count(o => o.Equals(r)) : 1).ToArray(),
            StringComparer.Ordinal);
        var history = new List<string>();
        for (int step = 0; step < steps; step++)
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
                    ? Enumerable.Range(0, originals[table]).Where(_ => random.NextDouble() < 0.6)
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

    // The program's rows of a table of facts, then as many rows it does not have, each column a value the column has in
    // some row (a list or a record as a whole).
    private static StructuralRow[] Grow(StructuralRow[] rows, int seed)
    {
        if (rows.Length == 0)
        {
            return rows;
        }

        var random = new Random(seed);
        var seen = rows.ToHashSet();
        var grown = new List<StructuralRow>(rows);
        for (int n = 0; n < rows.Length; n++)
        {
            var row = new StructuralRow([.. Enumerable.Range(0, rows[0].Count).Select(c => rows[random.Next(rows.Length)][c])]);
            if (seen.Add(row))
            {
                grown.Add(row);
            }
        }

        return [.. grown];
    }

    // The predicates made only of facts (no body, not distinct, mentioning no predicate the program defines: B() =
    // A() + 1 has no body but reads A), that no annotation names.
    private static ImmutableHashSet<string> Facts(Built built)
    {
        var annotated = built.Core.Clauses.Where(static c => c.IsAnnotation).Select(static c => c.Predicate).Distinct()
            .SelectMany(a => built.Model.Annotations.All(a)).Select(static a => a.Subject)
            .ToHashSet(StringComparer.Ordinal);
        var direct = built.Model.Dependencies.Direct;
        return [.. built.Core.Clauses.Where(static c => !c.IsAnnotation).GroupBy(static c => c.Predicate)
            .Where(g => g.All(static c => c.Body is null && !c.IsDistinct) && !annotated.Contains(g.Key)
                && !(direct.TryGetValue(g.Key, out var mentions) && mentions.Any(direct.ContainsKey)))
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
            CompiledProgram compiled = Harness.Compile(program);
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
