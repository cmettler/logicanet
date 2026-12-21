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

        // A table a loop writes that a unit before it creates (the iterative style's levels below the two that take
        // turns) is the loop's state from then on: the unit's view is that state's initial value, named apart.
        var loopWrites = plan.Units.OfType<LoopUnit>()
            .SelectMany(static l => l.Steps.Values.Select(static s => s.Statement).OfType<SqlCreateTableAs>().Select(static c => c.Table))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var initialViews = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (PlanUnit unit in plan.Units)
        {
            if (unit is LoopUnit loop)
            {
                Loop(goal, loop, statements, initialViews);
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
                    SqlCreateTableAs create when loopWrites.Contains(create.Table) =>
                        $"CREATE VIEW {initialViews[create.Table] = Quoted("logicanet_initial_" + create.Table.Trim('"'))} AS {SqlPrinter.Print(create.Query, SqlTarget.DbspNet)}",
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
    private void Loop(string goal, LoopUnit unit, ImmutableArray<string>.Builder statements, Dictionary<string, string> initialViews)
    {
        Fixpoint loop = unit.Loop;
        if (loop.Component.Style is not (RecursionStyle.Diamond or RecursionStyle.Iterative)
            || (loop.Stop is StopWhenConverged && loop.Component.Style != RecursionStyle.Diamond))
        {
            throw Error($"The goal {goal} needs the recursive component {unit.Key}, of a kind not lowered to DbspNet: {loop.Component.Style}, {loop.Stop}.");
        }

        if (ViewColumns is null)
        {
            throw Error($"The goal {goal} needs the recursive component {unit.Key}; its state's column types need DbspCompiler.ViewColumns.");
        }

        // The steps that write a member's state, in the round's order (fixpoint detection's snapshots and comparison
        // are the block's own end: no binding changed).
        var round = loop.Round.Where(static s => s.Kind is StepKind.Step or StepKind.Level).ToList();
        // A member twice in a round (a stop that is the main predicate: the reference's order is [main, stop]) has one
        // statement in rung 7's plan, which runs it once.
        var steps = round
            .Select(s => !unit.Steps.TryGetValue(s, out var sql)
                ? throw Error($"The goal {goal} needs the recursive component {unit.Key}, whose round runs {s.Key} {round.Count(r => r.Key == s.Key)} times; rung 7's plan has one statement for it.")
                : sql.Statement as SqlCreateTableAs
                    ?? throw Error($"The goal {goal} needs a step of {unit.Key} DbspNet has no counterpart of: {s.Key}"))
            .Select(static c => (State: c.Table, Query: SqlPrinter.Print(c.Query, SqlTarget.DbspNet)))
            .ToList();

        // Each state's value before the first round: the diamond's typed empty state, a level a unit before the loop
        // computed (the iterative style), or none (a level the round computes first).
        var initial = unit.Initial.OfType<SqlCreateTableAs>().ToDictionary(static c => c.Table, static c => SqlPrinter.Print(c.Query, SqlTarget.DbspNet), StringComparer.Ordinal);
        foreach (var (state, _) in steps)
        {
            if (initialViews.TryGetValue(state, out string? view))
            {
                initial[state] = $"SELECT * FROM {view}";
            }
        }

        if (steps.Count == 0 || steps.Select(static s => s.State).Distinct(StringComparer.Ordinal).Count() != steps.Count
            || (loop.Component.Style == RecursionStyle.Diamond && steps.Any(s => !initial.ContainsKey(s.State))))
        {
            throw Error($"The goal {goal} needs the recursive component {unit.Key}, whose round is not one step per table it writes.");
        }

        // DuckDB's names of tables ignore case, DbspNet's too: two members named so are one table on DuckDB (the
        // reference's runs share it) and one name twice in the block.
        if (steps.Select(static s => s.State).Distinct(StringComparer.OrdinalIgnoreCase).Count() != steps.Count)
        {
            throw Error($"The goal {goal} needs the recursive component {unit.Key}, two members of which differ only in the case of their names: DuckDB holds their states in one table.");
        }

        var types = StateTypes(goal, unit.Key, statements, initial, steps);
        string Columns(string state) => string.Join(", ", types[state].Select(static c => Quoted(c.Name) + " " + c.Type));
        if (loop.Stop is StopWhenNotEmpty || loop.Component.Style == RecursionStyle.Iterative)
        {
            GatedLoop(unit, steps, [.. round.Select(static s => s.WritesStop)], initial, types, statements);
            return;
        }

        // The block's bindings, then the tagged union of the states: a tag, and each member's columns (named m<i>_<c>,
        // NULL in the other members' rows).
        string loopView = Quoted("logicanet_loop_" + loop.Main);
        string limit = $" (RETURN AT RECURSION LIMIT {Math.Max(loop.Repetitions, 1).ToString(CultureInfo.InvariantCulture)})";
        var bindings = steps.Select(s => $"{s.State} ({Columns(s.State)}) AS (\n{s.Query}\n)");
        Block(loop, limit, [.. bindings], [.. steps.Select(static s => s.State)], types, statements);
    }

    /// <summary>
    /// The view of a loop's block, <c>logicanet_loop_…</c>: its bindings, then every state, tagged (a tag, and each
    /// state's columns, named m&lt;i&gt;_&lt;c&gt;, NULL in the other states' rows); then each state a view of its own
    /// named as its table.
    /// </summary>
    private static void Block(
        Fixpoint loop,
        string limit,
        List<string> bindings,
        List<string> states,
        Dictionary<string, IReadOnlyList<ColumnType>> types,
        ImmutableArray<string>.Builder statements)
    {
        string loopView = Quoted("logicanet_loop_" + loop.Main);
        var branches = new List<string>();
        for (int i = 0; i < states.Count; i++)
        {
            var items = new List<string> { $"{i.ToString(CultureInfo.InvariantCulture)} AS logicanet_member" };
            for (int j = 0; j < states.Count; j++)
            {
                items.AddRange(types[states[j]].Select(c => (i == j ? Quoted(c.Name) : $"CAST(NULL AS {c.Type})")
                    + " AS " + TaggedColumn(j, c.Name)));
            }

            branches.Add($"SELECT {string.Join(", ", items)} FROM {states[i]}");
        }

        statements.Add($"CREATE VIEW {loopView} AS WITH MUTUALLY RECURSIVE{limit}\n{string.Join(",\n", bindings)}\n{string.Join("\nUNION ALL\n", branches)}");
        for (int i = 0; i < states.Count; i++)
        {
            string member = i.ToString(CultureInfo.InvariantCulture);
            string items = string.Join(", ", types[states[i]].Select(c => TaggedColumn(i, c.Name) + " AS " + Quoted(c.Name)));
            statements.Add($"CREATE VIEW {states[i]} AS SELECT {items} FROM {loopView} WHERE logicanet_member = {member}");
        }
    }

    /// <summary>
    /// A loop with a stop condition, or of the iterative style, as one <c>WITH MUTUALLY RECURSIVE</c> that writes
    /// <see cref="Fixpoint.Run"/> as data (decision of 2026-12-17): beside each step's binding, control bindings of one
    /// row hold the round <c>t</c> (0 while the states take their initial values, then one per round), the latch, whether
    /// the stop relation has a row as its last writer left it, and for each step whether it has left the loop. The
    /// first control binding starts a round from the last one (the round counted on, unless every step has left); each
    /// step's binding is its query while the step is in the loop, its own previous value once it has left, its initial
    /// value in round 0; the control binding after it applies the rule of <see cref="Fixpoint.Run"/> to the step's run:
    /// it leaves after its t-th run if t reaches the bound, or if t is a multiple of the cadence and the stop is latched
    /// or the stop relation has a row (which latches it). When every step has left nothing changes and the block ends.
    /// </summary>
    private static void GatedLoop(
        LoopUnit unit,
        List<(string State, string Query)> steps,
        List<bool> writesStop,
        Dictionary<string, string> initial,
        Dictionary<string, IReadOnlyList<ColumnType>> types,
        ImmutableArray<string>.Builder statements)
    {
        Fixpoint loop = unit.Loop;
        int k = steps.Count;
        long bound = Math.Max(Math.Min(loop.Repetitions, 1_000_000_000L), 1);
        bool stops = loop.Stop is StopWhenNotEmpty;
        if (stops && loop.StopCadence == 0)
        {
            throw Error($"The recursive component {unit.Key} has a stop_cadence of 0: its stop would be looked at every 0th round.");
        }

        // Fixpoint.Run's count % StopCadence == 0: a negative cadence is its absolute value there too.
        string cadence = Math.Max(Math.Abs((long)loop.StopCadence), 1).ToString(CultureInfo.InvariantCulture);
        string Control(int j) => Quoted($"logicanet_control_{loop.Main}_{j.ToString(CultureInfo.InvariantCulture)}");
        string Gate(int j) => Quoted($"logicanet_gate_{loop.Main}_{j.ToString(CultureInfo.InvariantCulture)}");
        string Done(int j) => "d" + j.ToString(CultureInfo.InvariantCulture);
        string controlColumns = "t BIGINT, latched BOOLEAN, stop_rows BOOLEAN, "
            + string.Join(", ", Enumerable.Range(0, k).Select(j => Done(j) + " BOOLEAN"));
        string Typed(string state, string query) =>
            $"SELECT {string.Join(", ", types[state].Select(static c => $"CAST(i.{Quoted(c.Name)} AS {c.Type}) AS {Quoted(c.Name)}"))} FROM ({query}) AS i";
        string Empty(string state) =>
            $"SELECT {string.Join(", ", types[state].Select(static c => $"CAST(NULL AS {c.Type}) AS {Quoted(c.Name)}"))} WHERE false";

        var bindings = new List<string>();

        // The round's start: round 0 the first time; then the next round, unless every step has left.
        string allDone = string.Join(" AND ", Enumerable.Range(0, k).Select(j => "c." + Done(j)));
        bindings.Add($"{Control(0)} ({controlColumns}) AS (\n"
            + $"SELECT CAST(0 AS BIGINT) AS t, false AS latched, false AS stop_rows, {string.Join(", ", Enumerable.Range(0, k).Select(j => "false AS " + Done(j)))} WHERE (SELECT COUNT(*) FROM {Control(k)}) = 0\n"
            + $"UNION ALL\nSELECT CASE WHEN {allDone} THEN c.t ELSE c.t + 1 END AS t, c.latched, c.stop_rows, {string.Join(", ", Enumerable.Range(0, k).Select(j => "c." + Done(j)))} FROM {Control(k)} AS c\n)");
        for (int j = 0; j < k; j++)
        {
            var (state, query) = steps[j];
            string before = Control(j);
            string start = initial.TryGetValue(state, out string? q) ? Typed(state, q) : Empty(state);

            // Which branch is the step's: the control row's flags, which change at most three times. The step's branches
            // read them, not the control row, which changes every round: a relation joined with one that changes in
            // every iteration costs DbspNet's nested circuit the iterations so far in each (quadratic in the rounds).
            bindings.Add($"{Gate(j)} (at_start BOOLEAN, running BOOLEAN, kept BOOLEAN) AS (\n"
                + $"SELECT DISTINCT c.t = 0 AS at_start, c.t > 0 AND NOT c.{Done(j)} AS running, c.t > 0 AND c.{Done(j)} AS kept FROM {before} AS c\n)");
            bindings.Add($"{state} ({string.Join(", ", types[state].Select(static c => Quoted(c.Name) + " " + c.Type))}) AS (\n"
                + $"SELECT i.* FROM ({start}) AS i, {Gate(j)} AS g WHERE g.at_start\n"
                + $"UNION ALL\nSELECT b.* FROM (\n{query}\n) AS b, {Gate(j)} AS g WHERE g.running\n"
                + $"UNION ALL\nSELECT o.* FROM {state} AS o, {Gate(j)} AS g WHERE g.kept\n)");

            // The rule of Fixpoint.Run after the step's run (it ran when the round is past 0 and it had not left).
            string ran = $"(c.t > 0 AND NOT c.{Done(j)})";
            // Whether the stop relation has a row: a value that changes when that does, not with the relation's size.
            string stopRows = writesStop[j] ? $"(CASE WHEN {ran} THEN (SELECT COUNT(*) > 0 FROM {state}) ELSE c.stop_rows END)" : "c.stop_rows";
            string atBound = $"({ran} AND c.t >= {bound.ToString(CultureInfo.InvariantCulture)})";
            string atStop = stops ? $"({ran} AND NOT {atBound} AND c.t % {cadence} = 0 AND (c.latched OR {stopRows}))" : "false";
            var items = new List<string> { "c.t", $"(c.latched OR {atStop}) AS latched", $"{stopRows} AS stop_rows" };
            items.AddRange(Enumerable.Range(0, k).Select(i => i == j ? $"(c.{Done(i)} OR {atBound} OR {atStop}) AS {Done(i)}" : "c." + Done(i)));
            bindings.Add($"{Control(j + 1)} ({controlColumns}) AS (\nSELECT {string.Join(", ", items)} FROM {before} AS c\n)");
        }

        // Round 0, then at most the bound's rounds, then one that changes nothing.
        string limit = $" (RETURN AT RECURSION LIMIT {(bound + 3).ToString(CultureInfo.InvariantCulture)})";
        Block(loop, limit, bindings, [.. steps.Select(static s => s.State)], types, statements);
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
    /// until they overflow), DbspNet caps it, so its types settle and its values would be rounded, silently. A DECIMAL
    /// whose width still grows after the first round, its scale kept, is DECIMAL(38, scale) at once (<see
    /// cref="WidestDecimals"/>).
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

        // The initial values' types; a state without one (a level the round computes first) is typed by its step.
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
                if (round > 0 && types.TryGetValue(state, out var was))
                {
                    if (ScaleChanged(was, columns) is { } change)
                    {
                        throw Error($"The goal {goal} needs the recursive component {loop}, whose state holds a DECIMAL whose scale grows from round to round on DuckDB ({change}); DbspNet caps it and would round the values.");
                    }

                    columns = WidestDecimals(was, columns);
                }

                changed |= !types.TryGetValue(state, out var known) || !columns.SequenceEqual(known);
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

    // A column whose DECIMALs still widen after the first round (their scales kept: x + 0.5 adds a digit before the point
    // each round, as DuckDB types it) as DECIMAL(38, scale), DuckDB's widest, so its types settle: DuckDB's state widens
    // the same way round after round, its values never overflow before the width is 38, and at 38 they overflow at the
    // same values. Only the column's type differs, not its rows.
    private static IReadOnlyList<ColumnType> WidestDecimals(IReadOnlyList<ColumnType> before, IReadOnlyList<ColumnType> after)
    {
        ColumnType[]? widened = null;
        for (int i = 0; i < Math.Min(before.Count, after.Count); i++)
        {
            var was = DecimalType().Matches(before[i].Type).Select(static m => m.Groups[1].Value).ToList();
            var now = DecimalType().Matches(after[i].Type).Select(static m => m.Groups[1].Value).ToList();
            if (was.Count > 0 && was.Count == now.Count && !was.SequenceEqual(now))
            {
                widened ??= [.. after];
                widened[i] = after[i] with { Type = DecimalType().Replace(after[i].Type, static m => $"DECIMAL(38,{m.Groups[2].Value})") };
            }
        }

        return widened ?? after;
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
