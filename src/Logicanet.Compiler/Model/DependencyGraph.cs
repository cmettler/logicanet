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
// Ported to C# for Logicanet from compiler/functors.py (Functors.BuildDirectArgsOf, ArgsOf); changed from the
// original: strongly connected components instead of a dense transitive closure.

using System.Collections.Immutable;
using Logicanet.Compiler.Core;

namespace Logicanet.Compiler.Model;

/// <summary>
/// Which predicates each predicate mentions, and the recursion they form.
/// </summary>
/// <remarks>
/// <para><see cref="Direct"/> is the reference's <c>direct_args_of</c>: every predicate name in the head arguments
/// and bodies of a predicate's clauses (annotation clauses included), built-in function names and the
/// <c>IsNull</c>, <c>Combine</c>, <c>Min</c> of a negation too, because the reference collects every
/// <c>predicate_name</c> of the syntax tree. Names that no clause defines have no edges, so they do not change the
/// recursion.</para>
/// <para>As in the reference's <c>UnfoldRecursion</c>, the orbits of <c>@Recursive</c> count as mentions: an annotated
/// predicate mentions its satellites and its stop predicate, a satellite its master
/// (<see cref="RecursionAnalysis.Orbits"/>), so that they join its recursive component.</para>
/// <para><see cref="Closure"/> is the reference's <c>args_of</c>; a predicate is recursive when it is in its own
/// closure. Here both come from the strongly connected components (Tarjan), computed once: O(predicates + mentions)
/// plus the size of the closures, where the reference squares a dense matrix until it is stable.</para>
/// </remarks>
public sealed class DependencyGraph
{
    private readonly Dictionary<string, int> componentOf;
    private readonly ImmutableArray<ImmutableSortedSet<string>> closures;

    private DependencyGraph(
        ImmutableDictionary<string, ImmutableSortedSet<string>> direct,
        ImmutableArray<ImmutableArray<string>> components,
        Dictionary<string, int> componentOf,
        ImmutableArray<ImmutableSortedSet<string>> closures)
    {
        Direct = direct;
        Components = components;
        this.componentOf = componentOf;
        this.closures = closures;
    }

    /// <summary>For each defined predicate, the names its clauses mention.</summary>
    public ImmutableDictionary<string, ImmutableSortedSet<string>> Direct { get; }

    /// <summary>The strongly connected components of the defined predicates, every component after the components
    /// it depends on.</summary>
    public ImmutableArray<ImmutableArray<string>> Components { get; }

    /// <summary>Everything <paramref name="predicate"/> mentions directly or through the predicates it mentions.</summary>
    public ImmutableSortedSet<string> Closure(string predicate) =>
        componentOf.TryGetValue(predicate, out int component) ? closures[component] : ImmutableSortedSet<string>.Empty;

    /// <summary>True when <paramref name="predicate"/> depends on itself.</summary>
    public bool IsRecursive(string predicate) => Closure(predicate).Contains(predicate);

    /// <summary>The component of a defined predicate: its index in <see cref="Components"/>.</summary>
    public int ComponentOf(string predicate) => componentOf[predicate];

    /// <summary>Builds the graph of the clauses' head predicates.</summary>
    /// <param name="clauses">The clauses.</param>
    /// <param name="orbits">More names a defined predicate mentions: the orbits of <c>@Recursive</c>.</param>
    public static DependencyGraph Build(
        IReadOnlyList<Clause> clauses, IReadOnlyDictionary<string, ImmutableArray<string>>? orbits = null)
    {
        ArgumentNullException.ThrowIfNull(clauses);

        // Defined predicates in order of first appearance, and what their clauses mention.
        var mentions = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var predicates = new List<string>();
        foreach (Clause clause in clauses)
        {
            if (!mentions.TryGetValue(clause.Predicate, out HashSet<string>? names))
            {
                names = new HashSet<string>(StringComparer.Ordinal);
                mentions[clause.Predicate] = names;
                predicates.Add(clause.Predicate);
            }

            References.Collect(clause, names);
        }

        if (orbits is not null)
        {
            foreach (var (predicate, names) in mentions)
            {
                if (orbits.TryGetValue(predicate, out ImmutableArray<string> extra))
                {
                    names.UnionWith(extra);
                }
            }
        }

        var index = new Dictionary<string, int>(predicates.Count, StringComparer.Ordinal);
        for (int i = 0; i < predicates.Count; i++)
        {
            index[predicates[i]] = i;
        }

        var edges = new int[predicates.Count][];
        for (int i = 0; i < predicates.Count; i++)
        {
            edges[i] = [.. mentions[predicates[i]].Where(index.ContainsKey).Select(n => index[n]).Order()];
        }

        int[] component = StronglyConnectedComponents(edges, out int count);

        // Tarjan numbers components so that every component comes after those it reaches: closures in that order.
        var members = new List<string>[count];
        for (int c = 0; c < count; c++)
        {
            members[c] = [];
        }

        for (int i = 0; i < predicates.Count; i++)
        {
            members[component[i]].Add(predicates[i]);
        }

        var closures = new ImmutableSortedSet<string>[count];
        for (int c = 0; c < count; c++)
        {
            var closure = new HashSet<string>(StringComparer.Ordinal);
            foreach (string member in members[c])
            {
                closure.UnionWith(mentions[member]);
                foreach (int target in edges[index[member]])
                {
                    if (component[target] != c)
                    {
                        closure.UnionWith(closures[component[target]]);
                    }
                }
            }

            closures[c] = closure.ToImmutableSortedSet(StringComparer.Ordinal);
        }

        var componentOf = new Dictionary<string, int>(predicates.Count, StringComparer.Ordinal);
        for (int i = 0; i < predicates.Count; i++)
        {
            componentOf[predicates[i]] = component[i];
        }

        return new DependencyGraph(
            mentions.ToImmutableDictionary(static kv => kv.Key, static kv => kv.Value.ToImmutableSortedSet(StringComparer.Ordinal), StringComparer.Ordinal),
            [.. members.Select(static m => m.ToImmutableArray())],
            componentOf,
            [.. closures]);
    }

    // Tarjan's algorithm without recursion. Components are numbered in the order they complete, which puts every
    // component after all components reachable from it.
    private static int[] StronglyConnectedComponents(int[][] edges, out int count)
    {
        int n = edges.Length;
        int[] order = new int[n];
        int[] low = new int[n];
        int[] component = new int[n];
        bool[] onStack = new bool[n];
        Array.Fill(order, -1);
        var stack = new Stack<int>();
        var work = new Stack<(int Node, int Next)>();
        int counter = 0;
        count = 0;
        for (int root = 0; root < n; root++)
        {
            if (order[root] >= 0)
            {
                continue;
            }

            work.Push((root, 0));
            while (work.Count > 0)
            {
                var (node, next) = work.Pop();
                if (next == 0)
                {
                    order[node] = low[node] = counter++;
                    stack.Push(node);
                    onStack[node] = true;
                }
                else
                {
                    // Returning from edges[node][next - 1].
                    int child = edges[node][next - 1];
                    low[node] = Math.Min(low[node], low[child]);
                }

                bool descended = false;
                for (int e = next; e < edges[node].Length; e++)
                {
                    int target = edges[node][e];
                    if (order[target] < 0)
                    {
                        work.Push((node, e + 1));
                        work.Push((target, 0));
                        descended = true;
                        break;
                    }

                    if (onStack[target])
                    {
                        low[node] = Math.Min(low[node], order[target]);
                    }
                }

                if (descended || low[node] != order[node])
                {
                    continue;
                }

                int member;
                do
                {
                    member = stack.Pop();
                    onStack[member] = false;
                    component[member] = count;
                }
                while (member != node);
                count++;
            }
        }

        return component;
    }
}

/// <summary>The predicate names a clause mentions, as the reference collects them from its syntax tree.</summary>
internal static class References
{
    public static void Collect(Clause clause, HashSet<string> names)
    {
        Collect(clause.Head, names);
        if (clause.Body is not null)
        {
            Collect(clause.Body, names);
        }
    }

    private static void Collect(Body body, HashSet<string> names)
    {
        foreach (Goal goal in body.Goals)
        {
            Collect(goal, names);
        }
    }

    private static void Collect(Goal goal, HashSet<string> names)
    {
        switch (goal)
        {
            case AtomGoal atom:
                names.Add(atom.Predicate);
                Collect(atom.Arguments, names);
                break;
            case ConstraintGoal constraint:
                names.Add(constraint.Operator);
                Collect(constraint.Arguments, names);
                break;
            case NotGoal not:
                Negation(not.Body, names);
                break;
            case UnifyGoal unify:
                Collect(unify.Left, names);
                Collect(unify.Right, names);
                break;
            case InGoal inclusion:
                Collect(inclusion.Element, names);
                Collect(inclusion.List, names);
                break;
            case AndGoal and:
                Collect(and.Body, names);
                break;
            case OrGoal or:
                foreach (Goal disjunct in or.Disjuncts)
                {
                    Collect(disjunct, names);
                }

                break;
        }
    }

    private static void Collect(Arguments arguments, HashSet<string> names)
    {
        foreach (Argument argument in arguments.Items)
        {
            if (argument.Value is not null)
            {
                Collect(argument.Value, names);
            }

            if (argument.Aggregate is not null)
            {
                names.Add(argument.Aggregate.Function);
                Collect(argument.Aggregate.Argument, names);
            }
        }
    }

    private static void Collect(Term term, HashSet<string> names)
    {
        switch (term)
        {
            case PredicateTerm predicate:
                names.Add(predicate.Predicate);
                break;
            case ListTerm list:
                foreach (Term element in list.Elements)
                {
                    Collect(element, names);
                }

                break;
            case CallTerm call:
                names.Add(call.Function);
                Collect(call.Arguments, names);
                break;
            case RecordTerm record:
                Collect(record.Fields, names);
                break;
            case SubscriptTerm subscript:
                Collect(subscript.Record, names);
                break;
            case IfTerm @if:
                foreach (IfBranch branch in @if.Branches)
                {
                    Collect(branch.Condition, names);
                    Collect(branch.Consequence, names);
                }

                Collect(@if.Otherwise, names);
                break;
            case AggregateTerm aggregate:
                // The combine is the rule Combine(logica_value? Function= argument) :- body.
                names.Add("Combine");
                names.Add(aggregate.Function);
                Collect(aggregate.Argument, names);
                if (aggregate.Body is not null)
                {
                    Collect(aggregate.Body, names);
                }

                break;
            case NotTerm not:
                Negation(not.Body, names);
                break;
        }
    }

    // ~P is IsNull(combine Min= 1 :- P) in the reference's tree.
    private static void Negation(Body body, HashSet<string> names)
    {
        names.Add("IsNull");
        names.Add("Combine");
        names.Add("Min");
        Collect(body, names);
    }
}
