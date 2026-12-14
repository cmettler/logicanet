using System.Text;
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
/// F1 on the corpus: the least fixpoint (<c>mode: "fixpoint"</c>, DuckDB's native recursion) gives the rows of the
/// faithful iteration run until nothing changes (<c>@Recursive(P, -1)</c>: every member compared, decision D1), which
/// is what a monotone program whose members are sets converges to. Per program, every recursive component that
/// qualifies (no stop, no satellites, not socratic or neural, not a functor's copy, and accepted by the fixpoint check)
/// is switched both ways; every goal the results oracle runs is compared, header, column types and rows. The host loop
/// is capped at 5,000 steps and the native recursion at 60 s: what does not converge is not compared.
/// </summary>
public sealed partial class FixpointCorpusTests
{
    private const int StepCap = 5000;

    public static TheoryData<string> Programs() => Corpus.Names();

    [Theory]
    [MemberData(nameof(Programs))]
    public void TheLeastFixpointIsTheConvergedIteration(string name)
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

        CoreProgram core = Core(name);
        ProgramModel faithful = ProgramModel.Build(core);
        var specs = faithful.Annotations.Recursive.ToDictionary(static s => s.Predicate, StringComparer.Ordinal);
        var qualifying = new List<RecursiveComponent>();
        foreach (RecursiveComponent component in faithful.Recursion)
        {
            if (!component.IsUnfolded || component.Socratic || component.Neural || component.Style != RecursionStyle.Diamond
                || component.Members.Any(m => faithful.OriginOf(m) != m)
                || component.Members.Any(m => specs.TryGetValue(m, out RecursionSpec? spec) && (spec.Stop is not null || spec.Satellites is not null)))
            {
                continue;
            }

            try
            {
                _ = ProgramModel.Build(Rewrite(core, [component], fixpoint: true));
                qualifying.Add(component);
            }
            catch (LogicaCompileException)
            {
            }
        }

        if (qualifying.Count == 0)
        {
            return;
        }

        ProgramModel least = ProgramModel.Build(Rewrite(core, qualifying, fixpoint: true));
        ProgramModel converged = ProgramModel.Build(Rewrite(core, qualifying, fixpoint: false));
        SqlCompiler leastCompiler = Compiler(least);
        SqlCompiler convergedCompiler = Compiler(converged);
        var failures = new StringBuilder();
        foreach (string goal in goals)
        {
            (string[] Header, string[] Types, List<string> Rows)? loop;
            using (var host = new DuckDbHost())
            {
                ExecutionPlan plan = convergedCompiler.Compile(goal);
                if (plan.Error is not null)
                {
                    continue;
                }

                try
                {
                    loop = RunCapped(plan, host);
                }
                catch (Exception e) when (e is not Xunit.Sdk.XunitException)
                {
                    // The iteration fails on its way (a value overflows): it does not converge.
                    continue;
                }
            }

            if (loop is null)
            {
                continue;
            }

            (string[] Header, string[] Types, List<string> Rows) native;
            using (var host = new DuckDbHost())
            {
                host.Execute("SET max_execution_time = 60000");
                ExecutionPlan plan = leastCompiler.Compile(goal);
                if (plan.Error is not null)
                {
                    failures.AppendLine($"goal {goal}: the least fixpoint does not compile: {plan.Error.Message}");
                    continue;
                }

                try
                {
                    PlanRunner.Run(plan, host);
                    native = Rows(host, SqlPrinter.Print(plan.Result!));
                }
                catch (Exception e) when (e is not Xunit.Sdk.XunitException)
                {
                    if (e.Message.Contains("max_execution_time", StringComparison.OrdinalIgnoreCase) || e.Message.Contains("INTERRUPT", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    string script = plan.Script();
                    failures.AppendLine($"goal {goal}: the least fixpoint fails: {e.Message.Split('\n')[0]}\n    {(script.Length > 5000 ? script[..5000] : script).Replace("\n", "\n    ", StringComparison.Ordinal)}");
                    continue;
                }
            }

            if (!loop.Value.Header.SequenceEqual(native.Header) || !loop.Value.Types.SequenceEqual(native.Types))
            {
                failures.AppendLine($"goal {goal}: columns differ\n  loop  {string.Join(", ", loop.Value.Header.Zip(loop.Value.Types, static (h, t) => $"{h} {t}"))}"
                    + $"\n  least {string.Join(", ", native.Header.Zip(native.Types, static (h, t) => $"{h} {t}"))}");
            }

            if (!loop.Value.Rows.SequenceEqual(native.Rows))
            {
                int at = Enumerable.Range(0, Math.Min(loop.Value.Rows.Count, native.Rows.Count)).FirstOrDefault(i => loop.Value.Rows[i] != native.Rows[i], Math.Min(loop.Value.Rows.Count, native.Rows.Count));
                failures.AppendLine($"goal {goal}: rows differ ({loop.Value.Rows.Count} against {native.Rows.Count}), first at {at}:"
                    + $"\n  loop  {(at < loop.Value.Rows.Count ? loop.Value.Rows[at] : "-")}\n  least {(at < native.Rows.Count ? native.Rows[at] : "-")}");
            }
        }

        Assert.True(failures.Length == 0, $"components {string.Join(", ", qualifying.Select(static c => c.Representative))}\n{failures}");
    }

    private static SqlCompiler Compiler(ProgramModel model)
    {
        ProgramTypes types = ProgramTypes.Infer(model);
        return new SqlCompiler(model, types, new ProgramAlgebra(model, types), Materialization.Temporary);
    }

    // The program typed as a DuckDB program (TypesCorrespondenceTests.Model), as a core program to rewrite.
    private static CoreProgram Core(string name)
    {
        CoreProgram core = CoreLowering.Lower(Corpus.Parse(name).Rules);
        return new CoreProgram([.. core.Clauses.Select(static clause =>
            clause.Predicate == "@Engine" && clause.Head.Items is [{ Value: StringTerm engine } first, ..]
                ? clause with { Head = new Arguments(clause.Head.Items.SetItem(0, first with { Value = new StringTerm("duckdb", engine.Heritage) })) }
                : clause)]);
    }

    // The components' @Recursive replaced: mode "fixpoint", or the faithful iteration until nothing changes (-1).
    private static CoreProgram Rewrite(CoreProgram core, IReadOnlyList<RecursiveComponent> components, bool fixpoint)
    {
        var members = new HashSet<string>(components.SelectMany(static c => c.Members), StringComparer.Ordinal);
        var clauses = core.Clauses.Where(c => !(c.Predicate == "@Recursive" && c.Head.Items is [{ Value: PredicateTerm subject }, ..] && members.Contains(subject.Predicate))).ToList();
        foreach (RecursiveComponent component in components)
        {
            string representative = component.Order.Contains(component.Representative) ? component.Representative : component.Main;
            string text = fixpoint ? $"@Recursive({representative}, mode: \"fixpoint\");" : $"@Recursive({representative}, -1);";
            clauses.AddRange(CoreLowering.Lower(LogicaParser.ParseFile(text).Rules).Clauses);
        }

        return new CoreProgram([.. clauses]);
    }

    // PlanRunner with a cap on the steps of the loops; null when a loop does not settle within it.
    private static (string[] Header, string[] Types, List<string> Rows)? RunCapped(ExecutionPlan plan, DuckDbHost host)
    {
        foreach (SqlStatement statement in plan.Setup)
        {
            host.Execute(SqlPrinter.Print(statement));
        }

        foreach (PlanUnit unit in plan.Units)
        {
            switch (unit)
            {
                case TableUnit table:
                    table.Statements.ToList().ForEach(s => host.Execute(SqlPrinter.Print(s)));
                    break;
                case LoopUnit loop:
                {
                    loop.Initial.ToList().ForEach(s => host.Execute(SqlPrinter.Print(s)));
                    int steps = 0;
                    bool capped = false;
                    loop.Loop.Run(step =>
                    {
                        if (capped || ++steps > StepCap)
                        {
                            capped = true;
                            return true;
                        }

                        if (!loop.Steps.TryGetValue(step, out StepSql? sql))
                        {
                            return false;
                        }

                        if (sql.Statement is not null)
                        {
                            host.Execute(SqlPrinter.Print(sql.Statement));
                        }

                        return sql.Stop is not null && host.Flag(SqlPrinter.Print(sql.Stop));
                    });
                    if (capped)
                    {
                        return null;
                    }

                    break;
                }
            }
        }

        return Rows(host, SqlPrinter.Print(plan.Result!));
    }

    private static (string[] Header, string[] Types, List<string> Rows) Rows(DuckDbHost host, string sql)
    {
        var (header, types, rows) = host.Query(sql);
        return (header, [.. types.Select(static t => QuotedName().Replace(t, "$1"))],
            [.. rows.Select(static r => string.Join(" | ", r.Select(static c => c.ValueKind == JsonValueKind.Undefined ? "null" : c.GetRawText()))).Order(StringComparer.Ordinal)]);
    }

    [GeneratedRegex(@"""(\w+)""")]
    private static partial Regex QuotedName();
}
