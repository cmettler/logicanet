using System.Collections.Immutable;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Core;

/// <summary>
/// Rung 2, the core program: the parsed program as clauses whose negation and aggregation are explicit nodes
/// (<see cref="NotGoal"/>, <see cref="NotTerm"/>, <see cref="AggregateTerm"/>, <see cref="Aggregate"/>) instead of
/// the reference's encodings, and whose body goals say what they are (table, condition, unification, inclusion).
/// </summary>
/// <remarks>
/// Lossless: <see cref="CoreRaising"/> turns a core program back into exactly the syntax tree it was lowered from.
/// Every node keeps the source text (<see cref="SourceSpan"/>) of the syntax node it came from, so errors found
/// later can point at the program.
/// </remarks>
/// <param name="Clauses">The rules and annotations, in the parser's order.</param>
public sealed record CoreProgram(ImmutableArray<Clause> Clauses);

/// <summary>A rule, an annotation (a rule whose predicate starts with <c>@</c>), or the body of an aggregation.</summary>
/// <param name="Predicate">The head predicate.</param>
/// <param name="Head">The head's arguments; a functional value is the argument <c>logica_value</c>.</param>
/// <param name="Body">The body; null for a fact.</param>
/// <param name="FullText">The statement text.</param>
/// <param name="Denotations"><c>distinct</c> and the search modalities.</param>
/// <param name="OrderBy">The head's <c>order_by(...)</c> arguments (also present as an <c>@OrderBy</c> clause).</param>
/// <param name="Limit">The head's <c>limit(...)</c> arguments (also present as a <c>@Limit</c> clause).</param>
public sealed record Clause(
    string Predicate,
    Arguments Head,
    Body? Body,
    SourceSpan FullText,
    RuleDenotations Denotations = RuleDenotations.None,
    Arguments? OrderBy = null,
    Arguments? Limit = null)
{
    /// <summary>True for <c>@Name(...)</c>: an annotation, interpreted by the program model.</summary>
    public bool IsAnnotation => Predicate.Length > 0 && Predicate[0] == '@';

    /// <summary>True when the clause is distinct (written, or implied by an aggregating head value).</summary>
    public bool IsDistinct => (Denotations & RuleDenotations.Distinct) != 0;
}

/// <summary>A conjunction of goals: a rule body, or the body of an aggregation or negation.</summary>
public sealed record Body(ImmutableArray<Goal> Goals);

/// <summary>The arguments of an atom, call or head, or the fields of a record term.</summary>
public sealed record Arguments(ImmutableArray<Argument> Items)
{
    /// <summary>No arguments.</summary>
    public static Arguments Empty { get; } = new Arguments(ImmutableArray<Argument>.Empty);
}

/// <summary>
/// One argument: a key and a term, or (in a head) an aggregate.
/// </summary>
/// <param name="Key">Position, name, <c>*</c> for <c>..rest</c>, or <c>logica_value</c>.</param>
/// <param name="Value">The term, unless the argument aggregates.</param>
/// <param name="Aggregate">The aggregate of <c>field? Op= term</c> or of an aggregating head value.</param>
/// <param name="Except">For <c>*</c>: the fields listed before it (<c>colN</c> for positional ones).</param>
public sealed record Argument(FieldKey Key, Term? Value, Aggregate? Aggregate, ImmutableArray<string> Except)
{
    /// <summary>An argument holding a term.</summary>
    public static Argument Of(FieldKey key, Term value) => new Argument(key, value, null, ImmutableArray<string>.Empty);

    /// <summary>An argument holding an aggregate.</summary>
    public static Argument Of(FieldKey key, Aggregate aggregate) => new Argument(key, null, aggregate, ImmutableArray<string>.Empty);
}

/// <summary>A head aggregation: <c>n? += x</c> or <c>F(k) Max= v</c>.</summary>
/// <param name="Function">The aggregating function: <c>Agg+</c> for <c>+</c>, <c>Agg++</c> for <c>++</c>,
/// <c>`*`</c> for <c>*</c>, otherwise the operator as written (<c>Max</c>, <c>ArgMin</c>, a user predicate).</param>
/// <param name="Argument">The aggregated term.</param>
/// <param name="Text">The aggregation's text, e.g. <c>+= 1</c>.</param>
public sealed record Aggregate(string Function, Term Argument, SourceSpan Text);
