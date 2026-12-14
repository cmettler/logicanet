using Logicanet.Compiler.Core;

namespace Logicanet.Compiler.Model;

/// <summary>
/// Whether a component in <c>mode: "fixpoint"</c> qualifies for the least fixpoint (decisions of 2026-12-14, F1): its
/// rules must be monotone in its members, so that DuckDB's semi-naive recursion computes them. Every member is
/// <c>distinct</c> (a set), except a <c>_MultBodyAggAux</c> helper, whose rows only feed its owner's aggregation; a
/// member aggregates its head only with <c>Min=</c> or <c>Max=</c>; and no member is read under a negation or inside an
/// aggregation of a body. What does not qualify is a compile error that says why.
/// </summary>
internal static class FixpointCheck
{
    private static readonly HashSet<string> Monotone = new(StringComparer.Ordinal) { "Min", "Max" };

    public static void Check(RecursiveComponent component, IReadOnlyDictionary<string, Predicate> predicates)
    {
        var members = new HashSet<string>(component.Members, StringComparer.Ordinal);
        foreach (string member in component.Members)
        {
            if (!predicates.TryGetValue(member, out Predicate? predicate))
            {
                continue;
            }

            bool helper = member.Contains("_MultBodyAggAux", StringComparison.Ordinal);
            foreach (Clause clause in predicate.Clauses)
            {
                if (!helper && !clause.IsDistinct)
                {
                    throw Refuse(component, $"every member must be distinct (a set); {member} is not", clause);
                }

                foreach (Argument argument in clause.Head.Items)
                {
                    if (argument.Aggregate is { } aggregate && !Monotone.Contains(aggregate.Function))
                    {
                        // As written: the parser names x += y "Agg+".
                        string written = (aggregate.Function.StartsWith("Agg", StringComparison.Ordinal) ? aggregate.Function[3..] : aggregate.Function) + "=";
                        throw Refuse(component, $"a member may aggregate only with Min= or Max=; {member} uses {written}", clause);
                    }
                }

                if (clause.Body is { } body)
                {
                    Body(body, members, component, clause, negated: false, aggregated: false);
                }

                foreach (Argument argument in clause.Head.Items)
                {
                    if (argument.Value is { } value)
                    {
                        Term(value, members, component, clause, negated: false, aggregated: false);
                    }
                    else if (argument.Aggregate is { } aggregate)
                    {
                        Term(aggregate.Argument, members, component, clause, negated: false, aggregated: false);
                    }
                }
            }
        }
    }

    private static void Body(Body body, HashSet<string> members, RecursiveComponent component, Clause clause, bool negated, bool aggregated)
    {
        foreach (Goal goal in body.Goals)
        {
            Goal(goal, members, component, clause, negated, aggregated);
        }
    }

    private static void Goal(Goal goal, HashSet<string> members, RecursiveComponent component, Clause clause, bool negated, bool aggregated)
    {
        switch (goal)
        {
            case AtomGoal atom:
                Read(atom.Predicate, members, component, clause, negated, aggregated);
                Arguments(atom.Arguments, members, component, clause, negated, aggregated);
                break;
            case ConstraintGoal constraint:
                Arguments(constraint.Arguments, members, component, clause, negated, aggregated);
                break;
            case NotGoal not:
                Body(not.Body, members, component, clause, negated: true, aggregated);
                break;
            case UnifyGoal unify:
                Term(unify.Left, members, component, clause, negated, aggregated);
                Term(unify.Right, members, component, clause, negated, aggregated);
                break;
            case InGoal inclusion:
                Term(inclusion.Element, members, component, clause, negated, aggregated);
                Term(inclusion.List, members, component, clause, negated, aggregated);
                break;
            case AndGoal and:
                Body(and.Body, members, component, clause, negated, aggregated);
                break;
            case OrGoal or:
                foreach (Goal disjunct in or.Disjuncts)
                {
                    Goal(disjunct, members, component, clause, negated, aggregated);
                }

                break;
        }
    }

    private static void Arguments(Arguments arguments, HashSet<string> members, RecursiveComponent component, Clause clause, bool negated, bool aggregated)
    {
        foreach (Argument argument in arguments.Items)
        {
            if (argument.Value is { } value)
            {
                Term(value, members, component, clause, negated, aggregated);
            }
        }
    }

    private static void Term(Term term, HashSet<string> members, RecursiveComponent component, Clause clause, bool negated, bool aggregated)
    {
        switch (term)
        {
            case CallTerm call:
                // A member's value called as a function is a read of the member.
                Read(call.Function, members, component, clause, negated, aggregated);
                Arguments(call.Arguments, members, component, clause, negated, aggregated);
                break;
            case ListTerm list:
                foreach (Term element in list.Elements)
                {
                    Term(element, members, component, clause, negated, aggregated);
                }

                break;
            case RecordTerm record:
                Arguments(record.Fields, members, component, clause, negated, aggregated);
                break;
            case SubscriptTerm subscript:
                Term(subscript.Record, members, component, clause, negated, aggregated);
                break;
            case IfTerm conditional:
                foreach (IfBranch branch in conditional.Branches)
                {
                    Term(branch.Condition, members, component, clause, negated, aggregated);
                    Term(branch.Consequence, members, component, clause, negated, aggregated);
                }

                Term(conditional.Otherwise, members, component, clause, negated, aggregated);
                break;
            case AggregateTerm aggregate:
                Term(aggregate.Argument, members, component, clause, negated, aggregated: true);
                if (aggregate.Body is { } body)
                {
                    Body(body, members, component, clause, negated, aggregated: true);
                }

                break;
            case NotTerm not:
                Body(not.Body, members, component, clause, negated: true, aggregated);
                break;
        }
    }

    private static void Read(string predicate, HashSet<string> members, RecursiveComponent component, Clause clause, bool negated, bool aggregated)
    {
        if (!members.Contains(predicate))
        {
            return;
        }

        if (negated)
        {
            throw Refuse(component, $"a member may not be read under a negation; {clause.Predicate} negates {predicate}", clause);
        }

        if (aggregated)
        {
            throw Refuse(component, $"a member may not be read inside an aggregation of a body; {clause.Predicate} aggregates over {predicate}", clause);
        }
    }

    private static LogicaCompileException Refuse(RecursiveComponent component, string why, Clause clause) =>
        new($"Recursive predicate {component.Representative} is in mode \"fixpoint\", which needs monotone rules: {why}. "
            + $"To iterate such rules until nothing changes, write @Recursive({component.Representative}, -1) instead.", clause.FullText);
}
