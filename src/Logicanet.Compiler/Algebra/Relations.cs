using System.Collections.Immutable;
using Logicanet.Compiler.Queries;
using Logicanet.Compiler.Types;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Algebra;

/// <summary>How often a relation is evaluated and where it lives when it is read as a table (report 10 §2): the
/// reference's CTE, <c>@Ground</c> and <c>@NoWith</c> decisions. A relation rung 5 injects is not read as a table
/// (<see cref="RelationNode.Injectable"/>).</summary>
public enum Placement
{
    /// <summary>A CTE: evaluated once per statement that reaches it (the default).</summary>
    Shared,

    /// <summary><c>@Ground</c>: evaluated once per plan into a table that stays.</summary>
    Stored,

    /// <summary><c>@NoWith</c>: evaluated anew at every reference.</summary>
    Expanded,

    /// <summary>No rules: a table of the database.</summary>
    External,

    /// <summary>Owned by a <see cref="Fixpoint"/>: the state, a level or a snapshot of a loop.</summary>
    LoopState,
}

/// <summary>Where a relation is stored: the table, <c>CREATE OR REPLACE</c> or <c>CREATE</c>, and a file it is copied
/// to after each write.</summary>
public sealed record StoredTable(string Name, bool Overwrite, string? CopyTo);

/// <summary>The copy of a member's state a fixpoint detection compares the state with (the reference's
/// <c>X_before</c>).</summary>
public sealed record SnapshotRelation(string Member) : RelationRef
{
    /// <inheritdoc/>
    public override string Key => $"Before({Member})";
}

/// <summary>The relation of a fixpoint detection: one row when no member changed in the last round (the reference's
/// <c>X_fixpoint</c>).</summary>
public sealed record ConvergedRelation(string Main) : RelationRef
{
    /// <inheritdoc/>
    public override string Key => $"Converged({Main})";
}

/// <summary>
/// A relation of the program (report 10 §6.1): what a <see cref="RelationRef"/> of rung 5 resolves to. Its body is the
/// union of its rules' operators (each a conjunctive query of rung 5 lowered), then <c>@OrderBy</c>/<c>@Limit</c>.
/// </summary>
public sealed class RelationNode
{
    internal RelationNode(
        RelationRef relation,
        string predicate,
        ImmutableArray<QueryContext> contexts,
        ImmutableArray<RuleQuery> rules,
        ImmutableArray<FieldKey> columns,
        Operator? body,
        Placement placement,
        bool injectable,
        StoredTable? table,
        ImmutableArray<string> orderBy,
        long? limit,
        LogicaCompileException? orderError,
        LogicaCompileException? error,
        bool isTypeError)
    {
        Ref = relation;
        Predicate = predicate;
        Contexts = contexts;
        Rules = rules;
        Columns = columns;
        Body = body;
        Placement = placement;
        Injectable = injectable;
        Table = table;
        OrderBy = orderBy;
        Limit = limit;
        OrderError = orderError;
        Error = error;
        IsTypeError = isTypeError;
    }

    /// <summary>Rung 5's reference.</summary>
    public RelationRef Ref { get; }

    /// <summary>The predicate whose rules make the relation (the member of a state or level, the helper).</summary>
    public string Predicate { get; }

    /// <summary>The instances of the clauses that make it, in program order.</summary>
    public ImmutableArray<QueryContext> Contexts { get; }

    /// <summary>The rules, in program order, nil ones included.</summary>
    public ImmutableArray<RuleQuery> Rules { get; }

    /// <summary>The columns: the select list of the first rule that compiled.</summary>
    public ImmutableArray<FieldKey> Columns { get; }

    /// <summary>The operators; null for an external table, or when <see cref="Error"/> is set.</summary>
    public Operator? Body { get; }

    /// <summary>How the relation is placed when it is read.</summary>
    public Placement Placement { get; }

    /// <summary>One rule, not <c>distinct</c>, and nothing that blocks injection: rung 5 injects it into its readers.</summary>
    public bool Injectable { get; }

    /// <summary>The table of a stored or external relation.</summary>
    public StoredTable? Table { get; }

    /// <summary>The arguments of <c>@OrderBy</c>, as written.</summary>
    public ImmutableArray<string> OrderBy { get; }

    /// <summary>The <c>@Limit</c>.</summary>
    public long? Limit { get; }

    /// <summary>The error raised before the rules: an annotation that does not evaluate, the <c>@OrderBy</c> check.</summary>
    internal LogicaCompileException? OrderError { get; }

    /// <summary>The first error compiling the relation by itself raises (the reference's <c>PredicateSql</c> without
    /// what it reads).</summary>
    public LogicaCompileException? Error { get; }

    /// <summary>True when <see cref="Error"/> is a type error of the second type pass.</summary>
    public bool IsTypeError { get; }

    /// <summary>The number of rules left out because they read <c>nil</c>.</summary>
    public int NilRules => Rules.Count(static r => r.IsNil);

    /// <inheritdoc/>
    public override string ToString() => Ref.Key;
}
