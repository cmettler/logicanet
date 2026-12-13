using System.Collections.Immutable;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Core;

/// <summary>
/// An expression. <see cref="Heritage"/> is its source text; it is null where the parser synthesised the node.
/// </summary>
public abstract record Term(SourceSpan? Heritage);

/// <summary>A variable; multi-body aggregation names some by position.</summary>
public sealed record VariableTerm(FieldKey Name, SourceSpan? Heritage) : Term(Heritage);

/// <summary>A number, as written (<c>1e3</c>, <c>-5</c>, <c>inf</c>).</summary>
public sealed record NumberTerm(string Text, SourceSpan? Heritage) : Term(Heritage);

/// <summary>A string.</summary>
public sealed record StringTerm(string Value, SourceSpan? Heritage) : Term(Heritage);

/// <summary><c>true</c> or <c>false</c>.</summary>
public sealed record BoolTerm(bool Value, SourceSpan? Heritage) : Term(Heritage);

/// <summary><c>null</c>.</summary>
public sealed record NullTerm(SourceSpan? Heritage) : Term(Heritage);

/// <summary>A list <c>[a, b]</c>.</summary>
public sealed record ListTerm(ImmutableArray<Term> Elements, SourceSpan? Heritage) : Term(Heritage);

/// <summary>A predicate as a value: a functor argument, an annotation subject, <c>nil</c>.</summary>
public sealed record PredicateTerm(string Predicate, SourceSpan? Heritage) : Term(Heritage);

/// <summary>
/// A call: an operator (<c>+</c>, <c>==</c>, <c>-&gt;</c>), a built-in function (<c>Element</c>, <c>Size</c>), or the
/// value of a predicate (<c>F(x)</c> for <c>F(x, logica_value: v)</c>). Which one depends on the function table, so the
/// program model decides.
/// </summary>
public sealed record CallTerm(string Function, Arguments Arguments, SourceSpan? Heritage) : Term(Heritage);

/// <summary>A record <c>{a: 1, b: x}</c>.</summary>
public sealed record RecordTerm(Arguments Fields, SourceSpan? Heritage) : Term(Heritage);

/// <summary>Field access <c>r.field</c>.</summary>
public sealed record SubscriptTerm(Term Record, string Field, SourceSpan? Heritage) : Term(Heritage);

/// <summary><c>if c1 then t1 else if c2 then t2 else t3</c>.</summary>
public sealed record IfTerm(ImmutableArray<IfBranch> Branches, Term Otherwise, SourceSpan? Heritage) : Term(Heritage);

/// <summary>One <c>if ... then ...</c> branch.</summary>
public sealed record IfBranch(Term Condition, Term Consequence);

/// <summary>
/// An aggregation over a body, in any of its spellings: <c>combine Op= t :- body</c>, <c>x Op= (t :- body)</c>,
/// <c>Op{t :- body}</c>.
/// </summary>
/// <param name="Function">The aggregating function, as in <see cref="Aggregate.Function"/>.</param>
/// <param name="Argument">The aggregated term.</param>
/// <param name="Body">The body; null for <c>combine Op= t</c> without one.</param>
/// <param name="FullText">The aggregation's text without a leading <c>combine</c>.</param>
/// <param name="Heritage">The whole term's text.</param>
public sealed record AggregateTerm(string Function, Term Argument, Body? Body, SourceSpan FullText, SourceSpan? Heritage)
    : Term(Heritage);

/// <summary><c>~P</c> used as a value: true when no row satisfies the body.</summary>
/// <param name="Body">The negated conjunction.</param>
/// <param name="Text">The negation's text.</param>
/// <param name="Heritage">The term's text.</param>
public sealed record NotTerm(Body Body, SourceSpan Text, SourceSpan? Heritage) : Term(Heritage);
