using System.Collections.Immutable;
using Logicanet.Compiler.Algebra;
using Logicanet.Compiler.Model;
using Logicanet.Compiler.Sql;
using Logicanet.Compiler.Types;

namespace Logicanet.Compiler.Dbsp;

/// <summary>
/// A goal as a DbspNet program (step 5 of report 13, decision of 2026-12-17): SQL text that DbspNet's
/// <c>SqlProgram.Compile</c> takes, a <c>CREATE TABLE</c> per table the plan reads and a <c>CREATE VIEW</c> per relation,
/// in dependency order, the goal's rows in <see cref="Output"/>. Text only: the compiler references no DbspNet.
/// </summary>
/// <param name="Goal">The goal.</param>
/// <param name="Error">Why the goal does not compile to DbspNet; null when it does.</param>
/// <param name="Statements">The program: tables first, then views.</param>
/// <param name="Inputs">The tables the program reads, as the statements name them.</param>
/// <param name="Output">The view holding the goal's rows.</param>
public sealed record DbspProgram(
    string Goal,
    LogicaCompileException? Error,
    ImmutableArray<string> Statements,
    ImmutableArray<string> Inputs,
    string? Output)
{
    /// <summary>The name of the view holding the goal's rows.</summary>
    public const string GoalView = "logicanet_goal";
}

/// <summary>
/// The lowering of rung 7's plan of a goal to a DbspNet program: each stored relation and the goal a view, read by
/// name; the plan's shared relations stay CTEs of the views that read them. What has no meaning in an incremental
/// program, or is not lowered yet, is an error that says so.
/// </summary>
public sealed class DbspCompiler
{
    private readonly ProgramAlgebra algebra;
    private readonly SqlCompiler sql;

    /// <summary>The compiler of a program.</summary>
    public DbspCompiler(ProgramModel model, ProgramTypes types, ProgramAlgebra algebra)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(algebra);
        this.algebra = algebra;
        sql = new SqlCompiler(model, types, algebra, Materialization.Temporary) { Target = SqlTarget.DbspNet };
    }

    /// <summary>The tables of the database the programs read, by their name in the program (<c>T</c>,
    /// <c>logica_home.T</c>), each with its columns as a <c>CREATE TABLE</c> lists them (<c>col0 INTEGER, col1
    /// VARCHAR</c>): a DbspNet input needs its column types, which Logica does not know of a table it only reads.</summary>
    public IReadOnlyDictionary<string, string> Tables { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>The DbspNet program of a goal, or its first error.</summary>
    public DbspProgram Compile(string goal)
    {
        ArgumentNullException.ThrowIfNull(goal);
        ExecutionPlan plan = sql.Compile(goal);
        if (plan.Error is not null)
        {
            return Failed(goal, plan.Error);
        }

        try
        {
            return Lower(goal, plan);
        }
        catch (LogicaCompileException e)
        {
            return Failed(goal, e);
        }
    }

    private DbspProgram Lower(string goal, ExecutionPlan plan)
    {
        var statements = ImmutableArray.CreateBuilder<string>();
        var inputs = ImmutableArray.CreateBuilder<string>();
        foreach (Statement external in algebra.Plan(goal).Statements.Where(static s => s.Kind == StatementKind.External))
        {
            string name = external.Table?.Name ?? external.Key;
            if (!Tables.TryGetValue(name, out string? columns))
            {
                throw Error($"The goal {goal} reads the table {name} of the database; a DbspNet program needs its column types.");
            }

            string table = SqlPrinter.TableName(name);
            statements.Add($"CREATE TABLE {table} ({columns})");
            inputs.Add(table);
        }

        foreach (SqlStatement setup in plan.Setup)
        {
            string text = setup is SqlCommand command ? command.Text : SqlPrinter.Print(setup);
            if (!text.StartsWith("create schema", StringComparison.OrdinalIgnoreCase)
                && !text.StartsWith("set threads", StringComparison.OrdinalIgnoreCase))
            {
                throw Error($"The goal {goal} needs a setup DbspNet has no counterpart of: {FirstLine(text)}");
            }
        }

        foreach (PlanUnit unit in plan.Units)
        {
            if (unit is not TableUnit table)
            {
                throw Error($"The goal {goal} needs the recursive component {unit.Key}; recursion is not lowered to DbspNet yet.");
            }

            foreach (SqlStatement statement in table.Statements)
            {
                statements.Add(statement switch
                {
                    SqlCreateTableAs create => $"CREATE VIEW {create.Table} AS {SqlPrinter.Print(create.Query, SqlTarget.DbspNet)}",
                    _ => throw Error($"The goal {goal} needs a statement DbspNet has no counterpart of: {FirstLine(SqlPrinter.Print(statement))}"),
                });
            }
        }

        statements.Add($"CREATE VIEW {DbspProgram.GoalView} AS {SqlPrinter.Print(plan.Result!, SqlTarget.DbspNet)}");
        return new DbspProgram(goal, null, statements.ToImmutable(), inputs.ToImmutable(), DbspProgram.GoalView);
    }

    private static DbspProgram Failed(string goal, LogicaCompileException error) => new(goal, error, [], [], null);

    private static LogicaCompileException Error(string message) => new(message, default);

    private static string FirstLine(string text)
    {
        int end = text.IndexOf('\n', StringComparison.Ordinal);
        return end < 0 ? text : text[..end];
    }
}
