using System.Collections.Immutable;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Core;

/// <summary>
/// Syntax tree (rung 1) to core program (rung 2): recovers negation and aggregation from the parser's encodings and
/// classifies body goals. <see cref="CoreRaising"/> is the inverse.
/// </summary>
/// <remarks>
/// <para><b>Negation.</b> The parser writes <c>~P</c> (and <c>A =&gt; B</c> as <c>~(A, ~B)</c>) as
/// <c>IsNull(combine Min= 1 :- P)</c>. That combine, and the literal <c>1</c> in it, are the only nodes the parser
/// creates without source text, so the pattern identifies a negation exactly; an <c>IsNull(combine Min= 1 :- P)</c>
/// written by the user keeps its text and stays a <see cref="ConstraintGoal"/> over an <see cref="AggregateTerm"/>.</para>
/// <para><b>Goals.</b> A predicate call is a <see cref="ConstraintGoal"/> if its name is one of
/// <see cref="ConstraintGoal.Operators"/>, otherwise an <see cref="AtomGoal"/>, as in the reference's
/// <c>ExtractPredicateStructure</c>.</para>
/// <para>Syntax shapes the parser cannot produce (a body that is not a conjunction after DNF, a combine with a
/// different head) raise <see cref="LogicaCompileException"/>; they arise only from renaming tricks such as an
/// imported file defining a predicate named <c>Combine</c>.</para>
/// </remarks>
public static class CoreLowering
{
    /// <summary>Lowers the rules of a parsed file, keeping their order.</summary>
    public static CoreProgram Lower(IReadOnlyList<Rule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        var clauses = ImmutableArray.CreateBuilder<Clause>(rules.Count);
        foreach (Rule rule in rules)
        {
            clauses.Add(Lower(rule));
        }

        return new CoreProgram(clauses.MoveToImmutable());
    }

    /// <summary>Lowers one rule.</summary>
    public static Clause Lower(Rule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return new Clause(
            rule.Head.PredicateName,
            LowerArguments(rule.Head.Record),
            LowerBody(rule.Body, rule.FullText),
            rule.FullText,
            rule.Denotations,
            rule.OrderBy is null ? null : LowerArguments(rule.OrderBy),
            rule.Limit is null ? null : LowerArguments(rule.Limit));
    }

    private static Body? LowerBody(Proposition? body, SourceSpan where) =>
        body switch
        {
            null => null,
            ConjunctionProposition conjunction => new Body(LowerGoals(conjunction.Conjuncts)),
            _ => throw new LogicaCompileException("Expected the body to be a conjunction.", where),
        };

    private static ImmutableArray<Goal> LowerGoals(ImmutableArray<Proposition> propositions)
    {
        var goals = ImmutableArray.CreateBuilder<Goal>(propositions.Length);
        foreach (Proposition proposition in propositions)
        {
            goals.Add(LowerGoal(proposition));
        }

        return goals.MoveToImmutable();
    }

    private static Goal LowerGoal(Proposition proposition) =>
        proposition switch
        {
            PredicateProposition { Call: var call } when Negation(call) is { } negation => new NotGoal(negation.Body, negation.Text),
            PredicateProposition { Call: var call } when ConstraintGoal.Operators.Contains(call.PredicateName) =>
                new ConstraintGoal(call.PredicateName, LowerArguments(call.Record)),
            PredicateProposition { Call: var call } => new AtomGoal(call.PredicateName, LowerArguments(call.Record)),
            UnificationProposition unification => new UnifyGoal(LowerTerm(unification.Left), LowerTerm(unification.Right)),
            InclusionProposition inclusion => new InGoal(LowerTerm(inclusion.Element), LowerTerm(inclusion.List)),
            ConjunctionProposition conjunction => new AndGoal(new Body(LowerGoals(conjunction.Conjuncts))),
            DisjunctionProposition disjunction => new OrGoal(LowerGoals(disjunction.Disjuncts)),
            _ => throw new InvalidOperationException($"Unexpected proposition {proposition.GetType().Name}."),
        };

    private static Arguments LowerArguments(Record record)
    {
        if (record.FieldValues.IsEmpty)
        {
            return Arguments.Empty;
        }

        var arguments = ImmutableArray.CreateBuilder<Argument>(record.FieldValues.Length);
        foreach (FieldValue fieldValue in record.FieldValues)
        {
            arguments.Add(new Argument(
                fieldValue.Field,
                fieldValue.Expression is null ? null : LowerTerm(fieldValue.Expression),
                fieldValue.Aggregation is null ? null : LowerAggregate(fieldValue.Aggregation),
                fieldValue.Except));
        }

        return new Arguments(arguments.MoveToImmutable());
    }

    private static Term LowerTerm(Expression expression)
    {
        SourceSpan? heritage = expression.Heritage;
        switch (expression)
        {
            case LiteralExpression { Literal: var literal }:
                return literal switch
                {
                    NumberLiteral number => new NumberTerm(number.Number, heritage),
                    StringLiteral text => new StringTerm(text.Value, heritage),
                    BoolLiteral boolean => new BoolTerm(boolean.Value, heritage),
                    NullLiteral => new NullTerm(heritage),
                    PredicateLiteral predicate => new PredicateTerm(predicate.PredicateName, heritage),
                    ListLiteral list => new ListTerm(LowerTerms(list.Elements), heritage),
                    _ => throw new InvalidOperationException($"Unexpected literal {literal.GetType().Name}."),
                };
            case VariableExpression variable:
                return new VariableTerm(variable.Name, heritage);
            case CallExpression { Call: var call } when Negation(call) is { } negation:
                return new NotTerm(negation.Body, negation.Text, heritage);
            case CallExpression { Call: var call }:
                return new CallTerm(call.PredicateName, LowerArguments(call.Record), heritage);
            case RecordExpression record:
                return new RecordTerm(LowerArguments(record.Record), heritage);
            case SubscriptExpression subscript:
                return new SubscriptTerm(LowerTerm(subscript.Record), subscript.Symbol, heritage);
            case CombineExpression combine:
                return LowerCombine(combine);
            case ImplicationExpression implication:
            {
                var branches = ImmutableArray.CreateBuilder<IfBranch>(implication.IfThens.Length);
                foreach (IfThen ifThen in implication.IfThens)
                {
                    branches.Add(new IfBranch(LowerTerm(ifThen.Condition), LowerTerm(ifThen.Consequence)));
                }

                return new IfTerm(branches.MoveToImmutable(), LowerTerm(implication.Otherwise), heritage);
            }

            default:
                throw new InvalidOperationException($"Unexpected expression {expression.GetType().Name}.");
        }
    }

    private static ImmutableArray<Term> LowerTerms(ImmutableArray<Expression> expressions)
    {
        var terms = ImmutableArray.CreateBuilder<Term>(expressions.Length);
        foreach (Expression expression in expressions)
        {
            terms.Add(LowerTerm(expression));
        }

        return terms.MoveToImmutable();
    }

    // A head aggregation: the parser's call Op'(0: argument), with the aggregation's own text.
    private static Aggregate LowerAggregate(Aggregation aggregation)
    {
        Call call = aggregation.Expression.Call;
        if (aggregation.Expression.Heritage != aggregation.Heritage
            || call.Record.FieldValues is not [{ Expression: { } argument, Aggregation: null, Except.IsDefaultOrEmpty: true } single]
            || single.Field != FieldKey.Of(0))
        {
            throw new LogicaCompileException("Unexpected shape of an aggregation.", aggregation.Heritage);
        }

        return new Aggregate(call.PredicateName, LowerTerm(argument), aggregation.Heritage);
    }

    // combine Op= t :- body: a distinct rule Combine(logica_value? Op= t) :- body.
    private static AggregateTerm LowerCombine(CombineExpression combine)
    {
        Rule rule = combine.Rule;
        if (rule.Head is not { PredicateName: "Combine", Record.FieldValues: [{ Aggregation: { } aggregation, Except.IsDefaultOrEmpty: true } value] }
            || value.Field != FieldKey.LogicaValue
            || aggregation.Heritage != rule.FullText
            || rule.Denotations != RuleDenotations.Distinct
            || rule.OrderBy is not null
            || rule.Limit is not null)
        {
            throw new LogicaCompileException("Unexpected shape of a combine expression.", combine.Heritage ?? rule.FullText);
        }

        Aggregate aggregate = LowerAggregate(aggregation);
        return new AggregateTerm(aggregate.Function, aggregate.Argument, LowerBody(rule.Body, rule.FullText), rule.FullText, combine.Heritage);
    }

    /// <summary>
    /// The parser's encoding of <c>~P</c>: <c>IsNull(0: combine)</c> where the combine has no source text, is the
    /// distinct rule <c>Combine(logica_value? Min= 1) :- P</c> with the negation's text, and its <c>1</c> has no
    /// source text either.
    /// </summary>
    internal static (Body Body, SourceSpan Text)? Negation(Call call)
    {
        if (call is not { PredicateName: "IsNull", Record.FieldValues: [{ Expression: CombineExpression { Heritage: null, Rule: var rule }, Except.IsDefaultOrEmpty: true } argument] }
            || argument.Field != FieldKey.Of(0)
            || rule is not { Denotations: RuleDenotations.Distinct, OrderBy: null, Limit: null, Body: ConjunctionProposition body }
            || rule.Head is not { PredicateName: "Combine", Record.FieldValues: [{ Aggregation: { } aggregation, Except.IsDefaultOrEmpty: true } value] }
            || value.Field != FieldKey.LogicaValue
            || aggregation.Heritage != rule.FullText
            || aggregation.Expression.Heritage != rule.FullText
            || aggregation.Expression.Call is not { PredicateName: "Min", Record.FieldValues: [{ Except.IsDefaultOrEmpty: true } one] }
            || one.Field != FieldKey.Of(0)
            || one.Expression is not LiteralExpression { Heritage: null, Literal: NumberLiteral { Number: "1" } })
        {
            return null;
        }

        return (new Body(LowerGoals(body.Conjuncts)), rule.FullText);
    }
}
