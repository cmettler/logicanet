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
// Ported to C# for Logicanet from type_inference/research/types_of_builtins.py; changed from the original.

using System.Collections.Frozen;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Types;

/// <summary>A predicate's signature during inference: its fields in the order of its first rule's head, each a
/// cell.</summary>
internal sealed class Signature
{
    private readonly List<KeyValuePair<FieldKey, Cell>> fields = [];

    /// <summary>What a mention reads when the reference's unfolding replaced it by <c>nil</c>: no signature, and it
    /// counts for proving the reader empty.</summary>
    public static Signature Nil { get; } = new Signature();

    public IReadOnlyList<KeyValuePair<FieldKey, Cell>> Fields => fields;

    public Cell? this[FieldKey key]
    {
        get
        {
            foreach (var (k, v) in fields)
            {
                if (k == key)
                {
                    return v;
                }
            }

            return null;
        }
    }

    public bool Has(FieldKey key) => this[key] is not null;

    public void Add(FieldKey key, Cell cell) => fields.Add(new KeyValuePair<FieldKey, Cell>(key, cell));

    /// <summary>A copy whose cells keep the sharing of this signature's cells but share nothing with them.</summary>
    public Signature Copy()
    {
        var copier = new TypeCopier();
        var copy = new Signature();
        foreach (var (key, cell) in fields)
        {
            copy.Add(key, copier.Copy(cell));
        }

        return copy;
    }

    /// <summary>The signature of a table whose column types are given (<see cref="ProgramTypes.Infer"/>): a cell per
    /// column holding its type, every part a cell of its own, records open or closed as given; no two columns
    /// share a cell.</summary>
    /// <exception cref="ArgumentException">A column's type is a conflict.</exception>
    public static Signature Of(PredicateSignature table)
    {
        var signature = new Signature();
        foreach (var (key, type) in table.Fields)
        {
            signature.Add(key, CellOf(type, table.Name, key));
        }

        return signature;
    }

    private static Cell CellOf(LogicaType type, string table, FieldKey column) =>
        new Cell(type switch
        {
            AtomType { IsFullyDefined: true } atom => Atom.Named(atom.Name)!,
            AtomType atom when atom == AtomType.Any => Atom.Any,
            AtomType atom when atom == AtomType.Singular => Atom.Singular,
            AtomType atom when atom == AtomType.Sequential => Atom.Sequential,
            ListType list => new ListOf(CellOf(list.Element, table, column)),
            RecordType record => new RecordOf(
                [.. record.Fields.Select(f => new KeyValuePair<FieldKey, object>(f.Key, CellOf(f.Value, table, column)))], record.IsClosed),
            _ => throw new ArgumentException(
                $"The type of column {column} of table {table} is not a type a column can have: {type.Render()}.", nameof(table)),
        });
}

/// <summary>
/// The signatures of the 65 built-in functions and operators (<c>TypesOfBultins</c>).
/// </summary>
/// <remarks>
/// <para>The reference makes a fresh table per program and puts the user's predicates into the same dictionary, so a
/// predicate named like a built-in is unified with the table's own cells, and since one cell <c>x</c> is shared by
/// 19 built-ins, <c>Greatest(a, b) = a + b</c> makes <c>==</c>, <c>&lt;</c>, <c>Min</c>, ... numeric for the rest of the
/// program (defect D3 of report 08). Here the table is built once and never unified with: every use copies it, and a
/// predicate named like a built-in starts from a copy.</para>
/// </remarks>
internal static class Builtins
{
    private static readonly FieldKey Value = FieldKey.LogicaValue;
    private static readonly FieldKey Left = FieldKey.Left;
    private static readonly FieldKey Right = FieldKey.Right;

    public static FrozenDictionary<string, Signature> Table { get; } = Build();

    /// <summary>The signature of a DuckDB function (U2): its value has the Logica type of DuckDB's return type where
    /// that is a number, a string or a boolean, else any; its arguments, positional or named, are any.</summary>
    public static Signature OfDuckDb(Model.DuckDbFunction function)
    {
        ArgumentNullException.ThrowIfNull(function);
        var signature = new Signature();
        object value = Model.DuckDbCatalog.LogicaType(function.ReturnType) is { } type ? Atom.Named(type)! : Atom.Any;
        signature.Add(FieldKey.LogicaValue, new Cell(value));
        signature.Add(FieldKey.Rest, new Cell(RecordOf.Open()));
        return signature;
    }

    /// <summary>The analytic functions (<c>CumulativeSum</c>, <c>WindowMax</c>, ...), whose second and third
    /// arguments are lists of columns.</summary>
    public static bool IsAnalytic(string function) =>
        function is "CumulativeSum" or "CumulativeMax" or "CumulativeMin" or "WindowSum" or "WindowMax" or "WindowMin";

    private static FieldKey P(int position) => FieldKey.Of(position);

    private static FieldKey N(string name) => FieldKey.Of(name);

    private static KeyValuePair<FieldKey, object> F(FieldKey key, object value) => new(key, value);

    private static FrozenDictionary<string, Signature> Build()
    {
        var x = new Cell(Atom.Any);
        var y = new Cell(Atom.Any);
        var specialX = new Cell(Atom.Any);
        var listOfE = new Cell(Atom.Any);
        var e = new Cell(Atom.Singular);
        Unification.UnifyListElement(listOfE, e);
        var sequential = new Cell(Atom.Sequential);
        Atom num = Atom.Num;
        Atom str = Atom.Str;
        Atom @bool = Atom.Bool;
        Atom time = Atom.Time;
        Atom any = Atom.Any;

        var types = new Dictionary<string, KeyValuePair<FieldKey, object>[]>(StringComparer.Ordinal)
        {
            ["Aggr"] = [F(P(0), x), F(Value, x)],
            ["=="] = [F(Left, x), F(Right, x), F(Value, @bool)],
            ["="] = [F(Left, x), F(Right, x), F(Value, x)],
            ["~"] = [F(Left, x), F(Right, x), F(Value, @bool)],
            ["++"] = [F(Left, sequential), F(Right, sequential), F(Value, sequential)],
            ["+"] = [F(Left, num), F(Right, num), F(Value, num)],
            ["*"] = [F(Left, num), F(Right, num), F(Value, num)],
            ["^"] = [F(Left, num), F(Right, num), F(Value, num)],
            ["Num"] = [F(P(0), num), F(Value, num)],
            ["Str"] = [F(P(0), str), F(Value, str)],
            ["Time"] = [F(Value, time)],
            ["Agg+"] = [F(P(0), num), F(Value, num)],
            ["List"] = [F(P(0), e), F(Value, listOfE)],
            ["Set"] = [F(P(0), e), F(Value, listOfE)],
            ["->"] = [F(Left, x), F(Right, y), F(Value, RecordOf.Closing(F(N("arg"), x), F(N("value"), y)))],
            ["ArgMin"] = [F(P(0), RecordOf.Closing(F(N("arg"), specialX), F(N("value"), y))), F(Value, specialX)],
            ["ArgMax"] = [F(P(0), RecordOf.Closing(F(N("arg"), specialX), F(N("value"), y))), F(Value, specialX)],
            ["ArgMinK"] = [F(P(0), RecordOf.Closing(F(N("arg"), e), F(N("value"), y))), F(P(1), num), F(Value, new ListOf(e))],
            ["ArgMaxK"] = [F(P(0), RecordOf.Closing(F(N("arg"), e), F(N("value"), y))), F(P(1), num), F(Value, new ListOf(e))],
            ["Range"] = [F(P(0), num), F(Value, new ListOf(num))],
            ["Length"] = [F(P(0), str), F(Value, num)],
            ["Size"] = [F(P(0), new ListOf(Atom.Singular)), F(Value, num)],
            ["-"] = [F(P(0), num), F(Left, num), F(Right, num), F(Value, num)],
            ["Min"] = [F(P(0), x), F(Value, x)],
            ["Sum"] = [F(P(0), num), F(Value, num)],
            ["Avg"] = [F(P(0), num), F(Value, num)],
            ["Max"] = [F(P(0), x), F(Value, x)],
            ["Array"] = [F(P(0), RecordOf.Closing(F(N("arg"), x), F(N("value"), e))), F(Value, new ListOf(e))],
            ["ValueOfUnnested"] = [F(P(0), x), F(Value, x)],
            ["RecordAsJson"] = [F(P(0), RecordOf.Open()), F(Value, str)],
            [">"] = [F(Left, x), F(Right, x), F(Value, @bool)],
            ["ArrayConcat"] = [F(P(0), new ListOf(e)), F(P(1), new ListOf(e)), F(Value, new ListOf(e))],
            ["Substr"] = [F(P(0), str), F(P(1), num), F(P(2), num), F(Value, str)],
            ["Fingerprint"] = [F(P(0), str), F(Value, num)],
            ["Abs"] = [F(P(0), num), F(Value, num)],
            ["!"] = [F(P(0), @bool), F(Value, @bool)],
            ["||"] = [F(Left, @bool), F(Right, @bool), F(Value, @bool)],
            ["IsNull"] = [F(P(0), any), F(Value, @bool)],
            ["ToString"] = [F(P(0), any), F(Value, str)],
            ["Join"] = [F(P(0), any), F(P(1), any), F(Value, str)],
            ["ToInt64"] = [F(P(0), any), F(Value, num)],
            ["ToFloat64"] = [F(P(0), any), F(Value, num)],
            ["AnyValue"] = [F(P(0), x), F(Value, x)],
            ["Format"] = [F(P(0), str), F(P(1), any), F(P(2), any), F(P(3), any), F(P(4), any), F(P(5), any), F(P(6), any), F(Value, str)],
            ["Split"] = [F(P(0), str), F(P(1), str), F(Value, new ListOf(str))],
            ["Element"] = [F(P(0), listOfE), F(P(1), num), F(Value, e)],
            ["MagicalEntangle"] = [F(P(0), x), F(P(1), any), F(Value, x)],
            ["Count"] = [F(P(0), any), F(Value, num)],
            ["1"] = [F(P(0), x), F(Value, x)],
            ["Least"] = [.. Enumerable.Range(0, 8).Select(i => F(P(i), x)), F(Value, x)],
            ["Greatest"] = [.. Enumerable.Range(0, 8).Select(i => F(P(i), x)), F(Value, x)],
            ["CurrentTimestamp"] = [F(Value, time)],
            ["Coalesce"] = [.. Enumerable.Range(0, 4).Select(i => F(P(i), x)), F(Value, x)],

            // Logicanet's: the reference types no analytic function, so their value is Any. The second and third
            // arguments are lists of columns, not list values (RuleInference leaves their elements apart).
            ["CumulativeSum"] = [F(P(0), num), F(P(1), any), F(P(2), any), F(Value, num)],
            ["CumulativeMax"] = [F(P(0), x), F(P(1), any), F(P(2), any), F(Value, x)],
            ["WindowSum"] = [F(P(0), num), F(P(1), any), F(P(2), any), F(P(3), num), F(Value, num)],
            ["WindowMax"] = [F(P(0), x), F(P(1), any), F(P(2), any), F(P(3), num), F(Value, x)],
        };
        types["CumulativeMin"] = types["CumulativeMax"];
        types["WindowMin"] = types["WindowMax"];
        types["<"] = types["<="] = types[">="] = types[">"];
        types["Sin"] = types["Cos"] = types["Log"] = types["Exp"] = types["Sqrt"] = types["Floor"] = types["Abs"];
        types["%"] = types["/"] = types["*"];
        types["&&"] = types["||"];

        // Every field gets a cell of its own, linking to a shared cell or holding the value (TypeReference(v)).
        var table = new Dictionary<string, Signature>(StringComparer.Ordinal);
        foreach (var (name, fields) in types)
        {
            var signature = new Signature();
            foreach (var (key, value) in fields)
            {
                signature.Add(key, new Cell(value));
            }

            table[name] = signature;
        }

        return table.ToFrozenDictionary(StringComparer.Ordinal);
    }
}
