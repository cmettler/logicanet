namespace Logicanet.Compiler.Core;

/// <summary>Walks a core program: every goal and term, parents before children.</summary>
public static class CoreNodes
{
    /// <summary>The goals and terms of a clause: head and body, and everything nested in them.</summary>
    public static IEnumerable<object> Descendants(Clause clause)
    {
        ArgumentNullException.ThrowIfNull(clause);
        var nodes = new List<object>();
        Collect(clause.Head, nodes);
        if (clause.Body is not null)
        {
            Collect(clause.Body, nodes);
        }

        if (clause.OrderBy is not null)
        {
            Collect(clause.OrderBy, nodes);
        }

        if (clause.Limit is not null)
        {
            Collect(clause.Limit, nodes);
        }

        return nodes;
    }

    private static void Collect(Body body, List<object> nodes)
    {
        foreach (Goal goal in body.Goals)
        {
            Collect(goal, nodes);
        }
    }

    private static void Collect(Goal goal, List<object> nodes)
    {
        nodes.Add(goal);
        switch (goal)
        {
            case AtomGoal atom:
                Collect(atom.Arguments, nodes);
                break;
            case ConstraintGoal constraint:
                Collect(constraint.Arguments, nodes);
                break;
            case NotGoal not:
                Collect(not.Body, nodes);
                break;
            case UnifyGoal unify:
                Collect(unify.Left, nodes);
                Collect(unify.Right, nodes);
                break;
            case InGoal inclusion:
                Collect(inclusion.Element, nodes);
                Collect(inclusion.List, nodes);
                break;
            case AndGoal and:
                Collect(and.Body, nodes);
                break;
            case OrGoal or:
                foreach (Goal disjunct in or.Disjuncts)
                {
                    Collect(disjunct, nodes);
                }

                break;
        }
    }

    private static void Collect(Arguments arguments, List<object> nodes)
    {
        foreach (Argument argument in arguments.Items)
        {
            if (argument.Value is not null)
            {
                Collect(argument.Value, nodes);
            }

            if (argument.Aggregate is not null)
            {
                Collect(argument.Aggregate.Argument, nodes);
            }
        }
    }

    private static void Collect(Term term, List<object> nodes)
    {
        nodes.Add(term);
        switch (term)
        {
            case ListTerm list:
                foreach (Term element in list.Elements)
                {
                    Collect(element, nodes);
                }

                break;
            case CallTerm call:
                Collect(call.Arguments, nodes);
                break;
            case RecordTerm record:
                Collect(record.Fields, nodes);
                break;
            case SubscriptTerm subscript:
                Collect(subscript.Record, nodes);
                break;
            case IfTerm @if:
                foreach (IfBranch branch in @if.Branches)
                {
                    Collect(branch.Condition, nodes);
                    Collect(branch.Consequence, nodes);
                }

                Collect(@if.Otherwise, nodes);
                break;
            case AggregateTerm aggregate:
                Collect(aggregate.Argument, nodes);
                if (aggregate.Body is not null)
                {
                    Collect(aggregate.Body, nodes);
                }

                break;
            case NotTerm not:
                Collect(not.Body, nodes);
                break;
        }
    }
}
