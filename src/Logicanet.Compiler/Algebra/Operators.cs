using System.Collections.Immutable;
using Logicanet.Compiler.Queries;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Algebra;

/// <summary>
/// An operator of rung 6's relational algebra (report 10 §6.2). Every operator stands for something the reference
/// prints: a rule is <see cref="Read"/>s joined, unnested, filtered, then projected or grouped; a predicate is the
/// <see cref="UnionAll"/> of its rules with an optional <see cref="OrderLimit"/>. Leaves name the relation they read by
/// rung 5's <see cref="RelationRef"/>, so the algebra of a recursion can read the state of its loop without cycles.
/// Scalars are rung 5's <see cref="QueryTerm"/>s: a <see cref="QueryColumn"/> names input number <c>Table</c> of the
/// <see cref="Read"/>s (in FROM order) and a <see cref="QueryUnnest"/> the element of an <see cref="Unnest"/>; a
/// subquery is a <see cref="SubqueryValue"/>.
/// </summary>
public abstract record Operator;

/// <summary>One row without columns: a rule without tables (every fact).</summary>
public sealed record Unit : Operator
{
    /// <summary>The one instance.</summary>
    public static Unit Instance { get; } = new Unit();

    private Unit()
    {
    }
}

/// <summary>No rows with these columns: the initial state of a loop, a subquery over <c>nil</c>.</summary>
public sealed record EmptyRelation(ImmutableArray<FieldKey> Columns) : Operator;

/// <summary>The rows of a relation; <paramref name="Columns"/> are those the reader uses, in the order it bound
/// them.</summary>
public sealed record Read(RelationRef Relation, ImmutableArray<FieldKey> Columns) : Operator
{
    /// <summary>For a DuckDB table function (<see cref="TableFunctionRelation"/>): the arguments of the call, which may
    /// use the columns of the reads before it in a <see cref="Join"/>.</summary>
    public ImmutableArray<KeyValuePair<FieldKey, QueryTerm>> Inputs { get; init; } = [];
}

/// <summary>The product of its inputs, in FROM order (the reference prints a comma list and a WHERE).</summary>
public sealed record Join(ImmutableArray<Read> Inputs) : Operator;

/// <summary>For each input row one row per element of <paramref name="List"/>, which may use the row; the element is
/// <c>QueryUnnest(0, Index)</c>.</summary>
public sealed record Unnest(Operator Input, int Index, QueryTerm List) : Operator;

/// <summary>The input rows for which every conjunct holds (WHERE; the type hints <c>~</c> are not conjuncts).</summary>
public sealed record Filter(Operator Input, ImmutableArray<QueryTerm> Conjuncts) : Operator;

/// <summary>The select list of a rule that is not <c>distinct</c>: one output row per input row.</summary>
public sealed record Project(Operator Input, ImmutableArray<SelectColumn> Columns) : Operator;

/// <summary>A <c>distinct</c> rule: the columns that are not aggregated are the group keys, in select order; without
/// keys exactly one row, also over no input.</summary>
public sealed record GroupBy(Operator Input, ImmutableArray<SelectColumn> Columns) : Operator
{
    /// <summary>The group keys.</summary>
    public IEnumerable<FieldKey> Keys => Columns.Where(static c => !c.IsAggregated).Select(static c => c.Field);
}

/// <summary>The bag union of a predicate's rules, matched by column name (report 10, R11 fixed).</summary>
public sealed record UnionAll(ImmutableArray<Operator> Inputs) : Operator;

/// <summary><c>@OrderBy</c> and <c>@Limit</c> of a predicate; a limit of 0 is a limit (R12 fixed).</summary>
public sealed record OrderLimit(Operator Input, ImmutableArray<OrderKey> Order, long? Limit) : Operator;

/// <summary>A column of <c>@OrderBy</c> and its direction (<c>DESC</c> or <c>ASC</c>, any case), or none.</summary>
public sealed record OrderKey(string Column, string? Direction);

/// <summary>An aggregation or negation (<paramref name="IsNegation"/>) as a correlated scalar subquery: an aggregate
/// over the rows of <paramref name="Body"/> that match the outer row; a negation is <c>IS NULL</c> of it.</summary>
public sealed record SubqueryValue(Operator Body, bool IsNegation) : QueryTerm;

/// <summary>The least fixpoint of a component (F1, <c>mode: "fixpoint"</c>): every member's rules, each reading the
/// members as <see cref="StateRelation"/>s; rung 7 prints one recursive CTE with a tag per member, base rules as its
/// anchor, the others semi-naively as its step.</summary>
/// <param name="Main">The component's main predicate, which names it.</param>
/// <param name="Members">The members, helpers included.</param>
public sealed record NativeFixpoint(string Main, ImmutableArray<NativeMember> Members) : Operator;

/// <summary>A member of a <see cref="NativeFixpoint"/>: its columns and its rules (a <see cref="Project"/> or a
/// <see cref="GroupBy"/> each; an aggregated column's term is the call of <c>Min</c> or <c>Max</c>).</summary>
public sealed record NativeMember(string Member, ImmutableArray<FieldKey> Columns, ImmutableArray<Operator> Rules);

/// <summary>The rows of one member of a native fixpoint, read from the component's CTE.</summary>
public sealed record MemberRows(Read Source, string Member, ImmutableArray<FieldKey> Columns) : Operator;
