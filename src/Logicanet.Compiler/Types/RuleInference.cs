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
// Ported to C# for Logicanet from type_inference/research/infer.py (TypeInferenceForRule); changed from the original.

using System.Collections.Immutable;
using System.Globalization;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Types;

/// <summary>
/// Types one clause against a table of signatures (<c>TypeInferenceForRule.PerformInference</c>): fresh cells, then
/// literals, then call and atom signatures, then the eight walks of <c>IterateInference</c>, in the reference's
/// order, since the first conflict on a cell is the one reported.
/// </summary>
internal static class RuleInference
{
    private static readonly FieldKey Rest = FieldKey.Rest;

    /// <summary>Infers the cells of <paramref name="shape"/>'s nodes.</summary>
    /// <param name="shape">The clause.</param>
    /// <param name="lookup">The signature a mentioned name has, or null.</param>
    /// <param name="headSignature">What the clause's own predicate has so far, or null (the reference looks the head up
    /// in the same table).</param>
    public static Cell[] Infer(RuleShape shape, Func<string, Signature?> lookup, Signature? headSignature) =>
        Infer(shape, (name, _) => lookup(name), headSignature);

    /// <summary>Infers the cells of <paramref name="shape"/>'s nodes; <paramref name="lookup"/> also gets the scope of the
    /// call or atom (<see cref="ShapeNode.Scope"/>, <see cref="ShapeEvent.Scope"/>).</summary>
    public static Cell[] Infer(RuleShape shape, Func<string, object?, Signature?> lookup, Signature? headSignature)
    {
        var cells = new Cell[shape.CellCount];
        for (int i = 0; i < cells.Length; i++)
        {
            cells[i] = new Cell(Atom.Any);
        }

        Cell CellOf(int node) => cells[shape.Nodes[node].Cell];

        // Literals (ActMindingPodLiterals).
        foreach (ShapeEvent e in shape.Events)
        {
            if (e.Kind == ShapeEventKind.Yield)
            {
                foreach (int node in e.Nodes!)
                {
                    Atom? atom = shape.Nodes[node].Kind switch
                    {
                        NodeKind.Number => Atom.Num,
                        NodeKind.String => Atom.Str,
                        NodeKind.Bool => Atom.Bool,
                        _ => null,
                    };
                    if (atom is not null)
                    {
                        Unification.Unify(CellOf(node), new Cell(atom));
                    }
                }
            }
        }

        // Signatures of calls, atoms and the head (ActMindingBuiltinFieldTypes): the rule's dictionary comes first.
        // A combine's head is not looked up: Combine is the parser's name, not a predicate (the reference looks it up
        // and fails when a program defines Combine, defect D4 of report 08).
        if (headSignature is not null)
        {
            Instill(shape, cells, shape.Clause.Predicate, shape.HeadArguments, headSignature, -1);
        }

        foreach (ShapeEvent e in shape.Events)
        {
            if (e.Kind == ShapeEventKind.Yield)
            {
                foreach (int node in e.Nodes!)
                {
                    ShapeNode call = shape.Nodes[node];
                    if (call.Kind == NodeKind.Call && lookup(call.Name, call.Scope) is { } signature)
                    {
                        Instill(shape, cells, call.Name, call.Arguments, signature, node);
                    }
                }
            }
            else if (e.Kind == ShapeEventKind.Atom && lookup(e.Name!, e.Scope) is { } signature)
            {
                Instill(shape, cells, e.Name!, e.Arguments!, signature, -1);
            }
        }

        // IterateInference: eight walks.
        foreach (ShapeEvent e in shape.Events)
        {
            if (e.Kind == ShapeEventKind.Expression && shape.Nodes[e.A] is { Kind: NodeKind.PredicateLiteral } literal
                && Atom.Named(literal.Name) is { } atom)
            {
                Unification.Unify(CellOf(e.A), new Cell(atom));
            }
        }

        foreach (ShapeEvent e in shape.Events)
        {
            if (e.Kind == ShapeEventKind.Expression && shape.Nodes[e.A] is { Kind: NodeKind.Record } record)
            {
                Cell cell = CellOf(e.A);
                Unification.Unify(cell, new Cell(RecordOf.Open()));
                foreach (ShapeArgument field in record.Arguments)
                {
                    Unification.UnifyRecordField(cell, field.Key, CellOf(field.Node));
                }

                Unification.CloseRecord(cell);
            }
        }

        foreach (ShapeEvent e in shape.Events)
        {
            if (e.Kind == ShapeEventKind.Unification)
            {
                Unification.Unify(CellOf(e.A), CellOf(e.B));
            }
        }

        foreach (ShapeEvent e in shape.Events)
        {
            if (e.Kind == ShapeEventKind.Expression && shape.Nodes[e.A] is { Kind: NodeKind.Subscript } subscript)
            {
                Unification.UnifyRecordField(CellOf(subscript.Child), FieldKey.Of(subscript.Name), CellOf(e.A));
            }
        }

        // The partition and order lists of an analytic function list columns of any types: their elements are
        // not one list's (the reference unifies them, so CumulativeSum(y, [n], [n, x]) with a string n and a number
        // x is a type error).
        var columnLists = new HashSet<int>();
        foreach (ShapeNode node in shape.Nodes)
        {
            if (node is { Kind: NodeKind.Call } && Builtins.IsAnalytic(node.Name))
            {
                foreach (ShapeArgument argument in node.Arguments)
                {
                    if (argument.Key == FieldKey.Of(1) || argument.Key == FieldKey.Of(2))
                    {
                        columnLists.Add(argument.Node);
                    }
                }
            }
        }

        foreach (ShapeEvent e in shape.Events)
        {
            if (e.Kind == ShapeEventKind.Expression && shape.Nodes[e.A] is { Kind: NodeKind.List } list)
            {
                Cell cell = CellOf(e.A);
                foreach (int element in columnLists.Contains(e.A) ? [] : list.Elements)
                {
                    Unification.UnifyListElement(cell, CellOf(element));
                }

                Unification.UnifyListElement(cell, new Cell(Atom.Any));
            }
        }

        foreach (ShapeEvent e in shape.Events)
        {
            if (e.Kind == ShapeEventKind.Inclusion)
            {
                Unification.UnifyListElement(CellOf(e.B), CellOf(e.A));
            }
        }

        foreach (ShapeEvent e in shape.Events)
        {
            if (e.Kind == ShapeEventKind.Expression && shape.Nodes[e.A] is { Kind: NodeKind.Combine } combine)
            {
                Unification.Unify(CellOf(e.A), CellOf(combine.Child));
            }
        }

        foreach (ShapeEvent e in shape.Events)
        {
            if (e.Kind == ShapeEventKind.Expression && shape.Nodes[e.A] is { Kind: NodeKind.If } implication)
            {
                Cell cell = CellOf(e.A);
                foreach (int consequence in implication.Elements)
                {
                    Unification.Unify(cell, CellOf(consequence));
                }

                Unification.Unify(cell, CellOf(implication.Child));
            }
        }

        return cells;
    }

    /// <summary>Unifies the arguments of a call, atom or head (and a call's value) with a copy of the signature
    /// (<c>InstillTypes</c>). The copy is the polymorphism: two calls share nothing.</summary>
    private static void Instill(RuleShape shape, Cell[] cells, string predicate, ShapeArgument[] arguments, Signature signature, int output)
    {
        var copier = new TypeCopier();
        if (output >= 0)
        {
            Cell outputCell = cells[shape.Nodes[output].Cell];
            if (signature[FieldKey.LogicaValue] is { } value)
            {
                Unification.Unify(outputCell, copier.Copy(value));
            }
            else
            {
                string message = TypeMessages.Nice(
                    TypeMessages.Display(shape.Nodes[output].Heritage, shape.Clause),
                    $"Predicate {predicate} is not a function, but was called as such.");
                outputCell.Target = new Cell(new Conflict(message, outputCell.Target));
            }
        }

        foreach (ShapeArgument argument in arguments)
        {
            FieldKey field = argument.Key;
            Cell cell = cells[shape.Nodes[argument.Node].Cell];
            if (!signature.Has(field) && field.IsIndex)
            {
                FieldKey column = FieldKey.Of("col" + field.ToString());
                if (signature.Has(column))
                {
                    field = column;
                }
            }

            if (signature[field] is { } fieldCell)
            {
                Unification.Unify(cell, copier.Copy(fieldCell));
            }
            else if (field == Rest)
            {
                // The row without the fields written before ..r (the reference leaves none out: defect C3, fixed).
                var all = new RecordOf(
                    [.. signature.Fields.Where(f => !Excepted(argument.Except, f.Key)).Select(f => new KeyValuePair<FieldKey, object>(f.Key, f.Value))],
                    closed: true);
                Unification.Unify(cell, copier.CopyToCell(all));
            }
            else if (signature[Rest] is { } rest)
            {
                Cell record = copier.Copy(rest);
                Unification.UnifyRecordField(record, field, cell);
                if (record.Value is Conflict)
                {
                    NoArgument(shape, cell, argument.Node, predicate, argument.Key);
                }
            }
            else
            {
                NoArgument(shape, cell, argument.Node, predicate, argument.Key);
            }
        }
    }

    /// <summary>True when <paramref name="key"/> is one of the fields written before <c>..r</c>; a positional field
    /// is written <c>colN</c> there.</summary>
    internal static bool Excepted(ImmutableArray<string> except, FieldKey key) =>
        !except.IsDefaultOrEmpty && except.Contains(key.IsIndex ? "col" + key.Index.ToString(CultureInfo.InvariantCulture) : key.Name, StringComparer.Ordinal);

    private static void NoArgument(RuleShape shape, Cell cell, int node, string predicate, FieldKey field)
    {
        string message = TypeMessages.Nice(
            TypeMessages.Display(shape.Nodes[node].Heritage, shape.Clause),
            $"Predicate {predicate} does not have argument {field}, but it was addressed.");
        cell.Target = new Cell(new Conflict(message, cell.Target));
    }
}

/// <summary>The texts of type errors, colours removed (<c>ContextualizedError</c>, <c>BadType.__str__</c>).</summary>
internal static class TypeMessages
{
    /// <summary>The reference's <c>BuildNiceMessage</c>: <c>Type analysis:</c>, the context, an empty line, the
    /// error.</summary>
    public static string Nice(string context, string error) => $"Type analysis:\n{context}\n\n[ Error ] {error}";

    /// <summary><c>HeritageAwareString.Display()</c> without colours: the statement's text, <c>&lt;EMPTY&gt;</c> for an
    /// empty span. A node without text (the parser's own nodes) shows the clause's text.</summary>
    public static string Display(SourceSpan? heritage, Core.Clause clause)
    {
        if (heritage is not { } span)
        {
            return clause.FullText.Text.ToString();
        }

        string text = span.Heritage;
        return span.IsEmpty ? string.Concat(text.AsSpan(0, span.Start), "<EMPTY>", text.AsSpan(span.End)) : text;
    }

    /// <summary>What a conflict says (<c>BadType.__str__</c>).</summary>
    public static string Describe(BadType bad)
    {
        if (bad.Kind == BadKind.Cyclic)
        {
            return "is implied to contain itself, which is impossible.";
        }

        LogicaType a;
        LogicaType b;
        if (bad.Mine is RecordType && bad.Other is RecordType)
        {
            (a, b) = bad.Mine is RecordType { IsClosed: true } ? (bad.Mine, bad.Other) : (bad.Other, bad.Mine);
        }
        else if (bad.Other == AtomType.Singular)
        {
            (b, a) = (bad.Mine, bad.Other);
        }
        else
        {
            (a, b) = (bad.Mine, bad.Other);
        }

        if (a is RecordType { IsClosed: true } closed && b is RecordType { IsClosed: false, Fields.Length: > 0 } open
            && closed[open.Fields[0].Key] is null)
        {
            return $"is a record {a.Render()} and it does not have field {open.Fields[0].Key}, which is addressed.";
        }

        if (a == AtomType.Singular)
        {
            return $"belongs to a list, but is implied to be {b.Render()}. Logica has to follow existing DB practice "
                + "(Posgres, BigQuery) and disallow lists to be elements of lists. This includes ArgMaxK and ArgMinK "
                + "aggregations, as they build lists. Kindly wrap your inner list into a single field record.";
        }

        return $"is implied to be {a.Render()} and simultaneously {b.Render()}, which is impossible.";
    }
}
