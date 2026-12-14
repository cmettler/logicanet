using System.Collections.Immutable;
using Logicanet.Compiler.Algebra;

namespace Logicanet.Compiler.Sql;

/// <summary>
/// Rung 7b: a goal as statements for a host (report 11 §6.5): the setup, the units in an order that runs them (a stored
/// table, or a loop run by <see cref="Fixpoint.Run"/>), the query of the result, and what to drop afterwards.
/// </summary>
public sealed class ExecutionPlan
{
    internal ExecutionPlan(
        string goal,
        LogicaCompileException? error,
        bool isTypeError,
        ImmutableArray<SqlStatement> setup,
        ImmutableArray<PlanUnit> units,
        SqlQuery? result,
        ImmutableArray<SqlStatement> cleanup)
    {
        Goal = goal;
        Error = error;
        IsTypeError = isTypeError;
        Setup = setup;
        Units = units;
        Result = result;
        Cleanup = cleanup;
    }

    /// <summary>The goal.</summary>
    public string Goal { get; }

    /// <summary>The first error compiling the goal raises; null when it compiles.</summary>
    public LogicaCompileException? Error { get; }

    /// <summary>True when <see cref="Error"/> is a type error.</summary>
    public bool IsTypeError { get; }

    /// <summary>What the units need first: a schema for stored tables, the sequence of <c>UniqueNumber</c>, macros,
    /// <c>LOAD</c>, <c>ATTACH</c>.</summary>
    public ImmutableArray<SqlStatement> Setup { get; }

    /// <summary>The units, in an order that runs them.</summary>
    public ImmutableArray<PlanUnit> Units { get; }

    /// <summary>The query whose rows are the result.</summary>
    public SqlQuery? Result { get; }

    /// <summary>What drops the loops' state after the result is read.</summary>
    public ImmutableArray<SqlStatement> Cleanup { get; }

    /// <summary>True when the plan is the result's query alone: what a SQL-generating table function returns.</summary>
    public bool IsSingleStatement => Error is null && Setup.IsEmpty && Units.IsEmpty;

    /// <summary>The plan as one script, for reading and for pasting into the DuckDB command line; a loop is unrolled
    /// to the steps of its first round and marked.</summary>
    public string Script()
    {
        var text = new System.Text.StringBuilder();
        foreach (SqlStatement statement in Setup)
        {
            text.Append(SqlPrinter.Print(statement)).Append(";\n\n");
        }

        foreach (PlanUnit unit in Units)
        {
            switch (unit)
            {
                case TableUnit table:
                    foreach (SqlStatement statement in table.Statements)
                    {
                        text.Append(SqlPrinter.Print(statement)).Append(";\n\n");
                    }

                    break;
                case LoopUnit loop:
                    text.Append("-- ").Append(loop.Key).Append(": the initial state, then the steps of a round, repeated by the host.\n");
                    foreach (SqlStatement statement in loop.Initial)
                    {
                        text.Append(SqlPrinter.Print(statement)).Append(";\n\n");
                    }

                    foreach (LoopStep step in loop.Loop.Round)
                    {
                        StepSql sql = loop.Steps[step];
                        text.Append("-- ").Append(step.Key).Append('\n');
                        if (sql.Statement is not null)
                        {
                            text.Append(SqlPrinter.Print(sql.Statement)).Append(";\n\n");
                        }

                        if (sql.Stop is not null)
                        {
                            text.Append("-- stop: ").Append(SqlPrinter.Print(sql.Stop).Replace("\n", "\n-- ", StringComparison.Ordinal)).Append("\n\n");
                        }
                    }

                    break;
            }
        }

        if (Result is not null)
        {
            text.Append(SqlPrinter.Print(Result)).Append(";\n");
        }

        return text.ToString();
    }
}

/// <summary>A unit of a plan.</summary>
public abstract record PlanUnit(string Key);

/// <summary>Statements run once, in order: a stored relation (and its copy to a file), a level run before a loop.</summary>
public sealed record TableUnit(string Key, ImmutableArray<SqlStatement> Statements) : PlanUnit(Key);

/// <summary>A loop: its initial state, then <see cref="Fixpoint.Run"/> over the SQL of each step of its round.</summary>
public sealed record LoopUnit(
    string Key,
    Fixpoint Loop,
    ImmutableArray<SqlStatement> Initial,
    ImmutableDictionary<LoopStep, StepSql> Steps) : PlanUnit(Key);

/// <summary>The SQL of a step of a loop: the statement that replaces its table, and for a step that decides the stop
/// the query of one BOOLEAN that says whether to stop (the stop relation has a row; every member equals its
/// snapshot).</summary>
public sealed record StepSql(SqlStatement? Statement, SqlQuery? Stop);

/// <summary>What runs a plan: a host's adapter (Fabricator, Teal), a class of the tests. Rows are read by the host in
/// its own way.</summary>
public interface ISqlHost
{
    /// <summary>Runs one statement that returns no rows.</summary>
    public void Execute(string sql);

    /// <summary>Runs a query of one row and one BOOLEAN column.</summary>
    public bool Flag(string sql);
}

/// <summary>Runs a plan on a host: the setup, the units, each loop by its rule (report 11 §3.1).</summary>
public static class PlanRunner
{
    /// <summary>Runs everything before the result; the caller then reads <see cref="ExecutionPlan.Result"/> and runs
    /// <see cref="ExecutionPlan.Cleanup"/>.</summary>
    public static void Run(ExecutionPlan plan, ISqlHost host)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(host);
        if (plan.Error is not null)
        {
            throw plan.Error;
        }

        foreach (SqlStatement statement in plan.Setup)
        {
            host.Execute(SqlPrinter.Print(statement));
        }

        foreach (PlanUnit unit in plan.Units)
        {
            switch (unit)
            {
                case TableUnit table:
                    foreach (SqlStatement statement in table.Statements)
                    {
                        host.Execute(SqlPrinter.Print(statement));
                    }

                    break;
                case LoopUnit loop:
                    foreach (SqlStatement statement in loop.Initial)
                    {
                        host.Execute(SqlPrinter.Print(statement));
                    }

                    var printed = loop.Steps.ToDictionary(
                        static s => s.Key,
                        static s => (Statement: s.Value.Statement is null ? null : SqlPrinter.Print(s.Value.Statement),
                            Stop: s.Value.Stop is null ? null : SqlPrinter.Print(s.Value.Stop)));
                    loop.Loop.Run(step =>
                    {
                        if (!printed.TryGetValue(step, out var sql))
                        {
                            return false; // a level of the prelude: run before the loop, as a unit of its own
                        }

                        if (sql.Statement is not null)
                        {
                            host.Execute(sql.Statement);
                        }

                        return sql.Stop is not null && host.Flag(sql.Stop);
                    });
                    break;
            }
        }
    }
}
