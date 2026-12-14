using System.Collections.Immutable;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Algebra;

/// <summary>What a statement of a plan does.</summary>
public enum StatementKind
{
    /// <summary>The goal: its rows are the result (and, with <c>@Ground</c>, it is stored first).</summary>
    Goal,

    /// <summary>A stored relation: a table written once.</summary>
    Table,

    /// <summary>A step of a loop, or a level of flat recursion run before the loop.</summary>
    Step,

    /// <summary>A table of the database the plan reads.</summary>
    External,
}

/// <summary>
/// A statement of a plan (report 10 §6.4): a stored relation, a step of a loop or the goal, with the shared relations it
/// reaches without crossing another statement (its CTEs, dependencies first) and the statements it reads.
/// </summary>
public sealed class Statement
{
    internal Statement(
        string key,
        StatementKind kind,
        RelationNode? node,
        LoopStep? step,
        Fixpoint? loop,
        ImmutableArray<RelationNode> ctes,
        ImmutableArray<string> requires,
        StoredTable? table)
    {
        Key = key;
        Kind = kind;
        Node = node;
        Step = step;
        Loop = loop;
        Ctes = ctes;
        Requires = requires;
        Table = table;
    }

    /// <summary>The statement's name: the predicate, <c>Step(m)</c>, <c>Level(m,i)</c>, <c>Before(m)</c>,
    /// <c>Converged(m)</c>, or the external table's name.</summary>
    public string Key { get; }

    /// <summary>What it does.</summary>
    public StatementKind Kind { get; }

    /// <summary>The relation it evaluates; null for an external table and for a fixpoint's comparison.</summary>
    public RelationNode? Node { get; }

    /// <summary>The loop step it runs.</summary>
    public LoopStep? Step { get; }

    /// <summary>The loop the step belongs to.</summary>
    public Fixpoint? Loop { get; }

    /// <summary>The shared relations it evaluates first, dependencies first.</summary>
    public ImmutableArray<RelationNode> Ctes { get; }

    /// <summary>The statements whose tables it reads, sorted.</summary>
    public ImmutableArray<string> Requires { get; }

    /// <summary>The table a stored relation or a stored goal writes, or an external table's name.</summary>
    public StoredTable? Table { get; }

    /// <inheritdoc/>
    public override string ToString() => Key;
}

/// <summary>
/// The part of the program one goal needs (report 10 §6.4): its statements in an order that runs them (what a statement
/// reads before it, a loop as a block), the loops, and what the reference's dump records about the compilation: which
/// relations each relation reads and how they are placed, the rules left out as nil.
/// </summary>
public sealed class Plan
{
    internal Plan(
        string goal,
        LogicaCompileException? error,
        bool isTypeError,
        ImmutableArray<Statement> statements,
        ImmutableArray<Fixpoint> loops,
        ImmutableDictionary<string, ImmutableArray<KeyValuePair<string, Placement>>> reads,
        ImmutableDictionary<string, int> nil)
    {
        Goal = goal;
        Error = error;
        IsTypeError = isTypeError;
        Statements = statements;
        Loops = loops;
        Reads = reads;
        Nil = nil;
    }

    /// <summary>The goal.</summary>
    public string Goal { get; }

    /// <summary>The first error compiling the goal raises, in the reference's order; null when it compiles.</summary>
    public LogicaCompileException? Error { get; }

    /// <summary>True when <see cref="Error"/> is a type error.</summary>
    public bool IsTypeError { get; }

    /// <summary>The statements, in an order that runs them.</summary>
    public ImmutableArray<Statement> Statements { get; }

    /// <summary>The loops of the plan.</summary>
    public ImmutableArray<Fixpoint> Loops { get; }

    /// <summary>For every relation compiled, the relations its rules read, in the order first read, and how each is
    /// placed.</summary>
    public ImmutableDictionary<string, ImmutableArray<KeyValuePair<string, Placement>>> Reads { get; }

    /// <summary>For every relation with rules left out because they read nil, how many.</summary>
    public ImmutableDictionary<string, int> Nil { get; }

    /// <summary>The statements the goal does not read, directly or through others: the other steps of a loop it
    /// reads, and what only they read.</summary>
    public IEnumerable<string> Closure
    {
        get
        {
            var byKey = Statements.ToDictionary(static s => s.Key, StringComparer.Ordinal);
            var reached = new HashSet<string>(StringComparer.Ordinal);
            var stack = new Stack<string>([Goal]);
            while (stack.Count > 0)
            {
                string key = stack.Pop();
                if (reached.Add(key) && byKey.TryGetValue(key, out Statement? statement))
                {
                    foreach (string required in statement.Requires)
                    {
                        stack.Push(required);
                    }
                }
            }

            return Statements.Select(static s => s.Key).Where(k => !reached.Contains(k)).Order(StringComparer.Ordinal);
        }
    }
}
