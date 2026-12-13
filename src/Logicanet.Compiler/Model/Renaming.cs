// Copyright 2020 Google LLC
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//      http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.
//
// Ported to C# for Logicanet from compiler/functors.py (Walk with ReplacePredicate, WalkWithTaboo with NilCounter);
// changed from the original: typed walks over the core program instead of walks over dictionaries.

using System.Collections.Immutable;
using Logicanet.Compiler.Core;

namespace Logicanet.Compiler.Model;

/// <summary>
/// Predicate names in a clause, where the reference's syntax tree has a <c>predicate_name</c>: the head, atoms and
/// constraints, calls, predicate literals, aggregating functions, and the names a negation (<c>IsNull</c>,
/// <c>Combine</c>, <c>Min</c>) and an aggregation (<c>Combine</c>) use without writing them.
/// </summary>
internal static class Renaming
{
    /// <summary>Renames every predicate name of the clause that <paramref name="map"/> has, as the reference's walk does
    /// over a whole rule. A call renamed to (or from) a constraint operator changes its kind, as lowering would decide
    /// it.</summary>
    public static Clause Rename(Clause clause, IReadOnlyDictionary<string, string> map)
    {
        if (map.Count == 0)
        {
            return clause;
        }

        var renamer = new Renamer(map, clause);
        return clause with
        {
            Predicate = renamer.Name(clause.Predicate),
            Head = renamer.Arguments(clause.Head),
            Body = clause.Body is null ? null : renamer.Body(clause.Body),
            OrderBy = clause.OrderBy is null ? null : renamer.Arguments(clause.OrderBy),
            Limit = clause.Limit is null ? null : renamer.Arguments(clause.Limit),
        };
    }

    /// <summary>
    /// Counts the mentions of <paramref name="names"/> the reference's nil counter sees: everything but predicate
    /// literals and the bodies of aggregations and negations (its taboo keys <c>the_predicate</c> and <c>combine</c>).
    /// </summary>
    public static int CountOutsideCombines(Clause clause, IReadOnlySet<string> names)
    {
        int count = names.Contains(clause.Predicate) ? 1 : 0;
        count += Count(clause.Head, names);
        if (clause.Body is not null)
        {
            count += Count(clause.Body, names);
        }

        if (clause.OrderBy is not null)
        {
            count += Count(clause.OrderBy, names);
        }

        if (clause.Limit is not null)
        {
            count += Count(clause.Limit, names);
        }

        return count;
    }

    private static int Count(Body body, IReadOnlySet<string> names) => body.Goals.Sum(g => Count(g, names));

    private static int Count(Goal goal, IReadOnlySet<string> names) =>
        goal switch
        {
            AtomGoal atom => (names.Contains(atom.Predicate) ? 1 : 0) + Count(atom.Arguments, names),
            ConstraintGoal constraint => (names.Contains(constraint.Operator) ? 1 : 0) + Count(constraint.Arguments, names),
            NotGoal => names.Contains("IsNull") ? 1 : 0,
            UnifyGoal unify => Count(unify.Left, names) + Count(unify.Right, names),
            InGoal inclusion => Count(inclusion.Element, names) + Count(inclusion.List, names),
            AndGoal and => Count(and.Body, names),
            OrGoal or => or.Disjuncts.Sum(d => Count(d, names)),
            _ => 0,
        };

    private static int Count(Arguments arguments, IReadOnlySet<string> names)
    {
        int count = 0;
        foreach (Argument argument in arguments.Items)
        {
            if (argument.Value is not null)
            {
                count += Count(argument.Value, names);
            }

            if (argument.Aggregate is not null)
            {
                count += (names.Contains(argument.Aggregate.Function) ? 1 : 0) + Count(argument.Aggregate.Argument, names);
            }
        }

        return count;
    }

    private static int Count(Term term, IReadOnlySet<string> names) =>
        term switch
        {
            ListTerm list => list.Elements.Sum(e => Count(e, names)),
            CallTerm call => (names.Contains(call.Function) ? 1 : 0) + Count(call.Arguments, names),
            RecordTerm record => Count(record.Fields, names),
            SubscriptTerm subscript => Count(subscript.Record, names),
            IfTerm @if => @if.Branches.Sum(b => Count(b.Condition, names) + Count(b.Consequence, names)) + Count(@if.Otherwise, names),
            NotTerm => names.Contains("IsNull") ? 1 : 0,
            _ => 0, // predicate literals, aggregations, constants, variables
        };

    private sealed class Renamer(IReadOnlyDictionary<string, string> map, Clause clause)
    {
        public string Name(string name) => map.TryGetValue(name, out string? renamed) ? renamed : name;

        public Body Body(Body body) => new([.. body.Goals.Select(Goal)]);

        public Arguments Arguments(Arguments arguments) =>
            new([.. arguments.Items.Select(a => a with
            {
                Value = a.Value is null ? null : Term(a.Value),
                Aggregate = a.Aggregate is null ? null : a.Aggregate with { Function = Name(a.Aggregate.Function), Argument = Term(a.Aggregate.Argument) },
            })]);

        private Goal Goal(Goal goal) =>
            goal switch
            {
                AtomGoal atom => Call(Name(atom.Predicate), Arguments(atom.Arguments)),
                ConstraintGoal constraint => Call(Name(constraint.Operator), Arguments(constraint.Arguments)),
                NotGoal not => Negation(not) with { Body = Body(not.Body) },
                UnifyGoal unify => new UnifyGoal(Term(unify.Left), Term(unify.Right)),
                InGoal inclusion => new InGoal(Term(inclusion.Element), Term(inclusion.List)),
                AndGoal and => new AndGoal(Body(and.Body)),
                OrGoal or => new OrGoal([.. or.Disjuncts.Select(Goal)]),
                _ => goal,
            };

        private static Goal Call(string name, Arguments arguments) =>
            ConstraintGoal.Operators.Contains(name) ? new ConstraintGoal(name, arguments) : new AtomGoal(name, arguments);

        private Term Term(Term term) =>
            term switch
            {
                ListTerm list => list with { Elements = [.. list.Elements.Select(Term)] },
                PredicateTerm predicate => predicate with { Predicate = Name(predicate.Predicate) },
                CallTerm call => call with { Function = Name(call.Function), Arguments = Arguments(call.Arguments) },
                RecordTerm record => record with { Fields = Arguments(record.Fields) },
                SubscriptTerm subscript => subscript with { Record = Term(subscript.Record) },
                IfTerm @if => @if with
                {
                    Branches = [.. @if.Branches.Select(b => new IfBranch(Term(b.Condition), Term(b.Consequence)))],
                    Otherwise = Term(@if.Otherwise),
                },
                AggregateTerm aggregate => Aggregation(aggregate) with
                {
                    Function = Name(aggregate.Function),
                    Argument = Term(aggregate.Argument),
                    Body = aggregate.Body is null ? null : Body(aggregate.Body),
                },
                NotTerm not => Negation(not) with { Body = Body(not.Body) },
                _ => term,
            };

        // The names a negation and an aggregation use without writing them can not be renamed in the core program.
        private T Negation<T>(T node)
        {
            foreach (string hidden in (ReadOnlySpan<string>)["IsNull", "Combine", "Min"])
            {
                if (map.ContainsKey(hidden))
                {
                    throw Hidden(hidden);
                }
            }

            return node;
        }

        private AggregateTerm Aggregation(AggregateTerm aggregate) => map.ContainsKey("Combine") ? throw Hidden("Combine") : aggregate;

        private LogicaCompileException Hidden(string name) =>
            new($"Logicanet can not rename {name} here: a negation or an aggregation uses it implicitly.", clause.FullText);
    }
}
