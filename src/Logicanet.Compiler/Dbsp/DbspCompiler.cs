using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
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
/// name; the plan's shared relations stay CTEs of the views that read them; a loop one <c>WITH MUTUALLY RECURSIVE</c>
/// (<see cref="Loop"/>). What has no meaning in an incremental program, or is not lowered yet, is an error that says
/// so.
/// </summary>
public sealed partial class DbspCompiler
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

    /// <summary>
    /// The columns of a view of a DbspNet program as DbspNet types them: given the program's statements and the view's
    /// name. A loop needs its state's column types in the header of each binding, and they are what DbspNet makes of
    /// the steps' queries; the host, which has DbspNet, answers. Null: a goal with a loop is an error.
    /// </summary>
    public Func<IReadOnlyList<string>, string, IReadOnlyList<ColumnType>>? ViewColumns { get; init; }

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
            if (unit is LoopUnit loop)
            {
                Loop(goal, loop, statements);
                continue;
            }

            if (unit is not TableUnit table)
            {
                throw Error($"The goal {goal} needs a unit DbspNet has no counterpart of: {unit.Key}");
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

    /// <summary>
    /// A loop as one <c>WITH MUTUALLY RECURSIVE</c> (decision of 2026-12-17): each step of the round a binding, in the
    /// round's order and named as the state table it writes, so that a step reads the steps before it in the same round
    /// and the others' previous round, as the reference's Gauss–Seidel round does; the bindings start empty, as the
    /// reference's typed empty states. A depth of n rounds is <c>RETURN AT RECURSION LIMIT n</c> (the values after n
    /// iterations, or before them if no binding changes any more); fixpoint detection (<c>@Recursive(P, -1)</c>) is the
    /// same with the reference's bound of 10^9 rounds (without a limit DbspNet's own of 10,000 would fail it). Its result
    /// is every member's state, tagged, in the view <c>logicanet_loop_…</c>, and each member's state a view of its own
    /// named as its table, which the final pass reads as it reads the table.
    /// </summary>
    private void Loop(string goal, LoopUnit unit, ImmutableArray<string>.Builder statements)
    {
        Fixpoint loop = unit.Loop;
        if (loop.Component.Style != RecursionStyle.Diamond)
        {
            throw Error($"The goal {goal} needs the recursive component {unit.Key}, of the iterative style; it is not lowered to DbspNet yet.");
        }

        if (loop.Stop is StopWhenNotEmpty)
        {
            throw Error($"The goal {goal} needs the recursive component {unit.Key}, which has a stop condition; it is not lowered to DbspNet yet.");
        }

        if (ViewColumns is null)
        {
            throw Error($"The goal {goal} needs the recursive component {unit.Key}; its state's column types need DbspCompiler.ViewColumns.");
        }

        // The steps that write a member's state, in the round's order (fixpoint detection's snapshots and comparison
        // are the block's own end: no binding changed).
        var steps = loop.Round.Where(static s => s.Kind == StepKind.Step)
            .Select(s => unit.Steps[s].Statement as SqlCreateTableAs
                ?? throw Error($"The goal {goal} needs a step of {unit.Key} DbspNet has no counterpart of: {s.Key}"))
            .Select(static c => (State: c.Table, Query: SqlPrinter.Print(c.Query, SqlTarget.DbspNet)))
            .ToList();
        var initial = unit.Initial.OfType<SqlCreateTableAs>().ToDictionary(static c => c.Table, static c => SqlPrinter.Print(c.Query, SqlTarget.DbspNet), StringComparer.Ordinal);
        if (steps.Count == 0 || steps.Any(s => !initial.ContainsKey(s.State)) || steps.Select(static s => s.State).Distinct(StringComparer.Ordinal).Count() != steps.Count)
        {
            throw Error($"The goal {goal} needs the recursive component {unit.Key}, whose round is not one step per member.");
        }

        // DuckDB's names of tables ignore case, DbspNet's too: two members named so are one table on DuckDB (the
        // reference's runs share it) and one name twice in the block.
        if (steps.Select(static s => s.State).Distinct(StringComparer.OrdinalIgnoreCase).Count() != steps.Count)
        {
            throw Error($"The goal {goal} needs the recursive component {unit.Key}, two members of which differ only in the case of their names: DuckDB holds their states in one table.");
        }

        var types = StateTypes(goal, unit.Key, statements, initial, steps);
        string Columns(string state) => string.Join(", ", types[state].Select(static c => Quoted(c.Name) + " " + c.Type));

        // The block's bindings, then the tagged union of the states: a tag, and each member's columns (named m<i>_<c>,
        // NULL in the other members' rows).
        string loopView = Quoted("logicanet_loop_" + loop.Main);
        string limit = $" (RETURN AT RECURSION LIMIT {Math.Max(loop.Repetitions, 1).ToString(CultureInfo.InvariantCulture)})";
        var bindings = steps.Select(s => $"{s.State} ({Columns(s.State)}) AS (\n{s.Query}\n)");
        var branches = new List<string>();
        for (int i = 0; i < steps.Count; i++)
        {
            var items = new List<string> { $"{i.ToString(CultureInfo.InvariantCulture)} AS logicanet_member" };
            for (int j = 0; j < steps.Count; j++)
            {
                items.AddRange(types[steps[j].State].Select(c => (i == j ? Quoted(c.Name) : $"CAST(NULL AS {c.Type})")
                    + " AS " + TaggedColumn(j, c.Name)));
            }

            branches.Add($"SELECT {string.Join(", ", items)} FROM {steps[i].State}");
        }

        statements.Add($"CREATE VIEW {loopView} AS WITH MUTUALLY RECURSIVE{limit}\n{string.Join(",\n", bindings)}\n{string.Join("\nUNION ALL\n", branches)}");
        for (int i = 0; i < steps.Count; i++)
        {
            string member = i.ToString(CultureInfo.InvariantCulture);
            string items = string.Join(", ", types[steps[i].State].Select(c => TaggedColumn(i, c.Name) + " AS " + Quoted(c.Name)));
            statements.Add($"CREATE VIEW {steps[i].State} AS SELECT {items} FROM {loopView} WHERE logicanet_member = {member}");
        }
    }

    private static string TaggedColumn(int member, string column) =>
        Quoted("m" + member.ToString(CultureInfo.InvariantCulture) + "_" + column);

    // A name as DbspNet reads it (its keywords quoted too: a column named first, key or date).
    private static string Quoted(string name) => SqlPrinter.Name(name, SqlTarget.DbspNet);

    /// <summary>
    /// The column types of a loop's states as DbspNet types them, the types its rounds settle on: the empty states',
    /// then each step's query over the states as typed so far, in the round's order, until a round changes no type
    /// (as <see cref="OneStatement.ProbeTypes"/> asks DuckDB). The block's header fixes them, and the first round's
    /// query over empty states of those types has them too. A DECIMAL whose scale changes from one round to the next
    /// is refused: DuckDB's grows with every product (its state's types never settle, and its values keep their digits
    /// until they overflow), DbspNet caps it, so its types settle and its values would be rounded, silently.
    /// </summary>
    private Dictionary<string, IReadOnlyList<ColumnType>> StateTypes(
        string goal,
        string loop,
        ImmutableArray<string>.Builder program,
        Dictionary<string, string> initial,
        List<(string State, string Query)> steps)
    {
        const string probe = "logicanet_probe";
        IReadOnlyList<ColumnType> Describe(IEnumerable<string> statements)
        {
            try
            {
                return ViewColumns!([.. statements], probe);
            }
            catch (Exception e) when (e is not LogicaCompileException)
            {
                throw Error($"The goal {goal} needs the recursive component {loop}, a step of which DbspNet does not compile: {e.Message}");
            }
        }

        // A state as an empty view of its types (a table cannot have a column of NULL's type, which an empty state has
        // where Logica does not know the type: the round decides it).
        static string Empty(string state, IReadOnlyList<ColumnType> columns) =>
            $"CREATE VIEW {state} AS SELECT {string.Join(", ", columns.Select(static c => (IsNull(c.Type) ? "NULL" : $"CAST(NULL AS {c.Type})") + " AS " + Quoted(c.Name)))} WHERE false";

        // What the loop reads must compile first: an error there is the relation's, not a step's.
        try
        {
            ViewColumns!([.. program, $"CREATE VIEW {probe} AS SELECT 1 AS x"], probe);
        }
        catch (Exception e) when (e is not LogicaCompileException)
        {
            throw Error($"The goal {goal} reads, before the recursive component {loop}, a relation DbspNet does not compile: {e.Message}");
        }

        var types = new Dictionary<string, IReadOnlyList<ColumnType>>(StringComparer.Ordinal);
        foreach (var (state, query) in initial)
        {
            types[state] = Describe([.. program, $"CREATE VIEW {probe} AS {query}"]);
        }

        for (int round = 0; round < 16; round++)
        {
            bool changed = false;
            foreach (var (state, query) in steps)
            {
                var columns = Describe([.. program, .. types.Select(static t => Empty(t.Key, t.Value)), $"CREATE VIEW {probe} AS {query}"]);
                if (round > 0 && ScaleChanged(types[state], columns) is { } change)
                {
                    throw Error($"The goal {goal} needs the recursive component {loop}, whose state holds a DECIMAL whose scale grows from round to round on DuckDB ({change}); DbspNet caps it and would round the values.");
                }

                changed |= !columns.SequenceEqual(types[state]);
                types[state] = columns;
            }

            if (!changed)
            {
                // A column no round types is NULL in every row. DuckDB keeps it of NULL's type; a binding cannot
                // declare that type, so it is INTEGER here: the values are NULL either way.
                return types.ToDictionary(
                    static t => t.Key,
                    static t => (IReadOnlyList<ColumnType>)[.. t.Value.Select(static c => IsNull(c.Type) ? c with { Type = "INTEGER" } : c)],
                    StringComparer.Ordinal);
            }
        }

        throw Error($"The goal {goal} needs the recursive component {loop}, whose state's types do not settle.");
    }

    private static bool IsNull(string type) => string.Equals(type, "NULL", StringComparison.OrdinalIgnoreCase);

    // A column that was a DECIMAL (or held one) and now has DECIMALs of other scales, as "before then after"; null when
    // none. A column that becomes a DECIMAL (an INTEGER widened) has not changed its scale.
    private static string? ScaleChanged(IReadOnlyList<ColumnType> before, IReadOnlyList<ColumnType> after)
    {
        for (int i = 0; i < Math.Min(before.Count, after.Count); i++)
        {
            var was = DecimalType().Matches(before[i].Type).Select(static m => m.Groups[2].Value).ToList();
            var now = DecimalType().Matches(after[i].Type).Select(static m => m.Groups[2].Value).ToList();
            if (was.Count > 0 && was.Count == now.Count && !was.SequenceEqual(now))
            {
                return $"{before[i].Type} then {after[i].Type}";
            }
        }

        return null;
    }

    [GeneratedRegex(@"DECIMAL\((\d+)\s*,\s*(\d+)\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DecimalType();

    private static DbspProgram Failed(string goal, LogicaCompileException error) => new(goal, error, [], [], null);

    private static LogicaCompileException Error(string message) => new(message, default);

    private static string FirstLine(string text)
    {
        int end = text.IndexOf('\n', StringComparison.Ordinal);
        return end < 0 ? text : text[..end];
    }
}
