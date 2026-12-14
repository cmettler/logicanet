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
// Ported to C# for Logicanet from type_inference/research/infer.py (TypeInferenceForStructure, BuildQuazyRule,
// ActRememberingTypes, ActRecallingTypes) and reference_algebra.py (Revive); changed from the original.

using Logicanet.Compiler.Core;
using Logicanet.Compiler.Types;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Queries;

/// <summary>The types of a structure's nodes after the second pass: per node (by identity) and per variable.</summary>
internal sealed class StructureTypes(Dictionary<object, LogicaType> nodes, Dictionary<DVar, LogicaType> variables)
{
    public LogicaType? Of(DTerm term) =>
        term switch
        {
            DVarRef v => variables.GetValueOrDefault(v.Variable),
            _ => nodes.GetValueOrDefault(term.Identity),
        };
}

/// <summary>
/// The second type pass on a structure (<c>TypeInferenceForStructure</c>): the reference lays the structure out as one
/// rule (<c>BuildQuazyRule</c>: an atom per table with a variable per column used, the select list, the unnestings as
/// inclusions, the constraints), infers it afresh against the signatures the tables have in the rule's phase, then
/// unifies each node with the type it had before, made open (<c>Revive</c>).
/// </summary>
/// <remarks>The reference remembers the earlier types as JSON text and turns only the keys <c>"0"</c> to <c>"9"</c> back
/// into positions, so a record with a field 10 conflicts with itself (defect D6 of report 08); here no text is
/// involved.</remarks>
internal sealed class StructureTyping
{
    private readonly List<ShapeNode> nodes = [];
    private readonly List<ShapeEvent> events = [];
    private readonly List<DTerm> terms = [];
    private readonly Dictionary<object, int> cellOfNode = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<DVar, int> cellOfVariable = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, object?> scopes = new(StringComparer.Ordinal);
    private int cells;

    private StructureTyping()
    {
    }

    /// <summary>Types a structure; throws the reference's type error.</summary>
    /// <param name="s">The structure, eliminated.</param>
    /// <param name="table">The signature a table has in the rule's phase.</param>
    /// <param name="name">The signature a call or atom of a combine has, by name, in the context it is written in.</param>
    /// <param name="remembered">The type a node had before (rung 4, or the enclosing structure's pass).</param>
    /// <param name="context">The context of the structure's own rule.</param>
    public static StructureTypes Infer(
        Structure s,
        Func<DTable, Signature?> table,
        Func<string, QueryContext, Signature?> name,
        Func<DTerm, LogicaType?> remembered,
        QueryContext context)
    {
        var typing = new StructureTyping();
        return typing.Run(s, table, name, remembered, context);
    }

    private StructureTypes Run(
        Structure s,
        Func<DTable, Signature?> table,
        Func<string, QueryContext, Signature?> name,
        Func<DTerm, LogicaType?> remembered,
        QueryContext context)
    {
        // The rule's dictionary yields the constraints ('constraints' is one of the keys ExpressionsIterator knows).
        int[] constraints = [.. s.Constraints.Select(c => Allocate(c, context))];
        Yield(constraints);

        // quazy_body: one atom per table, an argument per column used, in vars_map order.
        var tableSignatures = new Dictionary<string, Signature?>(StringComparer.Ordinal);
        for (int t = 0; t < s.Tables.Count; t++)
        {
            DTable dTable = s.Tables[t];
            string key = "\u0001" + t.ToString(System.Globalization.CultureInfo.InvariantCulture);
            tableSignatures[key] = table(dTable);
            int at = events.Count;
            events.Add(default);
            var arguments = new List<ShapeArgument>();
            foreach (DColumn column in s.Columns)
            {
                if (ReferenceEquals(column.Table, dTable))
                {
                    int node = Allocate(DVarRef.Plain(column.Variable), context);
                    arguments.Add(new ShapeArgument(column.Field, node, column.Except));
                    Yield(node);
                    Visit(node, context);
                }
            }

            events[at] = new ShapeEvent(ShapeEventKind.Atom, 0, 0, key, [.. arguments], null) { Scope = TableScope.Instance };

            // A DuckDB table function's arguments (U2) are expressions of the rule.
            foreach (var (_, input) in dTable.Inputs)
            {
                int node = Allocate(input, context);
                Yield(node);
                Visit(node, context);
            }
        }

        // select: the record's field values yield their expressions.
        foreach (var (_, term) in s.Select)
        {
            int node = Allocate(term, context);
            Yield(node);
            Visit(node, context);
        }

        // unnestings: {inclusion: {element, list}}.
        foreach (var (variable, list) in s.Unnestings)
        {
            int element = Allocate(DVarRef.Plain(variable), context);
            int listNode = Allocate(list, context);
            Yield(element, listNode);
            events.Add(new ShapeEvent(ShapeEventKind.Inclusion, element, listNode, null, null, null));
            Visit(element, context);
            Visit(listNode, context);
        }

        foreach (int constraint in constraints)
        {
            Visit(constraint, context);
        }

        var clause = new Clause(s.Predicate, Core.Arguments.Empty, null, s.FullText);
        RuleShape shape = RuleShape.FromParts(clause, nodes, events, cells);
        Cell[] inferred = RuleInference.Infer(
            shape,
            (n, scope) => scope switch
            {
                TableScope => tableSignatures.GetValueOrDefault(n),
                QueryContext c => name(n, c),
                _ => null,
            },
            null);

        // Recall the earlier types, each as an open constraint, in walk order.
        foreach (ShapeEvent e in events)
        {
            if (e.Kind == ShapeEventKind.Expression && remembered(terms[e.A]) is { } type)
            {
                Unification.Unify(inferred[nodes[e.A].Cell], Revive(type));
            }
        }

        var resolver = new Resolver();
        var types = new LogicaType[inferred.Length];
        for (int i = 0; i < types.Length; i++)
        {
            types[i] = resolver.Resolve(inferred[i]);
        }

        TypeInference.Check(new RuleTyping(shape, types, TypingPhase.Rule, 0, null, false));
        var byNode = new Dictionary<object, LogicaType>(ReferenceEqualityComparer.Instance);
        foreach (var (identity, cell) in cellOfNode)
        {
            byNode[identity] = types[cell];
        }

        var byVariable = new Dictionary<DVar, LogicaType>(ReferenceEqualityComparer.Instance);
        foreach (var (variable, cell) in cellOfVariable)
        {
            byVariable[variable] = types[cell];
        }

        return new StructureTypes(byNode, byVariable);
    }

    private sealed class TableScope
    {
        public static TableScope Instance { get; } = new TableScope();
    }

    private static Cell Revive(LogicaType type) =>
        type switch
        {
            AtomType atom => new Cell(atom.Name switch
            {
                "Num" => Atom.Num,
                "Str" => Atom.Str,
                "Bool" => Atom.Bool,
                "Time" => Atom.Time,
                "Singular" => Atom.Singular,
                "Sequential" => Atom.Sequential,
                _ => Atom.Any,
            }),
            ListType list => new Cell(new ListOf(Revive(list.Element))),
            RecordType record => new Cell(new RecordOf([.. record.Fields.Select(f => new KeyValuePair<FieldKey, object>(f.Key, Revive(f.Value)))], closed: false)),
            BadType bad => new Cell(new Conflict(Revive(bad.Mine), Revive(bad.Other))),
            _ => new Cell(Atom.Any),
        };

    private void Yield(params int[] yielded) => events.Add(new ShapeEvent(ShapeEventKind.Yield, 0, 0, null, null, yielded));

    // A node for one occurrence; occurrences of one dictionary (one identity) or of one variable share a cell.
    private int Allocate(DTerm term, QueryContext context)
    {
        int cell;
        ShapeNode node;
        switch (term)
        {
            case DVarRef v:
                if (!cellOfVariable.TryGetValue(v.Variable, out cell))
                {
                    cell = cells++;
                    cellOfVariable[v.Variable] = cell;
                }

                node = new ShapeNode
                {
                    Kind = NodeKind.Variable, Role = NodeRole.Term, Source = term, Heritage = v.Heritage.Span,
                    VariableName = FieldKey.Of(v.Variable.Name), Name = v.Variable.Name, Cell = cell,
                };
                break;
            case DNode n:
                if (!cellOfNode.TryGetValue(n.Identity, out cell))
                {
                    cell = cells++;
                    cellOfNode[n.Identity] = cell;
                }

                node = new ShapeNode
                {
                    Kind = n.Kind switch
                    {
                        DKind.Number => NodeKind.Number,
                        DKind.String => NodeKind.String,
                        DKind.Bool => NodeKind.Bool,
                        DKind.Null => NodeKind.Null,
                        DKind.PredicateLiteral => NodeKind.PredicateLiteral,
                        DKind.List => NodeKind.List,
                        DKind.Call => NodeKind.Call,
                        DKind.Record => NodeKind.Record,
                        DKind.Subscript => NodeKind.Subscript,
                        DKind.If => NodeKind.If,
                        _ => NodeKind.Combine,
                    },
                    Role = NodeRole.Term,
                    Source = term,
                    Heritage = n.Heritage.Span,
                    Name = n.Kind == DKind.Subscript ? n.Field.ToString() : n.Name,
                    Cell = cell,
                    Scope = n.Kind == DKind.Call ? context : null,
                };
                break;
            default:
                throw new InvalidOperationException($"Unexpected term {term.GetType().Name}.");
        }

        nodes.Add(node);
        terms.Add(term);
        return nodes.Count - 1;
    }

    private ShapeArgument[] Arguments(IEnumerable<KeyValuePair<FieldKey, DTerm>> arguments, QueryContext context)
    {
        var result = new List<ShapeArgument>();
        foreach (var (key, value) in arguments)
        {
            int node = Allocate(value, context);
            result.Add(new ShapeArgument(key, node));
            Yield(node);
            Visit(node, context);
        }

        return [.. result];
    }

    // The dictionary of an expression, then what it holds (the order of RuleShape.Visit).
    private void Visit(int index, QueryContext context)
    {
        ShapeNode node = nodes[index];
        events.Add(new ShapeEvent(ShapeEventKind.Expression, index, 0, null, null, null));
        if (terms[index] is not DNode n)
        {
            return;
        }

        switch (n.Kind)
        {
            case DKind.List:
            {
                int[] elements = [.. n.Elements.Select(e => Allocate(e, context))];
                node.Elements = elements;
                Yield(elements);
                foreach (int element in elements)
                {
                    Visit(element, context);
                }

                break;
            }

            case DKind.Call:
            case DKind.Record:
                node.Arguments = Arguments(n.Arguments, context);
                break;
            case DKind.Subscript:
            {
                int record = Allocate(n.Child!, context);
                node.Child = record;
                Yield(record);
                Visit(record, context);
                break;
            }

            case DKind.If:
            {
                int otherwise = Allocate(n.Child!, context);
                node.Child = otherwise;
                Yield(otherwise);
                var consequences = new int[n.Branches.Length];
                for (int i = 0; i < consequences.Length; i++)
                {
                    int condition = Allocate(n.Branches[i].Key, context);
                    int consequence = Allocate(n.Branches[i].Value, context);
                    consequences[i] = consequence;
                    Yield(condition, consequence);
                    Visit(condition, context);
                    Visit(consequence, context);
                }

                node.Elements = consequences;
                Visit(otherwise, context);
                break;
            }

            case DKind.Combine:
                Combine(index, n.Combine!);
                break;
        }
    }

    // A combine's rule: an aggregation walks head then body, a negation body then head.
    private void Combine(int index, DCombine combine)
    {
        QueryContext context = combine.Context;
        int call = Allocate(combine.Aggregation, context);
        nodes[index].Child = call;
        if (combine.Kind == CombineKind.Negation)
        {
            Goals(combine.Body, context);
            Yield(call);
            Visit(call, context);
        }
        else
        {
            Yield(call);
            Visit(call, context);
            Goals(combine.Body, context);
        }
    }

    private void Goals(IEnumerable<DGoal> goals, QueryContext context)
    {
        foreach (DGoal goal in goals)
        {
            switch (goal)
            {
                case DAtom atom:
                {
                    int at = events.Count;
                    events.Add(default);
                    ShapeArgument[] arguments = Arguments(atom.Arguments, context);
                    events[at] = new ShapeEvent(ShapeEventKind.Atom, 0, 0, atom.Predicate, arguments, null) { Scope = context };
                    break;
                }

                case DUnify unify:
                {
                    int left = Allocate(unify.Left, context);
                    int right = Allocate(unify.Right, context);
                    events.Add(new ShapeEvent(ShapeEventKind.Unification, left, right, null, null, null));
                    Yield(left, right);
                    Visit(left, context);
                    Visit(right, context);
                    break;
                }

                case DInclusion inclusion:
                {
                    int element = Allocate(inclusion.Element, context);
                    int list = Allocate(inclusion.List, context);
                    Yield(element, list);
                    events.Add(new ShapeEvent(ShapeEventKind.Inclusion, element, list, null, null, null));
                    Visit(list, context);
                    Visit(element, context);
                    break;
                }

                case DAnd and:
                    Goals(and.Goals, context);
                    break;
                case DOr or:
                    Goals(or.Goals, context);
                    break;
            }
        }
    }
}
