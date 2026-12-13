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
// Ported to C# for Logicanet from type_inference/research/reference_algebra.py (TypeReference, Unify,
// UnifyFriendlyRecords, UnifyListElement, UnifyRecordField, TypeStructureCopier, VeryConcreteType); changed from the
// original.

using System.Collections.Immutable;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Types;

/// <summary>
/// A mutable type cell during inference (the reference's <c>TypeReference</c>): it holds a value or links to another
/// cell. Unification links cells and replaces values; nothing is undone.
/// </summary>
internal sealed class Cell(object target)
{
    /// <summary>A <see cref="Cell"/> (a link) or a <see cref="TypeValue"/>.</summary>
    public object Target { get; set; } = target;

    public static Cell Of(TypeValue value) => new Cell(value);

    /// <summary>The cell at the end of the chain.</summary>
    public Cell End
    {
        get
        {
            Cell cell = this;
            while (cell.Target is Cell next)
            {
                cell = next;
            }

            return cell;
        }
    }

    /// <summary>The value at the end of the chain (<c>Target()</c>).</summary>
    public TypeValue Value => (TypeValue)End.Target;

    /// <summary>The reference's <c>TypeReference.To</c>: a cell as it is, a value in a new cell.</summary>
    public static Cell To(object element) => element as Cell ?? new Cell(element);
}

/// <summary>A type value during inference: what a cell holds. Its parts are cells or bare values.</summary>
internal abstract class TypeValue;

/// <summary>An atom, or one of the three types of what is not known.</summary>
internal sealed class Atom : TypeValue
{
    private Atom(string name, int rank)
    {
        Name = name;
        Rank = rank;
    }

    public static Atom Any { get; } = new Atom("Any", 0);

    public static Atom Singular { get; } = new Atom("Singular", 1);

    public static Atom Sequential { get; } = new Atom("Sequential", 2);

    public static Atom Num { get; } = new Atom("Num", 3);

    public static Atom Str { get; } = new Atom("Str", 4);

    public static Atom Bool { get; } = new Atom("Bool", 5);

    public static Atom Time { get; } = new Atom("Time", 6);

    public string Name { get; }

    public int Rank { get; }

    public bool IsConcrete => Rank >= 3;

    public static Atom? Named(string name) =>
        name switch
        {
            "Num" => Num,
            "Str" => Str,
            "Bool" => Bool,
            "Time" => Time,
            _ => null,
        };
}

/// <summary>A list of one element (a cell or a bare value).</summary>
internal sealed class ListOf(object element) : TypeValue
{
    public object Element { get; } = element;
}

/// <summary>A record: fields in insertion order, each a cell or a bare value.</summary>
internal sealed class RecordOf(List<KeyValuePair<FieldKey, object>> fields, bool closed) : TypeValue
{
    public List<KeyValuePair<FieldKey, object>> Fields { get; } = fields;

    public bool Closed { get; } = closed;

    public static RecordOf Open(params ReadOnlySpan<KeyValuePair<FieldKey, object>> fields) => new RecordOf([.. fields], false);

    public static RecordOf Closing(params ReadOnlySpan<KeyValuePair<FieldKey, object>> fields) => new RecordOf([.. fields], true);

    public bool Has(FieldKey key) => IndexOf(key) >= 0;

    public object? this[FieldKey key]
    {
        get
        {
            int i = IndexOf(key);
            return i < 0 ? null : Fields[i].Value;
        }
    }

    public int IndexOf(FieldKey key)
    {
        for (int i = 0; i < Fields.Count; i++)
        {
            if (Fields[i].Key == key)
            {
                return i;
            }
        }

        return -1;
    }
}

/// <summary>A conflict (the reference's <c>BadType</c>): each side a value, a cell or a message string.</summary>
internal sealed class Conflict(object mine, object other, BadKind kind = BadKind.Conflict) : TypeValue
{
    public object Mine { get; } = mine;

    public object Other { get; } = other;

    public BadKind Kind { get; } = kind;
}

/// <summary>The reference's unification, with its asymmetries (report 08 §3).</summary>
internal static class Unification
{
    private static int Rank(TypeValue value) =>
        value switch
        {
            Conflict => -1,
            Atom atom => atom.Rank,
            ListOf => 7,
            RecordOf { Closed: false } => 8,
            RecordOf => 9,
            _ => throw new InvalidOperationException($"Bad type value {value.GetType().Name}."),
        };

    /// <summary>Unifies two cells (<c>Unify</c>).</summary>
    public static void Unify(Cell a, Cell b)
    {
        Cell originalA = a;
        Cell originalB = b;
        a = a.End;
        b = b.End;
        if (originalA != a)
        {
            originalA.Target = a;
        }

        if (originalB != b)
        {
            originalB.Target = b;
        }

        if (a == b)
        {
            return;
        }

        var concreteA = (TypeValue)a.Target;
        var concreteB = (TypeValue)b.Target;
        if (concreteA is Conflict || concreteB is Conflict)
        {
            return;
        }

        if (Rank(concreteA) > Rank(concreteB))
        {
            (a, b) = (b, a);
            (concreteA, concreteB) = (concreteB, concreteA);
        }

        if (concreteA == Atom.Any)
        {
            Link(a, b);
            return;
        }

        if (concreteA == Atom.Singular)
        {
            if (concreteB is ListOf)
            {
                Incompatible(a, b);
                return;
            }

            if (concreteB == Atom.Sequential)
            {
                a.Target = b;
                b.Target = Atom.Str;
                return;
            }

            Link(a, b);
            return;
        }

        if (concreteA == Atom.Sequential)
        {
            if (concreteB == Atom.Str || concreteB == Atom.Sequential || concreteB is ListOf)
            {
                Link(a, b);
                return;
            }

            Incompatible(a, b);
            return;
        }

        if (concreteA is Atom)
        {
            if (concreteA != concreteB)
            {
                Incompatible(a, b);
            }

            return;
        }

        if (concreteA is ListOf listA)
        {
            if (concreteB is ListOf listB)
            {
                Cell elementA = Cell.To(listA.Element);
                Cell elementB = Cell.To(listB.Element);
                Unify(elementA, elementB);
                if (elementA.Value is Conflict)
                {
                    Incompatible(a, b);
                    return;
                }

                a.Target = new ListOf(elementA);
                b.Target = new ListOf(elementB);
                return;
            }

            Incompatible(a, b);
            return;
        }

        var recordA = (RecordOf)concreteA;
        var recordB = (RecordOf)concreteB;
        if (!recordA.Closed)
        {
            if (!recordB.Closed)
            {
                UnifyFriendlyRecords(a, b, closed: false);
                return;
            }

            if (recordA.Fields.All(f => recordB.Has(f.Key)))
            {
                UnifyFriendlyRecords(a, b, closed: true);
                return;
            }

            Incompatible(a, b);
            return;
        }

        if (recordA.Fields.Count == recordB.Fields.Count && recordA.Fields.All(f => recordB.Has(f.Key)))
        {
            UnifyFriendlyRecords(a, b, closed: true);
            return;
        }

        // Closed records with different fields: assigned one after the other, so b's side nests a's conflict.
        a.Target = new Conflict(a.Target, b.Target);
        b.Target = new Conflict(b.Target, a.Target);
    }

    /// <summary>Both cells become conflicts, each holding what it was and what the other was.</summary>
    private static void Incompatible(Cell a, Cell b)
    {
        object targetA = a.Target;
        object targetB = b.Target;
        a.Target = new Conflict(targetA, targetB);
        b.Target = new Conflict(targetB, targetA);
    }

    /// <summary>Links a cell whose value says nothing specific (<c>Any</c>, <c>Singular</c>, <c>Sequential</c>) to
    /// <paramref name="b"/>, unless <paramref name="b"/>'s value contains <paramref name="a"/>: the reference has no
    /// occurs check and builds a cyclic type there (defect D5 of report 08); here both become a conflict.</summary>
    private static void Link(Cell a, Cell b)
    {
        if (b.Target is ListOf or RecordOf && Occurs(a, b.Target, []))
        {
            a.Target = new Conflict(Atom.Any, Atom.Any, BadKind.Cyclic);
            b.Target = new Conflict(Atom.Any, Atom.Any, BadKind.Cyclic);
            return;
        }

        a.Target = b;
    }

    private static bool Occurs(Cell end, object part, HashSet<object> seen)
    {
        if (part is Cell cell)
        {
            cell = cell.End;
            if (cell == end)
            {
                return true;
            }

            part = cell.Target;
        }

        if (!seen.Add(part))
        {
            return false;
        }

        return part switch
        {
            ListOf list => Occurs(end, list.Element, seen),
            RecordOf record => record.Fields.Any(f => Occurs(end, f.Value, seen)),
            _ => false,
        };
    }

    /// <summary>Merges two records whose field sets fit (<c>UnifyFriendlyRecords</c>): each field of either is unified
    /// into a new cell, and both records become one new record.</summary>
    /// <remarks>Two deliberate differences: the fields are visited in <paramref name="a"/>'s order, then
    /// <paramref name="b"/>'s new ones, where the reference iterates a Python set (hash-seed dependent, defect D10);
    /// and a conflict between two fields makes the records a conflict, where the reference overwrites it with the
    /// merged record and so accepts the program (defect D2).</remarks>
    private static void UnifyFriendlyRecords(Cell a, Cell b, bool closed)
    {
        var concreteA = (RecordOf)a.Target;
        var concreteB = (RecordOf)b.Target;
        var result = new List<KeyValuePair<FieldKey, object>>(concreteA.Fields.Count + concreteB.Fields.Count);
        bool bad = false;
        void Merge(FieldKey key)
        {
            var x = new Cell(Atom.Any);
            if (concreteA[key] is { } fieldA)
            {
                Unify(x, Cell.To(fieldA));
            }

            if (concreteB[key] is { } fieldB)
            {
                Unify(x, Cell.To(fieldB));
            }

            bad |= x.Value is Conflict;
            result.Add(new KeyValuePair<FieldKey, object>(key, x));
        }

        foreach (var (key, _) in concreteA.Fields)
        {
            Merge(key);
        }

        foreach (var (key, _) in concreteB.Fields)
        {
            if (!concreteA.Has(key))
            {
                Merge(key);
            }
        }

        if (bad)
        {
            a.Target = new Conflict(concreteA, concreteB);
            b.Target = new Conflict(concreteB, concreteA);
            return;
        }

        var merged = new Cell(new RecordOf(result, closed));
        a.Target = merged;
        b.Target = merged;
    }

    /// <summary><c>element in list</c> (<c>UnifyListElement</c>).</summary>
    public static void UnifyListElement(Cell list, Cell element)
    {
        Unify(element, new Cell(Atom.Singular));
        Unify(list, new Cell(new ListOf(element)));
    }

    /// <summary><c>record.field</c> is <paramref name="value"/> (<c>UnifyRecordField</c>).</summary>
    public static void UnifyRecordField(Cell record, FieldKey field, Cell value) =>
        Unify(record, new Cell(RecordOf.Open(new KeyValuePair<FieldKey, object>(field, value))));

    /// <summary>Makes the record at the end of the chain closed (<c>CloseRecord</c>); a conflict stays.</summary>
    public static void CloseRecord(Cell cell)
    {
        Cell end = cell.End;
        if (end.Target is Conflict)
        {
            return;
        }

        var record = (RecordOf)end.Target;
        end.Target = new RecordOf([.. record.Fields], closed: true);
    }
}

/// <summary>Copies a type structure, keeping the sharing of cells inside it (<c>TypeStructureCopier</c>): the
/// polymorphism of a call. One copier per call.</summary>
internal sealed class TypeCopier
{
    private readonly Dictionary<Cell, Cell> copies = new(ReferenceEqualityComparer.Instance);

    public Cell Copy(Cell cell)
    {
        if (!copies.TryGetValue(cell, out Cell? copy))
        {
            // Registered before the target is copied, so a cyclic structure ends (the reference recurses forever).
            copy = new Cell(Atom.Any);
            copies[cell] = copy;
            copy.Target = Copy(cell.Target);
        }

        return copy;
    }

    public object Copy(object part) =>
        part switch
        {
            Cell cell => Copy(cell),
            Atom atom => atom,
            ListOf list => new ListOf(Copy(list.Element)),
            RecordOf record => new RecordOf(
                record.Fields.ConvertAll(f => new KeyValuePair<FieldKey, object>(f.Key, Copy(f.Value))), record.Closed),
            Conflict conflict => new Conflict(Copy(conflict.Mine), Copy(conflict.Other), conflict.Kind),
            string message => message,
            _ => throw new InvalidOperationException($"Cannot copy {part.GetType().Name}."),
        };

    /// <summary>A cell holding a copy of <paramref name="part"/> (a cell is copied as a cell).</summary>
    public Cell CopyToCell(object part) => Cell.To(Copy(part));
}

/// <summary>Turns cells into resolved types (<c>VeryConcreteType</c>).</summary>
internal sealed class Resolver
{
    private readonly Dictionary<Cell, LogicaType> resolved = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<object> upward = new(ReferenceEqualityComparer.Instance);

    public LogicaType Resolve(object part)
    {
        if (part is Cell cell)
        {
            Cell end = cell.End;
            if (resolved.TryGetValue(end, out LogicaType? known))
            {
                return known;
            }

            if (!upward.Add(end))
            {
                return new BadType(AtomType.Ellipsis, AtomType.Ellipsis);
            }

            LogicaType type = ResolveValue(end.Target);
            upward.Remove(end);
            resolved[end] = type;
            return type;
        }

        if (!upward.Add(part))
        {
            return new BadType(AtomType.Ellipsis, AtomType.Ellipsis);
        }

        LogicaType result = ResolveValue(part);
        upward.Remove(part);
        return result;
    }

    private LogicaType ResolveValue(object value) =>
        value switch
        {
            Atom atom => atom.Name switch
            {
                "Any" => AtomType.Any,
                "Singular" => AtomType.Singular,
                "Sequential" => AtomType.Sequential,
                "Num" => AtomType.Num,
                "Str" => AtomType.Str,
                "Bool" => AtomType.Bool,
                _ => AtomType.Time,
            },
            ListOf list => new ListType(Resolve(list.Element)),
            RecordOf record => new RecordType(
                [.. record.Fields.Select(f => new KeyValuePair<FieldKey, LogicaType>(f.Key, Resolve(f.Value)))], record.Closed),
            Conflict conflict => new BadType(Resolve(conflict.Mine), Resolve(conflict.Other), conflict.Kind),
            string message => new MessageType(message),
            _ => throw new InvalidOperationException($"Cannot resolve {value.GetType().Name}."),
        };

    public static ImmutableArray<KeyValuePair<FieldKey, LogicaType>> ResolveFields(Resolver resolver, Signature signature) =>
        [.. signature.Fields.Select(f => new KeyValuePair<FieldKey, LogicaType>(f.Key, resolver.Resolve(f.Value)))];
}
