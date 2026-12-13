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
// Ported to C# for Logicanet from type_inference/research/infer.py (TypeCollector.ActPopulatingTypeMap); changed
// from the original.

using Logicanet.Compiler.Core;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Types;

/// <summary>
/// A typed clause as the reference's syntax tree in JSON, each expression with its <c>"type"</c>: what the reference's
/// rule dictionaries hold after type inference.
/// </summary>
/// <remarks>
/// A type is written as <c>{"the_type": ..., "rendered_type": ..., "type_name"?, "element_type_name"?,
/// "combine_psql_type"?}</c>; <c>the_type</c> keeps what the rendering loses: an atom is its name, a list
/// <c>{"list": [element]}</c>, a record <c>{"open"|"closed": [[field, type], ...]}</c> with positional fields as
/// <c>"#0"</c>, a conflict <c>{"bad": [mine, other]}</c>. The reference's <c>type_id</c> (a cell number nobody reads) is
/// left out.
/// </remarks>
public static class TypedRuleJson
{
    /// <summary>The clause of <paramref name="typing"/>, as <c>json.dumps([rule], sort_keys=True, indent=' ')</c>
    /// prints it, with types.</summary>
    public static string Write(RuleTyping typing)
    {
        ArgumentNullException.ThrowIfNull(typing);
        Rule rule = CoreRaising.Raise(typing.Clause);
        var expressions = new List<Expression>();
        RuleOrder(rule, negation: false, expressions);
        int[] nodes = [.. typing.Shape.ExpressionOrder()];
        if (nodes.Length != expressions.Count)
        {
            throw new InvalidOperationException(
                $"The typed clause has {nodes.Length} expressions, its syntax tree {expressions.Count}: {typing.Clause.FullText.Text}");
        }

        var nodeOf = new Dictionary<Expression, int>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < nodes.Length; i++)
        {
            CheckKind(typing.Shape.Nodes[nodes[i]], expressions[i]);
            nodeOf[expressions[i]] = nodes[i];
        }

        return AstJsonWriter.Write([rule], e => nodeOf.TryGetValue(e, out int node) ? Annotation(typing, node) : null);
    }

    /// <summary>A resolved type in the JSON form described above.</summary>
    public static object TypeJson(LogicaType type) =>
        type switch
        {
            AtomType atom => atom.Name,
            MessageType message => "VERBATIM:" + message.Message,
            ListType list => Member("list", new object[] { TypeJson(list.Element) }),
            RecordType record => Member(
                record.IsClosed ? "closed" : "open",
                record.SortedFields.Select(f => new object[] { f.Key.IsIndex ? "#" + f.Key.ToString() : f.Key.Name, TypeJson(f.Value) }).ToArray()),
            BadType bad => Member("bad", new object[] { TypeJson(bad.Mine), TypeJson(bad.Other) }),
            _ => throw new ArgumentException($"Unexpected type {type.GetType().Name}.", nameof(type)),
        };

    private static List<KeyValuePair<string, object>> Member(string key, object value) => [new(key, value)];

    private static List<KeyValuePair<string, object>> Annotation(RuleTyping typing, int node)
    {
        LogicaType type = typing.TypeOfNode(node);
        string rendered = type.Render();
        var annotation = new List<KeyValuePair<string, object>>
        {
            new("the_type", TypeJson(type)),
            new("rendered_type", rendered),
        };
        if (type.IsFullyDefined)
        {
            if (typing.Shape.Nodes[node].Kind == NodeKind.Combine)
            {
                annotation.Add(new("combine_psql_type", TypeNames.SqlType(type)));
            }

            if (type is RecordType)
            {
                annotation.Add(new("type_name", TypeNames.RecordTypeName(rendered)));
            }

            if (type is ListType list)
            {
                annotation.Add(new("element_type_name", TypeNames.SqlType(list.Element)));
            }
        }

        return annotation;
    }

    private static void CheckKind(ShapeNode node, Expression expression)
    {
        bool fits = node.Kind switch
        {
            NodeKind.Variable => expression is VariableExpression,
            NodeKind.Number => expression is LiteralExpression { Literal: NumberLiteral },
            NodeKind.String => expression is LiteralExpression { Literal: StringLiteral },
            NodeKind.Bool => expression is LiteralExpression { Literal: BoolLiteral },
            NodeKind.Null => expression is LiteralExpression { Literal: NullLiteral },
            NodeKind.PredicateLiteral => expression is LiteralExpression { Literal: PredicateLiteral },
            NodeKind.List => expression is LiteralExpression { Literal: ListLiteral },
            NodeKind.Call => expression is CallExpression,
            NodeKind.Record => expression is RecordExpression,
            NodeKind.Subscript => expression is SubscriptExpression,
            NodeKind.If => expression is ImplicationExpression,
            NodeKind.Combine => expression is CombineExpression,
            _ => false,
        };
        if (!fits)
        {
            throw new InvalidOperationException($"A {node.Kind} node is paired with {expression.GetType().Name}.");
        }
    }

    // The expressions in the order of the reference's Walk: pre-order, keys in the parser's insertion order. A
    // negation's combine (the one without text) holds its body before its head.
    private static void RuleOrder(Rule rule, bool negation, List<Expression> output)
    {
        if (negation)
        {
            Body(rule.Body, output);
            RecordOrder(rule.Head.Record, output);
            return;
        }

        RecordOrder(rule.Head.Record, output);
        if (rule.OrderBy is not null)
        {
            RecordOrder(rule.OrderBy, output);
        }

        if (rule.Limit is not null)
        {
            RecordOrder(rule.Limit, output);
        }

        Body(rule.Body, output);
    }

    private static void RecordOrder(Record record, List<Expression> output)
    {
        foreach (FieldValue fieldValue in record.FieldValues)
        {
            ExpressionOrder(fieldValue.Aggregation?.Expression ?? fieldValue.Expression!, output);
        }
    }

    private static void ExpressionOrder(Expression expression, List<Expression> output)
    {
        output.Add(expression);
        switch (expression)
        {
            case CallExpression call:
                RecordOrder(call.Call.Record, output);
                break;
            case CombineExpression combine:
                RuleOrder(combine.Rule, combine.Heritage is null, output);
                break;
            case ImplicationExpression implication:
                foreach (IfThen ifThen in implication.IfThens)
                {
                    ExpressionOrder(ifThen.Condition, output);
                    ExpressionOrder(ifThen.Consequence, output);
                }

                ExpressionOrder(implication.Otherwise, output);
                break;
            case LiteralExpression { Literal: ListLiteral list }:
                foreach (Expression element in list.Elements)
                {
                    ExpressionOrder(element, output);
                }

                break;
            case RecordExpression record:
                RecordOrder(record.Record, output);
                break;
            case SubscriptExpression subscript:
                ExpressionOrder(subscript.Record, output);
                break;
        }
    }

    private static void Body(Proposition? proposition, List<Expression> output)
    {
        switch (proposition)
        {
            case null:
                break;
            case ConjunctionProposition conjunction:
                foreach (Proposition conjunct in conjunction.Conjuncts)
                {
                    Body(conjunct, output);
                }

                break;
            case DisjunctionProposition disjunction:
                foreach (Proposition disjunct in disjunction.Disjuncts)
                {
                    Body(disjunct, output);
                }

                break;
            case PredicateProposition predicate:
                RecordOrder(predicate.Call.Record, output);
                break;
            case UnificationProposition unification:
                ExpressionOrder(unification.Left, output);
                ExpressionOrder(unification.Right, output);
                break;
            case InclusionProposition inclusion:
                ExpressionOrder(inclusion.List, output);
                ExpressionOrder(inclusion.Element, output);
                break;
        }
    }
}
