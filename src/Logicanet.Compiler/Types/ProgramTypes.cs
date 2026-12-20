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
// Ported to C# for Logicanet from type_inference/research/infer.py (TypesInferenceEngine, TypeCollector,
// RenderPredicateSignature) and compiler/universe.py (RunTypechecker); changed from the original.

using System.Collections.Immutable;
using System.Text;
using Logicanet.Compiler.Core;
using Logicanet.Compiler.Model;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Types;

/// <summary>A predicate's signature: its columns in the order of its first rule's head, and their types.</summary>
public sealed class PredicateSignature(string name, ImmutableArray<KeyValuePair<FieldKey, LogicaType>> fields)
{
    /// <summary>The predicate.</summary>
    public string Name { get; } = name;

    /// <summary>The columns (<c>logica_value</c> for a functional value, <c>*</c> for <c>..rest</c>) and their
    /// types.</summary>
    public ImmutableArray<KeyValuePair<FieldKey, LogicaType>> Fields { get; } = fields;

    /// <summary>The type of column <paramref name="key"/>, or null.</summary>
    public LogicaType? this[FieldKey key]
    {
        get
        {
            foreach (var (k, v) in Fields)
            {
                if (k == key)
                {
                    return v;
                }
            }

            return null;
        }
    }

    /// <summary>The reference's text (<c>RenderPredicateSignature</c>): <c>type Q(Num, Str, c: Bool) = Num;</c>.</summary>
    public string Render()
    {
        var builder = new StringBuilder("type ").Append(Name).Append('(');
        bool first = true;
        foreach (var (key, type) in Fields)
        {
            if (key == FieldKey.LogicaValue)
            {
                continue;
            }

            if (!first)
            {
                builder.Append(", ");
            }

            first = false;
            if (!key.IsIndex)
            {
                builder.Append(key.Name).Append(": ");
            }

            builder.Append(type.Render());
        }

        builder.Append(')');
        if (this[FieldKey.LogicaValue] is { } value)
        {
            builder.Append(" = ").Append(value.Render());
        }

        return builder.Append(';').ToString();
    }

    /// <inheritdoc/>
    public override string ToString() => Render();
}

/// <summary>An instance a predicate's clauses were typed in: the predicate, the phase, the level, and for a helper the
/// member that reads it.</summary>
internal readonly record struct InstanceKey(string Predicate, TypingPhase Phase, int Level, string? Reader);

/// <summary>Which typing of a clause: how often the reference's unfolding of recursion typed a copy of it.</summary>
public enum TypingPhase
{
    /// <summary>The one typing of a clause outside recursion.</summary>
    Rule,

    /// <summary>The template (<c>P_ROne</c>, <c>P_recursive_head</c>): recursive mentions unconstrained.</summary>
    Template,

    /// <summary>A diamond's step (<c>P_diamond</c>): recursive mentions read the portals, whose columns are
    /// unknown.</summary>
    Step,

    /// <summary>A level of an iterative, horizontal or vertical component (<c>P_ifr3</c>, <c>P_fr3</c>,
    /// <c>P_r3</c>).</summary>
    Level,

    /// <summary>The final application, under the predicate's own name: what every other rule sees.</summary>
    Final,
}

/// <summary>The types of one clause in one phase: a type per expression.</summary>
public sealed class RuleTyping
{
    private readonly LogicaType[] types;

    internal RuleTyping(RuleShape shape, LogicaType[] types, TypingPhase phase, int level, string? reader, bool instanceIsNil)
    {
        Shape = shape;
        this.types = types;
        Phase = phase;
        Level = level;
        Reader = reader;
        InstanceIsNil = instanceIsNil;
    }

    /// <summary>The clause.</summary>
    public Clause Clause => Shape.Clause;

    /// <summary>The phase.</summary>
    public TypingPhase Phase { get; }

    /// <summary>The level of <see cref="TypingPhase.Level"/>, else 0.</summary>
    public int Level { get; }

    /// <summary>For a helper of a multi-body aggregation typed with the member that reads it: that member.</summary>
    public string? Reader { get; }

    /// <summary>True when the instance this clause was typed in (a level of flat or vertical recursion, a helper in
    /// it) is proven empty, as the reference's <c>RemoveRulesProvenToBeNil</c> proves it: its readers read nil.</summary>
    public bool InstanceIsNil { get; }

    internal RuleShape Shape { get; }

    internal LogicaType TypeOfNode(int node) => types[Shape.Nodes[node].Cell];

    /// <summary>The type of a term of the clause.</summary>
    public LogicaType TypeOf(Term term)
    {
        int node = Shape.NodeOf(term);
        return node >= 0 ? TypeOfNode(node) : throw new ArgumentException("The term is not one of the clause's.", nameof(term));
    }

    /// <summary>The type of a head aggregation (of its call <c>Agg(argument)</c>).</summary>
    public LogicaType TypeOf(Aggregate aggregate)
    {
        int node = Shape.NodeOf(aggregate);
        return node >= 0 ? TypeOfNode(node) : throw new ArgumentException("The aggregate is not one of the clause's.", nameof(aggregate));
    }
}

/// <summary>
/// Rung 4, types: what the reference's type inference makes of a program (<c>RunTypechecker</c>), for DuckDB.
/// </summary>
/// <remarks>
/// <para>One pass of destructive unification per clause, callees first; a call unifies with a copy of the callee's
/// signature as it is then, the rules of one predicate with each other through its signature (report 08 §5–§6).</para>
/// <para>The reference types recursion after unfolding it, once per copy the unfolding made. Logicanet keeps recursion
/// whole and types each clause of a recursive component once per phase of that unfolding, against the same
/// environments (report 08 §7, §13.4): this reproduces the reference's types, including the columns it leaves
/// <c>Any</c>.</para>
/// </remarks>
public sealed class ProgramTypes
{
    private readonly Dictionary<Clause, ImmutableArray<RuleTyping>> typingsOf = new(ReferenceEqualityComparer.Instance);

    internal ProgramTypes(
        bool isTyped,
        ImmutableDictionary<string, PredicateSignature> signatures,
        ImmutableArray<RuleTyping> typings,
        ImmutableArray<KeyValuePair<string, string>> definitions)
    {
        IsTyped = isTyped;
        Signatures = signatures;
        Typings = typings;
        Definitions = definitions;
        var builder = new Dictionary<Clause, ImmutableArray<RuleTyping>.Builder>(ReferenceEqualityComparer.Instance);
        foreach (RuleTyping typing in typings)
        {
            if (!builder.TryGetValue(typing.Clause, out var list))
            {
                list = ImmutableArray.CreateBuilder<RuleTyping>();
                builder[typing.Clause] = list;
            }

            list.Add(typing);
        }

        foreach (var (clause, list) in builder)
        {
            typingsOf[clause] = list.ToImmutable();
        }

        Preamble = string.Join("\n", definitions.Select(static d => d.Value));
    }

    /// <summary>False when the program is not type checked: its engine is not DuckDB, or
    /// <c>@Engine(..., type_checking: false)</c>.</summary>
    public bool IsTyped { get; }

    /// <summary>The signature of every predicate with rules: the program's, the copies functors made, the library's.
    /// A recursive predicate has the signature of its final phase. Also the signature of every table given to
    /// <see cref="Infer"/> that the program has no rules for, as given.</summary>
    public ImmutableDictionary<string, PredicateSignature> Signatures { get; }

    /// <summary>Every typing, in the order inference made them.</summary>
    public ImmutableArray<RuleTyping> Typings { get; }

    /// <summary>The record types of the program and their DuckDB statements
    /// (<c>-- Logica type: name</c> and <c>drop type if exists ...; create type ... as struct(...);</c>), simpler types
    /// first.</summary>
    public ImmutableArray<KeyValuePair<string, string>> Definitions { get; }

    /// <summary>The statements of <see cref="Definitions"/> joined by line breaks (<c>typing_preamble</c>).</summary>
    public string Preamble { get; }

    /// <summary>The signature cells of every instance a clause was typed in (rung 5's second pass reads the signatures as
    /// they are when inference is over, like the reference's <c>predicate_signatures</c>).</summary>
    internal IReadOnlyDictionary<InstanceKey, Signature> InstanceCells { get; init; } = new Dictionary<InstanceKey, Signature>();

    /// <summary>The signature cells of each predicate: what every rule outside its component reads.</summary>
    internal IReadOnlyDictionary<string, Signature> PublishedCells { get; init; } = new Dictionary<string, Signature>(StringComparer.Ordinal);

    /// <summary>The typings of a clause, in the order they were made.</summary>
    public ImmutableArray<RuleTyping> TypingsOf(Clause clause) =>
        typingsOf.TryGetValue(clause, out var typings) ? typings : [];

    /// <summary>Infers the types of a program.</summary>
    /// <param name="model">The program.</param>
    /// <param name="tables">The column types of tables of the database the program reads, each the signature of a
    /// predicate under its name, or null. A predicate without rules is an external table whose columns the reference
    /// leaves unknown, so a rule that needs their types does not compile (a list of them, a record of <c>Cast</c>). A
    /// table given here is typed as if the program had facts of those types: its signature is the given one, which
    /// every rule that reads it sees, and it counts for the order of typing as a predicate of facts does. A table the
    /// program has rules for keeps the types of its rules. Without tables a program is typed as the reference types
    /// it.</param>
    /// <exception cref="LogicaCompileException">A type error.</exception>
    /// <exception cref="ArgumentException">A table is given twice, or a column's type is a conflict.</exception>
    public static ProgramTypes Infer(ProgramModel model, IEnumerable<PredicateSignature>? tables = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        return new TypeInference(model, tables).Run();
    }
}
