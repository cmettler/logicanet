// Copyright 2023 Google LLC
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
// Ported to C# for Logicanet from type_inference/research/infer.py (Walk, ExpressionsIterator,
// WalkInitializingVariables); changed from the original.

using System.Collections.Immutable;
using Logicanet.Compiler.Core;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Types;

/// <summary>What an expression node is, as far as inference cares.</summary>
internal enum NodeKind
{
    Variable,
    Number,
    String,
    Bool,
    Null,
    PredicateLiteral,
    List,
    Call,
    Record,
    Subscript,
    If,
    Combine,
}

/// <summary>Which core object an expression node stands for.</summary>
internal enum NodeRole
{
    // A term of the clause.
    Term,

    // The call Agg(argument) of a head aggregation (source: the Aggregate) or of an AggregateTerm.
    AggregateCall,

    // The parser's encoding of a negation: IsNull(combine Min= 1 :- body). Source: the NotGoal or NotTerm.
    NegationCombine,
    NegationMin,
    NegationOne,
}

/// <summary>An argument of a call, an atom, a head or a record: key and expression node. <paramref name="Except"/>:
/// for <c>..r</c> after other fields of an atom, those fields (<c>colN</c> for positional ones), which the row
/// <c>r</c> leaves out.</summary>
internal readonly record struct ShapeArgument(FieldKey Key, int Node, ImmutableArray<string> Except = default);

/// <summary>One expression node of a clause, where the reference keeps a <c>type</c>.</summary>
internal sealed class ShapeNode
{
    public required NodeKind Kind { get; init; }

    public required NodeRole Role { get; init; }

    public required object Source { get; init; }

    public SourceSpan? Heritage { get; init; }

    /// <summary>The function of a call, the name of a predicate literal, the field of a subscript, the value of a
    /// string literal.</summary>
    public string Name { get; init; } = string.Empty;

    public FieldKey VariableName { get; init; }

    public ShapeArgument[] Arguments { get; set; } = [];

    /// <summary>A list's elements; an implication's consequences.</summary>
    public int[] Elements { get; set; } = [];

    /// <summary>A subscript's record; an implication's <c>else</c>; a combine's aggregating call.</summary>
    public int Child { get; set; } = -1;

    /// <summary>The cell of the node in a typing: variables share one per name and scope.</summary>
    public int Cell { get; set; }

    /// <summary>For a call in a shape built by rung 5: what its name is looked up in.</summary>
    public object? Scope { get; init; }

    /// <summary>True for the reference's literal expressions (number, string, bool, null, list, predicate).</summary>
    public bool IsLiteral => Kind is NodeKind.Number or NodeKind.String or NodeKind.Bool or NodeKind.Null
        or NodeKind.List or NodeKind.PredicateLiteral;
}

internal enum ShapeEventKind
{
    // A dictionary whose ExpressionsIterator yields expressions: their parent, visited just before them.
    Yield,

    // A body atom {predicate: ...}: a table, a condition, or the IsNull of a negation.
    Atom,

    // A typed expression dictionary.
    Expression,

    // A conjunct {unification: ...}.
    Unification,

    // A conjunct {inclusion: ...}.
    Inclusion,
}

/// <summary>A dictionary the reference's <c>Walk</c> visits and some <c>Act...</c> function acts on.</summary>
internal readonly record struct ShapeEvent(ShapeEventKind Kind, int A, int B, string? Name, ShapeArgument[]? Arguments, int[]? Nodes)
{
    /// <summary>For an atom in a shape built by rung 5: what its predicate is looked up in.</summary>
    public object? Scope { get; init; }
}

/// <summary>
/// A clause laid out as the reference's type inference walks it: its expression nodes, and the dictionaries of its
/// syntax tree that the inference acts on, in the order of <c>Walk</c> (pre-order, keys in the parser's insertion
/// order). Built once per clause; every typing of the clause reuses it.
/// </summary>
/// <remarks>
/// The core program keeps a negation and an aggregation as nodes of their own; the walk reproduces the parser's
/// encodings (<c>IsNull(combine Min= 1 :- body)</c>, <c>combine Agg= e :- body</c>), whose dictionaries have their own
/// key orders: a negation's combine walks its body before its head (report 08 §9.4).
/// </remarks>
internal sealed class RuleShape
{
    private readonly List<ShapeNode> nodes = [];
    private readonly List<ShapeEvent> events = [];
    private readonly Dictionary<object, int> nodeOfSource = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<int, Body> negationBodies = [];
    private Level level;

    private RuleShape(Clause clause)
    {
        Clause = clause;
        level = new Level();
        Root = level;
        HeadArguments = Arguments(clause.Head);
        if (clause.OrderBy is not null)
        {
            Arguments(clause.OrderBy);
        }

        if (clause.Limit is not null)
        {
            Arguments(clause.Limit);
        }

        if (clause.Body is not null)
        {
            Body(clause.Body);
        }

        AssignCells();
    }

    public Clause Clause { get; }

    public IReadOnlyList<ShapeNode> Nodes => nodes;

    public IReadOnlyList<ShapeEvent> Events => events;

    /// <summary>The head's arguments: the expression, or the aggregating call of an aggregated field.</summary>
    public ShapeArgument[] HeadArguments { get; }

    public int CellCount { get; private set; }

    private Level Root { get; }

    public static RuleShape Of(Clause clause) => new RuleShape(clause);

    /// <summary>A shape laid out elsewhere (rung 5's structures), its cells already assigned.</summary>
    internal static RuleShape FromParts(Clause clause, List<ShapeNode> nodes, List<ShapeEvent> events, int cellCount) =>
        new RuleShape(clause, nodes, events, cellCount);

    private RuleShape(Clause clause, List<ShapeNode> nodes, List<ShapeEvent> events, int cellCount)
    {
        Clause = clause;
        this.nodes = nodes;
        this.events = events;
        level = new Level();
        Root = level;
        HeadArguments = [];
        CellCount = cellCount;
    }

    /// <summary>The node of a term, or of a head aggregate's call; -1 if none.</summary>
    public int NodeOf(object source) => nodeOfSource.TryGetValue(source, out int node) ? node : -1;

    /// <summary>The node that stands for <paramref name="source"/> in <paramref name="role"/>; -1 if none.</summary>
    public int NodeOf(object source, NodeRole role)
    {
        nodesByRole ??= BuildRoleIndex();
        return nodesByRole.TryGetValue(new RoleKey(source, role), out int node) ? node : -1;
    }

    private Dictionary<RoleKey, int>? nodesByRole;

    private Dictionary<RoleKey, int> BuildRoleIndex()
    {
        var index = new Dictionary<RoleKey, int>();
        for (int i = 0; i < nodes.Count; i++)
        {
            index.TryAdd(new RoleKey(nodes[i].Source, nodes[i].Role), i);
        }

        return index;
    }

    private readonly struct RoleKey(object source, NodeRole role) : IEquatable<RoleKey>
    {
        private readonly object source = source;
        private readonly NodeRole role = role;

        public bool Equals(RoleKey other) => ReferenceEquals(source, other.source) && role == other.role;

        public override bool Equals(object? obj) => obj is RoleKey other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(source), role);
    }

    private ShapeArgument[] Arguments(Arguments arguments)
    {
        var result = new ShapeArgument[arguments.Items.Length];
        for (int i = 0; i < result.Length; i++)
        {
            Argument argument = arguments.Items[i];
            int node = argument.Value is not null
                ? Allocate(argument.Value)
                : AllocateCall(argument.Aggregate!.Function, argument.Aggregate.Argument, argument.Aggregate.Text, argument.Aggregate);
            result[i] = new ShapeArgument(argument.Key, node, argument.Except);

            // {field, value: {expression: e}} or {field, value: {aggregation: {expression: call}}}: the dictionary
            // holding the expression yields it.
            Yield(node);
            Visit(node);
        }

        return result;
    }

    private void Body(Body body)
    {
        foreach (Goal goal in body.Goals)
        {
            Goal(goal);
        }
    }

    private void Goal(Goal goal)
    {
        switch (goal)
        {
            case AtomGoal atom:
                Atom(atom.Predicate, atom.Arguments);
                break;
            case ConstraintGoal constraint:
                Atom(constraint.Operator, constraint.Arguments);
                break;
            case NotGoal not:
            {
                // {predicate: {IsNull, record: {field_value: [{0, value: {expression: combine}}]}}}.
                int at = events.Count;
                events.Add(default);
                int combine = AllocateNegation(not.Body, not.Text, not);
                events[at] = new ShapeEvent(ShapeEventKind.Atom, 0, 0, "IsNull", [new ShapeArgument(FieldKey.Of(0), combine)], null);
                Yield(combine);
                Visit(combine);
                break;
            }

            case UnifyGoal unify:
            {
                int left = Allocate(unify.Left);
                int right = Allocate(unify.Right);
                events.Add(new ShapeEvent(ShapeEventKind.Unification, left, right, null, null, null));
                Yield(left, right);
                Visit(left);
                Visit(right);
                break;
            }

            case InGoal inclusion:
            {
                // The conjunct yields element and list; the inner dictionary holds list, then element.
                int element = Allocate(inclusion.Element);
                int list = Allocate(inclusion.List);
                Yield(element, list);
                events.Add(new ShapeEvent(ShapeEventKind.Inclusion, element, list, null, null, null));
                Visit(list);
                Visit(element);
                break;
            }

            case AndGoal and:
                Body(and.Body);
                break;
            case OrGoal or:
                foreach (Goal disjunct in or.Disjuncts)
                {
                    Goal(disjunct);
                }

                break;
            default:
                throw new InvalidOperationException($"Unexpected goal {goal.GetType().Name}.");
        }
    }

    private void Atom(string predicate, Arguments arguments)
    {
        int at = events.Count;
        events.Add(default);
        ShapeArgument[] result = Arguments(arguments);
        events[at] = new ShapeEvent(ShapeEventKind.Atom, 0, 0, predicate, result, null);
    }

    private void Yield(params int[] yielded) => events.Add(new ShapeEvent(ShapeEventKind.Yield, 0, 0, null, null, yielded));

    private int Add(ShapeNode node)
    {
        nodes.Add(node);
        int index = nodes.Count - 1;
        if (node.Role == NodeRole.Term || (node.Role == NodeRole.AggregateCall && node.Source is Aggregate))
        {
            nodeOfSource.TryAdd(node.Source, index);
        }

        return index;
    }

    // The node of a term, without its children.
    private int Allocate(Term term) =>
        term switch
        {
            VariableTerm variable => Add(new ShapeNode
            {
                Kind = NodeKind.Variable, Role = NodeRole.Term, Source = term, Heritage = term.Heritage, VariableName = variable.Name,
                Name = variable.Name.ToString(),
            }),
            NumberTerm => Add(new ShapeNode { Kind = NodeKind.Number, Role = NodeRole.Term, Source = term, Heritage = term.Heritage }),
            StringTerm text => Add(new ShapeNode
            {
                Kind = NodeKind.String, Role = NodeRole.Term, Source = term, Heritage = term.Heritage, Name = text.Value,
            }),
            BoolTerm => Add(new ShapeNode { Kind = NodeKind.Bool, Role = NodeRole.Term, Source = term, Heritage = term.Heritage }),
            NullTerm => Add(new ShapeNode { Kind = NodeKind.Null, Role = NodeRole.Term, Source = term, Heritage = term.Heritage }),
            PredicateTerm predicate => Add(new ShapeNode
            {
                Kind = NodeKind.PredicateLiteral, Role = NodeRole.Term, Source = term, Heritage = term.Heritage, Name = predicate.Predicate,
            }),
            ListTerm => Add(new ShapeNode { Kind = NodeKind.List, Role = NodeRole.Term, Source = term, Heritage = term.Heritage }),
            CallTerm call => Add(new ShapeNode
            {
                Kind = NodeKind.Call, Role = NodeRole.Term, Source = term, Heritage = term.Heritage, Name = call.Function,
            }),
            RecordTerm => Add(new ShapeNode { Kind = NodeKind.Record, Role = NodeRole.Term, Source = term, Heritage = term.Heritage }),
            SubscriptTerm subscript => Add(new ShapeNode
            {
                Kind = NodeKind.Subscript, Role = NodeRole.Term, Source = term, Heritage = term.Heritage, Name = subscript.Field,
            }),
            IfTerm => Add(new ShapeNode { Kind = NodeKind.If, Role = NodeRole.Term, Source = term, Heritage = term.Heritage }),
            AggregateTerm => Add(new ShapeNode { Kind = NodeKind.Combine, Role = NodeRole.Term, Source = term, Heritage = term.Heritage }),

            // ~P as a value: the call IsNull(combine Min= 1 :- P).
            NotTerm => Add(new ShapeNode
            {
                Kind = NodeKind.Call, Role = NodeRole.Term, Source = term, Heritage = term.Heritage, Name = "IsNull",
            }),
            _ => throw new InvalidOperationException($"Unexpected term {term.GetType().Name}."),
        };

    // The aggregation's call Function(argument), whose text is the aggregation's.
    private int AllocateCall(string function, Term argument, SourceSpan text, object source)
    {
        int call = Add(new ShapeNode { Kind = NodeKind.Call, Role = NodeRole.AggregateCall, Source = source, Heritage = text, Name = function });
        nodes[call].Arguments = [new ShapeArgument(FieldKey.Of(0), Allocate(argument))];
        return call;
    }

    private int AllocateNegation(Body body, SourceSpan text, object source)
    {
        int combine = Add(new ShapeNode { Kind = NodeKind.Combine, Role = NodeRole.NegationCombine, Source = source });
        int min = Add(new ShapeNode { Kind = NodeKind.Call, Role = NodeRole.NegationMin, Source = source, Heritage = text, Name = "Min" });
        int one = Add(new ShapeNode { Kind = NodeKind.Number, Role = NodeRole.NegationOne, Source = source });
        nodes[min].Arguments = [new ShapeArgument(FieldKey.Of(0), one)];
        nodes[combine].Child = min;
        negationBodies[combine] = body;
        return combine;
    }

    // The dictionary of an expression, then what it holds.
    private void Visit(int index)
    {
        ShapeNode node = nodes[index];
        events.Add(new ShapeEvent(ShapeEventKind.Expression, index, 0, null, null, null));
        switch (node.Kind)
        {
            case NodeKind.Variable:
                level.Variables.Add(index);
                break;
            case NodeKind.List:
            {
                var list = (ListTerm)node.Source;
                var elements = new int[list.Elements.Length];
                for (int i = 0; i < elements.Length; i++)
                {
                    elements[i] = Allocate(list.Elements[i]);
                }

                node.Elements = elements;
                Yield(elements);
                foreach (int element in elements)
                {
                    Visit(element);
                }

                break;
            }

            case NodeKind.Call when node.Role == NodeRole.Term && node.Source is CallTerm call:
                node.Arguments = Arguments(call.Arguments);
                break;
            case NodeKind.Call when node.Role == NodeRole.Term && node.Source is NotTerm not:
            {
                int combine = AllocateNegation(not.Body, not.Text, not);
                node.Arguments = [new ShapeArgument(FieldKey.Of(0), combine)];
                Yield(combine);
                Visit(combine);
                break;
            }

            case NodeKind.Call:
                // An aggregating call (or the Min of a negation): its one argument.
                Yield(node.Arguments[0].Node);
                Visit(node.Arguments[0].Node);
                break;
            case NodeKind.Record:
                node.Arguments = Arguments(((RecordTerm)node.Source).Fields);
                break;
            case NodeKind.Subscript:
            {
                int record = Allocate(((SubscriptTerm)node.Source).Record);
                node.Child = record;
                Yield(record);
                Visit(record);
                break;
            }

            case NodeKind.If:
            {
                // {if_then: [{condition, consequence}, ...], otherwise}: the inner dictionary yields otherwise first.
                var @if = (IfTerm)node.Source;
                int otherwise = Allocate(@if.Otherwise);
                node.Child = otherwise;
                Yield(otherwise);
                var consequences = new int[@if.Branches.Length];
                for (int i = 0; i < consequences.Length; i++)
                {
                    int condition = Allocate(@if.Branches[i].Condition);
                    int consequence = Allocate(@if.Branches[i].Consequence);
                    consequences[i] = consequence;
                    Yield(condition, consequence);
                    Visit(condition);
                    Visit(consequence);
                }

                node.Elements = consequences;
                Visit(otherwise);
                break;
            }

            case NodeKind.Combine:
                Combine(index);
                break;
        }
    }

    // The combine's rule dictionary: a scope of its own. An aggregation walks head then body, a negation body then
    // head.
    private void Combine(int index)
    {
        ShapeNode node = nodes[index];
        Level outer = level;
        level = new Level();
        outer.Combines.Add(level);
        if (node.Role == NodeRole.NegationCombine)
        {
            Body(negationBodies[index]);
            Yield(node.Child);
            Visit(node.Child);
        }
        else
        {
            var aggregate = (AggregateTerm)node.Source;
            node.Child = AllocateCall(aggregate.Function, aggregate.Argument, aggregate.FullText, aggregate);
            Yield(node.Child);
            Visit(node.Child);
            if (aggregate.Body is not null)
            {
                Body(aggregate.Body);
            }
        }

        level = outer;
    }

    // Variables: one cell per name and scope (WalkInitializingVariables). A combine (aggregation or negation) is a
    // scope: a name seen outside it is the same variable inside, a name first seen inside is its own. The reference
    // leaks the locals of the second sibling combine into the third and later ones (defect D1 of report 08); here
    // every combine starts from its enclosing scope.
    private void AssignCells()
    {
        int next = 0;
        void Assign(Level scope, Dictionary<FieldKey, int> names)
        {
            foreach (int variable in scope.Variables)
            {
                FieldKey name = nodes[variable].VariableName;
                if (!names.TryGetValue(name, out int cell))
                {
                    cell = next++;
                    names[name] = cell;
                }

                nodes[variable].Cell = cell;
            }

            foreach (Level combine in scope.Combines)
            {
                Assign(combine, new Dictionary<FieldKey, int>(names));
            }
        }

        Assign(Root, []);
        foreach (ShapeNode node in nodes)
        {
            if (node.Kind != NodeKind.Variable)
            {
                node.Cell = next++;
            }
        }

        CellCount = next;
    }

    /// <summary>
    /// The reference's <c>type_id</c> of each node: variables numbered first, in the order <c>WalkInitializingVariables</c>
    /// meets them (with its scopes, the leak between sibling combines included, defect D1 of report 08), then every
    /// other expression in the order it is yielded. Rung 5 compares nodes by their type dictionaries, as the reference
    /// does, and two copies of a rule have the same numbers.
    /// </summary>
    public int[] TypeIds()
    {
        if (typeIds is not null)
        {
            return typeIds;
        }

        var ids = new int[nodes.Count];
        int next = 0;
        var current = new Dictionary<FieldKey, int>();
        void Jog(Level scope)
        {
            foreach (int variable in scope.Variables)
            {
                FieldKey name = nodes[variable].VariableName;
                if (!current.TryGetValue(name, out int id))
                {
                    id = next++;
                    current[name] = id;
                }

                ids[variable] = id;
            }

            var backup = new Dictionary<FieldKey, int>(current);
            foreach (Level combine in scope.Combines)
            {
                Jog(combine);
                current = backup;
            }
        }

        Jog(Root);
        foreach (ShapeEvent e in events)
        {
            if (e.Kind == ShapeEventKind.Yield)
            {
                foreach (int node in e.Nodes!)
                {
                    if (nodes[node].Kind != NodeKind.Variable)
                    {
                        ids[node] = next++;
                    }
                }
            }
        }

        typeIds = ids;
        return ids;
    }

    private int[]? typeIds;

    private sealed class Level
    {
        public List<int> Variables { get; } = [];

        public List<Level> Combines { get; } = [];
    }

    /// <summary>The expression nodes in the order <c>Walk</c> visits them.</summary>
    public IEnumerable<int> ExpressionOrder()
    {
        foreach (ShapeEvent e in events)
        {
            if (e.Kind == ShapeEventKind.Expression)
            {
                yield return e.A;
            }
        }
    }

    /// <summary>The predicate names the clause mentions anywhere, as the reference's <c>BuildDependencies</c> collects
    /// them (the head's own name included; the caller removes it).</summary>
    public ImmutableArray<string> MentionedNames()
    {
        var names = new HashSet<string>(StringComparer.Ordinal) { Clause.Predicate };
        foreach (ShapeEvent e in events)
        {
            if (e.Kind == ShapeEventKind.Atom)
            {
                names.Add(e.Name!);
            }
        }

        foreach (ShapeNode node in nodes)
        {
            if (node.Kind is NodeKind.Call or NodeKind.PredicateLiteral)
            {
                names.Add(node.Name);
            }

            if (node.Kind == NodeKind.Combine)
            {
                names.Add("Combine");
            }
        }

        return [.. names];
    }
}
