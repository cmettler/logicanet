using System.Collections.Immutable;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Core;

/// <summary>
/// Core program (rung 2) back to the syntax tree (rung 1), in the reference's encodings: the inverse of
/// <see cref="CoreLowering"/>. For every parsed program, raising its lowering gives the parser's tree again,
/// node for node (the conservation test).
/// </summary>
public static class CoreRaising
{
    /// <summary>The rules of a core program as the parser writes them.</summary>
    public static ImmutableArray<Rule> Raise(CoreProgram program)
    {
        ArgumentNullException.ThrowIfNull(program);
        var rules = ImmutableArray.CreateBuilder<Rule>(program.Clauses.Length);
        foreach (Clause clause in program.Clauses)
        {
            rules.Add(Raise(clause));
        }

        return rules.MoveToImmutable();
    }

    /// <summary>One clause as the parser writes it.</summary>
    public static Rule Raise(Clause clause)
    {
        ArgumentNullException.ThrowIfNull(clause);
        return new Rule(
            new Call(clause.Predicate, RaiseArguments(clause.Head)),
            clause.Body is null ? null : RaiseBody(clause.Body),
            clause.FullText,
            clause.Denotations,
            clause.OrderBy is null ? null : RaiseArguments(clause.OrderBy),
            clause.Limit is null ? null : RaiseArguments(clause.Limit));
    }

    private static ConjunctionProposition RaiseBody(Body body) => new ConjunctionProposition(RaiseGoals(body.Goals));

    private static ImmutableArray<Proposition> RaiseGoals(ImmutableArray<Goal> goals)
    {
        var propositions = ImmutableArray.CreateBuilder<Proposition>(goals.Length);
        foreach (Goal goal in goals)
        {
            propositions.Add(RaiseGoal(goal));
        }

        return propositions.MoveToImmutable();
    }

    private static Proposition RaiseGoal(Goal goal) =>
        goal switch
        {
            AtomGoal atom => new PredicateProposition(new Call(atom.Predicate, RaiseArguments(atom.Arguments))),
            ConstraintGoal constraint => new PredicateProposition(new Call(constraint.Operator, RaiseArguments(constraint.Arguments))),
            NotGoal not => new PredicateProposition(Negation(not.Body, not.Text)),
            UnifyGoal unify => new UnificationProposition(RaiseTerm(unify.Left), RaiseTerm(unify.Right)),
            InGoal inclusion => new InclusionProposition(RaiseTerm(inclusion.Element), RaiseTerm(inclusion.List)),
            AndGoal and => RaiseBody(and.Body),
            OrGoal or => new DisjunctionProposition(RaiseGoals(or.Disjuncts)),
            _ => throw new InvalidOperationException($"Unexpected goal {goal.GetType().Name}."),
        };

    private static Record RaiseArguments(Arguments arguments)
    {
        if (arguments.Items.IsEmpty)
        {
            return Record.Empty;
        }

        var fieldValues = ImmutableArray.CreateBuilder<FieldValue>(arguments.Items.Length);
        foreach (Argument argument in arguments.Items)
        {
            fieldValues.Add(new FieldValue(
                argument.Key,
                argument.Value is null ? null : RaiseTerm(argument.Value),
                argument.Aggregate is null ? null : RaiseAggregate(argument.Aggregate),
                argument.Except));
        }

        return new Record(fieldValues.MoveToImmutable());
    }

    private static Expression RaiseTerm(Term term)
    {
        SourceSpan? heritage = term.Heritage;
        switch (term)
        {
            case VariableTerm variable:
                return new VariableExpression(variable.Name, heritage);
            case NumberTerm number:
                return new LiteralExpression(new NumberLiteral(number.Text), heritage);
            case StringTerm text:
                return new LiteralExpression(new StringLiteral(text.Value), heritage);
            case BoolTerm boolean:
                return new LiteralExpression(new BoolLiteral(boolean.Value), heritage);
            case NullTerm:
                return new LiteralExpression(NullLiteral.Instance, heritage);
            case PredicateTerm predicate:
                return new LiteralExpression(new PredicateLiteral(predicate.Predicate), heritage);
            case ListTerm list:
            {
                var elements = ImmutableArray.CreateBuilder<Expression>(list.Elements.Length);
                foreach (Term element in list.Elements)
                {
                    elements.Add(RaiseTerm(element));
                }

                return new LiteralExpression(new ListLiteral(elements.MoveToImmutable()), heritage);
            }

            case CallTerm call:
                return new CallExpression(new Call(call.Function, RaiseArguments(call.Arguments)), heritage);
            case RecordTerm record:
                return new RecordExpression(RaiseArguments(record.Fields), heritage);
            case SubscriptTerm subscript:
                return new SubscriptExpression(RaiseTerm(subscript.Record), subscript.Field, heritage);
            case IfTerm @if:
            {
                var ifThens = ImmutableArray.CreateBuilder<IfThen>(@if.Branches.Length);
                foreach (IfBranch branch in @if.Branches)
                {
                    ifThens.Add(new IfThen(RaiseTerm(branch.Condition), RaiseTerm(branch.Consequence)));
                }

                return new ImplicationExpression(ifThens.MoveToImmutable(), RaiseTerm(@if.Otherwise), heritage);
            }

            case AggregateTerm aggregate:
                return new CombineExpression(
                    Combine(aggregate.Function, RaiseTerm(aggregate.Argument), aggregate.Body, aggregate.FullText), heritage);
            case NotTerm not:
                return new CallExpression(Negation(not.Body, not.Text), heritage);
            default:
                throw new InvalidOperationException($"Unexpected term {term.GetType().Name}.");
        }
    }

    // The parser's aggregation: the function called on the argument, with the aggregation's text twice.
    private static Aggregation AggregationOf(string function, Expression argument, SourceSpan text) =>
        new Aggregation(new CallExpression(new Call(function, new Record([FieldValue.Of(FieldKey.Of(0), argument)])), text), text);

    private static Aggregation RaiseAggregate(Aggregate aggregate) =>
        AggregationOf(aggregate.Function, RaiseTerm(aggregate.Argument), aggregate.Text);

    // combine Function= argument :- body, as the distinct rule Combine(logica_value? Function= argument) :- body.
    private static Rule Combine(string function, Expression argument, Body? body, SourceSpan text) =>
        new Rule(
            new Call("Combine", new Record([FieldValue.Of(FieldKey.LogicaValue, AggregationOf(function, argument, text))])),
            body is null ? null : RaiseBody(body),
            text,
            RuleDenotations.Distinct);

    // ~P as the parser writes it: IsNull(combine Min= 1 :- P), the combine and the 1 without source text.
    private static Call Negation(Body body, SourceSpan text) =>
        new Call(
            "IsNull",
            new Record([FieldValue.Of(
                FieldKey.Of(0),
                new CombineExpression(Combine("Min", new LiteralExpression(new NumberLiteral("1"), null), body, text), null))]));
}
