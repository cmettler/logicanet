using System.Collections.Frozen;
using System.Collections.Immutable;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Core;

/// <summary>An element of a body.</summary>
public abstract record Goal;

/// <summary>A predicate the rule reads as a table: <c>T(x, y: 1)</c>.</summary>
public sealed record AtomGoal(string Predicate, Arguments Arguments) : Goal;

/// <summary>
/// A condition on the row: a call of one of <see cref="Operators"/>, such as <c>x &lt; y</c>, <c>a &amp;&amp; b</c>,
/// <c>x ~ Num</c>, or an <c>IsNull(...)</c> written by the user.
/// </summary>
public sealed record ConstraintGoal(string Operator, Arguments Arguments) : Goal
{
    /// <summary>The predicate names the reference treats as conditions rather than tables
    /// (<c>compiler/rule_translate.py:592-596</c>).</summary>
    public static FrozenSet<string> Operators { get; } = new[]
    {
        "<=", "<", ">", ">=", "!=", "&&", "||", "!", "IsNull", "Like", "Constraint", "is", "is not", "~",
    }.ToFrozenSet(StringComparer.Ordinal);
}

/// <summary><c>~P</c>: no row satisfies the body. <c>A =&gt; B</c> is <c>~(A, ~B)</c>.</summary>
/// <param name="Body">The negated conjunction.</param>
/// <param name="Text">The negation's text.</param>
public sealed record NotGoal(Body Body, SourceSpan Text) : Goal;

/// <summary><c>left == right</c>: binds a variable, destructures a record, or compares.</summary>
public sealed record UnifyGoal(Term Left, Term Right) : Goal;

/// <summary><c>element in list</c>: one row per element.</summary>
public sealed record InGoal(Term Element, Term List) : Goal;

/// <summary>A conjunction nested in a body. Occurs only inside aggregation and negation bodies (written as
/// <c>(A, B)</c>); the reference cannot compile it.</summary>
public sealed record AndGoal(Body Body) : Goal;

/// <summary>A disjunction. Rule bodies are in DNF, so this occurs only inside aggregation and negation bodies, where
/// the reference rejects it ("Disjunction is disallowed inside of aggregation and negation").</summary>
public sealed record OrGoal(ImmutableArray<Goal> Disjuncts) : Goal;
