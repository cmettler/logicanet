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
// Ported to C# for Logicanet from compiler/rule_translate.py (the expressions of RuleStructure: AllMentionedVariables,
// ReplaceVariable, dictionary equality); changed from the original.

using System.Collections.Immutable;
using Logicanet.Compiler.Types;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Queries;

/// <summary>A variable of a draft: a user's (scoped like the reference's disambiguation) or one the compiler made (the
/// reference's <c>x_N</c>).</summary>
internal sealed class DVar(string name, bool isUser)
{
    /// <summary>The user's name, without the reference's <c># disambiguated with</c> suffix; <c>x</c> for a made
    /// one.</summary>
    public string Name { get; } = name;

    /// <summary>The reference's <c>not name.startswith('x_')</c>.</summary>
    public bool IsUser { get; } = isUser;

    public override string ToString() => Name;
}

/// <summary>Whether a node has the reference's <c>expression_heritage</c> key, and its text.</summary>
internal readonly record struct DHeritage(bool Present, string? Text, SourceSpan? Span)
{
    public static DHeritage Absent => default;

    public static DHeritage Of(SourceSpan? span) =>
        span is { } s ? new DHeritage(true, s.Text.ToString(), s) : new DHeritage(true, null, null);

    public bool SameAs(DHeritage other) => Present == other.Present && string.Equals(Text, other.Text, StringComparison.Ordinal);
}

/// <summary>A source node's <c>type</c> dictionary, as far as equality sees it: in a typed program every parsed node
/// carries one with its <c>type_id</c> (its number in its rule's typing) and its type, and the reference compares
/// dictionaries, so two parsed nodes are equal when their contents, numbers and types are (copies of one node, or by
/// coincidence nodes of two rules).</summary>
internal readonly record struct NodeToken(int TypeId, string Type)
{
    public static bool Same(NodeToken? a, NodeToken? b) => a == b;

    /// <summary>The token of shape node <paramref name="node"/> of a typing.</summary>
    public static NodeToken? Of(RuleTyping? typing, int node) =>
        typing is null || node < 0 ? null : new NodeToken(typing.Shape.TypeIds()[node], typing.TypeOfNode(node).Render());
}

/// <summary>An expression of a draft. Immutable: a substitution builds new nodes that keep the identity of the old
/// (the reference changes its dictionaries in place).</summary>
internal abstract record DTerm
{
    /// <summary>The type the reference's dictionary carries into the second type pass: the enclosing structure's for a
    /// node of a combine; null to take rung 4's (a node from source) or none (a node the compiler made).</summary>
    public LogicaType? Remembered { get; init; }

    /// <summary>The identity of the reference's dictionary: copies made by substitution keep it, deep copies do
    /// not.</summary>
    public object Identity { get; init; } = new object();
}

/// <summary>A mention of a variable, in one of the reference's spellings (they decide equality).</summary>
/// <param name="Variable">The variable.</param>
/// <param name="Heritage">The mention's text, if it has the key.</param>
/// <param name="Token">The <c>type</c> of a parsed occurrence (shared by all occurrences of a variable), or of a
/// predicate value turned into a variable; null where the compiler made the mention.</param>
/// <param name="DontExpand">The reference's mark on the variable of <c>ValueOfUnnested</c>.</param>
internal sealed record DVarRef(DVar Variable, DHeritage Heritage, NodeToken? Token, bool DontExpand = false) : DTerm
{
    /// <summary>For a parsed occurrence: the typing and shape node it was typed as (rung 4).</summary>
    public RuleTyping? Typing { get; init; }

    public int ShapeNode { get; init; } = -1;

    public static DVarRef Plain(DVar variable) => new DVarRef(variable, DHeritage.Absent, null);
}

internal enum DKind
{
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

/// <summary>A node that is not a variable.</summary>
internal sealed record DNode : DTerm
{
    public required DKind Kind { get; init; }

    /// <summary>The number's text, the string, the predicate, the called function.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>The field of a subscript (the reference's <c>the_symbol</c>: a number for a positional field).</summary>
    public FieldKey Field { get; init; }

    public bool BoolValue { get; init; }

    public ImmutableArray<KeyValuePair<FieldKey, DTerm>> Arguments { get; init; } = [];

    public ImmutableArray<DTerm> Elements { get; init; } = [];

    public DTerm? Child { get; init; }

    public ImmutableArray<KeyValuePair<DTerm, DTerm>> Branches { get; init; } = [];

    public DCombine? Combine { get; init; }

    public DHeritage Heritage { get; init; }

    public NodeToken? Token { get; init; }

    /// <summary>For a node from source: the typing it was typed in (rung 4), and the shape node.</summary>
    public RuleTyping? Typing { get; init; }

    public int ShapeNode { get; init; } = -1;

    public DNode With(
        ImmutableArray<KeyValuePair<FieldKey, DTerm>>? arguments = null,
        ImmutableArray<DTerm>? elements = null,
        DTerm? child = null,
        ImmutableArray<KeyValuePair<DTerm, DTerm>>? branches = null,
        DCombine? combine = null) =>
        this with
        {
            Arguments = arguments ?? Arguments,
            Elements = elements ?? Elements,
            Child = child ?? Child,
            Branches = branches ?? Branches,
            Combine = combine ?? Combine,
        };

    public static DNode Call(string function, params ReadOnlySpan<KeyValuePair<FieldKey, DTerm>> arguments) =>
        new DNode { Kind = DKind.Call, Name = function, Arguments = [.. arguments] };

    public static KeyValuePair<FieldKey, DTerm> Arg(FieldKey key, DTerm value) => new(key, value);
}

internal enum CombineKind
{
    Aggregate,
    Negation,
}

/// <summary>An aggregation or negation not yet compiled: the reference's <c>{'combine': rule}</c>, whose head is
/// <c>Combine(logica_value? Agg= e)</c>.</summary>
internal sealed class DCombine
{
    public required CombineKind Kind { get; init; }

    /// <summary>The head's aggregating call <c>Agg(e)</c> (<c>Min(1)</c> for a negation).</summary>
    public required DNode Aggregation { get; init; }

    public required ImmutableArray<DGoal> Body { get; init; }

    public required SourceSpan FullText { get; init; }

    /// <summary>The instance of the clause the combine is written in: its atoms read what they read there, also when
    /// the clause was injected into another.</summary>
    public required QueryContext Context { get; init; }

    public DCombine With(DNode aggregation, ImmutableArray<DGoal> body) =>
        new DCombine { Kind = Kind, Aggregation = aggregation, Body = body, FullText = FullText, Context = Context };
}

/// <summary>A conjunct before extraction.</summary>
internal abstract class DGoal;

/// <summary><c>{predicate: ...}</c>: a table, a condition (<c>&lt;</c>, <c>IsNull</c>, ...), or a negation's
/// <c>IsNull(combine)</c>.</summary>
internal sealed class DAtom(string predicate, ImmutableArray<KeyValuePair<FieldKey, DTerm>> arguments, ImmutableArray<ImmutableArray<string>> excepts) : DGoal
{
    public string Predicate { get; } = predicate;

    public ImmutableArray<KeyValuePair<FieldKey, DTerm>> Arguments { get; } = arguments;

    /// <summary>Per argument, the fields listed before a <c>..rest</c> (empty when none).</summary>
    public ImmutableArray<ImmutableArray<string>> Excepts { get; } = excepts;

    /// <summary>For a predicate value turned into a conjunct: the call's text.</summary>
    public SourceSpan? CallHeritage { get; init; }
}

internal sealed class DUnify(DTerm left, DTerm right) : DGoal
{
    public DTerm Left { get; } = left;

    public DTerm Right { get; } = right;
}

internal sealed class DInclusion(DTerm element, DTerm list) : DGoal
{
    public DTerm Element { get; } = element;

    public DTerm List { get; } = list;
}

internal sealed class DAnd(ImmutableArray<DGoal> goals) : DGoal
{
    public ImmutableArray<DGoal> Goals { get; } = goals;
}

internal sealed class DOr(ImmutableArray<DGoal> goals) : DGoal
{
    public ImmutableArray<DGoal> Goals { get; } = goals;
}

/// <summary>Operations on draft terms: the reference's equality of dictionaries, variables mentioned, substitution.</summary>
internal static class Terms
{
    /// <summary>Python's <c>==</c> on the two dictionaries.</summary>
    public static bool Same(DTerm a, DTerm b)
    {
        if (ReferenceEquals(a, b))
        {
            return true;
        }

        switch (a)
        {
            case DVarRef va when b is DVarRef vb:
                return ReferenceEquals(va.Variable, vb.Variable) && va.DontExpand == vb.DontExpand
                    && va.Heritage.SameAs(vb.Heritage) && NodeToken.Same(va.Token, vb.Token);
            case DNode na when b is DNode nb:
                if (na.Kind != nb.Kind || !string.Equals(na.Name, nb.Name, StringComparison.Ordinal) || na.BoolValue != nb.BoolValue
                    || na.Field != nb.Field
                    || !na.Heritage.SameAs(nb.Heritage) || !NodeToken.Same(na.Token, nb.Token)
                    || na.Arguments.Length != nb.Arguments.Length || na.Elements.Length != nb.Elements.Length
                    || na.Branches.Length != nb.Branches.Length)
                {
                    return false;
                }

                for (int i = 0; i < na.Arguments.Length; i++)
                {
                    if (na.Arguments[i].Key != nb.Arguments[i].Key || !Same(na.Arguments[i].Value, nb.Arguments[i].Value))
                    {
                        return false;
                    }
                }

                for (int i = 0; i < na.Elements.Length; i++)
                {
                    if (!Same(na.Elements[i], nb.Elements[i]))
                    {
                        return false;
                    }
                }

                for (int i = 0; i < na.Branches.Length; i++)
                {
                    if (!Same(na.Branches[i].Key, nb.Branches[i].Key) || !Same(na.Branches[i].Value, nb.Branches[i].Value))
                    {
                        return false;
                    }
                }

                if ((na.Child is null) != (nb.Child is null) || (na.Child is not null && !Same(na.Child, nb.Child!)))
                {
                    return false;
                }

                return (na.Combine is null) == (nb.Combine is null) && (na.Combine is null || Same(na.Combine, nb.Combine!));
            default:
                return false;
        }
    }

    private static bool Same(DCombine a, DCombine b)
    {
        if (ReferenceEquals(a, b))
        {
            return true;
        }

        if (a.Kind != b.Kind || !Same(a.Aggregation, b.Aggregation) || a.Body.Length != b.Body.Length)
        {
            return false;
        }

        for (int i = 0; i < a.Body.Length; i++)
        {
            if (!Same(a.Body[i], b.Body[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool Same(DGoal a, DGoal b) =>
        (a, b) switch
        {
            (DAtom x, DAtom y) => x.Predicate == y.Predicate && x.Arguments.Length == y.Arguments.Length
                && x.Arguments.Select((arg, i) => arg.Key == y.Arguments[i].Key && Same(arg.Value, y.Arguments[i].Value)).All(static s => s),
            (DUnify x, DUnify y) => Same(x.Left, y.Left) && Same(x.Right, y.Right),
            (DInclusion x, DInclusion y) => Same(x.Element, y.Element) && Same(x.List, y.List),
            (DAnd x, DAnd y) => x.Goals.Length == y.Goals.Length && x.Goals.Select((g, i) => Same(g, y.Goals[i])).All(static s => s),
            (DOr x, DOr y) => x.Goals.Length == y.Goals.Length && x.Goals.Select((g, i) => Same(g, y.Goals[i])).All(static s => s),
            _ => false,
        };

    /// <summary>The variables an expression mentions (<c>AllMentionedVariables</c>); into combines only when
    /// asked.</summary>
    public static void Mentioned(DTerm term, HashSet<DVar> into, bool diveInCombines)
    {
        switch (term)
        {
            case DVarRef v:
                into.Add(v.Variable);
                break;
            case DNode n:
                foreach (var (_, value) in n.Arguments)
                {
                    Mentioned(value, into, diveInCombines);
                }

                foreach (DTerm element in n.Elements)
                {
                    Mentioned(element, into, diveInCombines);
                }

                if (n.Child is not null)
                {
                    Mentioned(n.Child, into, diveInCombines);
                }

                foreach (var (condition, consequence) in n.Branches)
                {
                    Mentioned(condition, into, diveInCombines);
                    Mentioned(consequence, into, diveInCombines);
                }

                if (n.Combine is not null && diveInCombines)
                {
                    Mentioned(n.Combine, into);
                }

                break;
        }
    }

    public static void Mentioned(DCombine combine, HashSet<DVar> into)
    {
        Mentioned(combine.Aggregation, into, true);
        foreach (DGoal goal in combine.Body)
        {
            Mentioned(goal, into);
        }
    }

    public static void Mentioned(DGoal goal, HashSet<DVar> into)
    {
        switch (goal)
        {
            case DAtom atom:
                foreach (var (_, value) in atom.Arguments)
                {
                    Mentioned(value, into, true);
                }

                break;
            case DUnify unify:
                Mentioned(unify.Left, into, true);
                Mentioned(unify.Right, into, true);
                break;
            case DInclusion inclusion:
                Mentioned(inclusion.Element, into, true);
                Mentioned(inclusion.List, into, true);
                break;
            case DAnd and:
                foreach (DGoal g in and.Goals)
                {
                    Mentioned(g, into);
                }

                break;
            case DOr or:
                foreach (DGoal g in or.Goals)
                {
                    Mentioned(g, into);
                }

                break;
        }
    }

    public static HashSet<DVar> Mentioned(DTerm term, bool diveInCombines)
    {
        var result = new HashSet<DVar>(ReferenceEqualityComparer.Instance);
        Mentioned(term, result, diveInCombines);
        return result;
    }

    /// <summary>Every mention of <paramref name="variable"/>, into combines too, replaced by <paramref name="value"/>
    /// (<c>ReplaceVariable</c>).</summary>
    public static DTerm Replace(DTerm term, DVar variable, DTerm value)
    {
        switch (term)
        {
            case DVarRef v:
                return ReferenceEquals(v.Variable, variable) ? value : term;
            case DNode n:
            {
                bool changed = false;
                ImmutableArray<KeyValuePair<FieldKey, DTerm>> arguments = n.Arguments;
                if (!arguments.IsEmpty)
                {
                    var builder = ImmutableArray.CreateBuilder<KeyValuePair<FieldKey, DTerm>>(arguments.Length);
                    foreach (var (key, argument) in arguments)
                    {
                        DTerm replaced = Replace(argument, variable, value);
                        changed |= !ReferenceEquals(replaced, argument);
                        builder.Add(new KeyValuePair<FieldKey, DTerm>(key, replaced));
                    }

                    arguments = builder.MoveToImmutable();
                }

                ImmutableArray<DTerm> elements = n.Elements;
                if (!elements.IsEmpty)
                {
                    var builder = ImmutableArray.CreateBuilder<DTerm>(elements.Length);
                    foreach (DTerm element in elements)
                    {
                        DTerm replaced = Replace(element, variable, value);
                        changed |= !ReferenceEquals(replaced, element);
                        builder.Add(replaced);
                    }

                    elements = builder.MoveToImmutable();
                }

                DTerm? child = n.Child is null ? null : Replace(n.Child, variable, value);
                changed |= !ReferenceEquals(child, n.Child);
                ImmutableArray<KeyValuePair<DTerm, DTerm>> branches = n.Branches;
                if (!branches.IsEmpty)
                {
                    var builder = ImmutableArray.CreateBuilder<KeyValuePair<DTerm, DTerm>>(branches.Length);
                    foreach (var (condition, consequence) in branches)
                    {
                        DTerm c = Replace(condition, variable, value);
                        DTerm t = Replace(consequence, variable, value);
                        changed |= !ReferenceEquals(c, condition) || !ReferenceEquals(t, consequence);
                        builder.Add(new KeyValuePair<DTerm, DTerm>(c, t));
                    }

                    branches = builder.MoveToImmutable();
                }

                DCombine? combine = n.Combine is null ? null : Replace(n.Combine, variable, value);
                changed |= !ReferenceEquals(combine, n.Combine);
                return changed ? n.With(arguments, elements, child, branches, combine) : n;
            }

            default:
                return term;
        }
    }

    public static DCombine Replace(DCombine combine, DVar variable, DTerm value)
    {
        var aggregation = (DNode)Replace(combine.Aggregation, variable, value);
        bool changed = !ReferenceEquals(aggregation, combine.Aggregation);
        var body = ImmutableArray.CreateBuilder<DGoal>(combine.Body.Length);
        foreach (DGoal goal in combine.Body)
        {
            DGoal replaced = Replace(goal, variable, value);
            changed |= !ReferenceEquals(replaced, goal);
            body.Add(replaced);
        }

        return changed ? combine.With(aggregation, body.MoveToImmutable()) : combine;
    }

    public static DGoal Replace(DGoal goal, DVar variable, DTerm value)
    {
        switch (goal)
        {
            case DAtom atom:
            {
                bool changed = false;
                var arguments = ImmutableArray.CreateBuilder<KeyValuePair<FieldKey, DTerm>>(atom.Arguments.Length);
                foreach (var (key, argument) in atom.Arguments)
                {
                    DTerm replaced = Replace(argument, variable, value);
                    changed |= !ReferenceEquals(replaced, argument);
                    arguments.Add(new KeyValuePair<FieldKey, DTerm>(key, replaced));
                }

                return changed ? new DAtom(atom.Predicate, arguments.MoveToImmutable(), atom.Excepts) { CallHeritage = atom.CallHeritage } : atom;
            }

            case DUnify unify:
            {
                DTerm left = Replace(unify.Left, variable, value);
                DTerm right = Replace(unify.Right, variable, value);
                return ReferenceEquals(left, unify.Left) && ReferenceEquals(right, unify.Right) ? unify : new DUnify(left, right);
            }

            case DInclusion inclusion:
            {
                DTerm element = Replace(inclusion.Element, variable, value);
                DTerm list = Replace(inclusion.List, variable, value);
                return ReferenceEquals(element, inclusion.Element) && ReferenceEquals(list, inclusion.List) ? inclusion : new DInclusion(element, list);
            }

            case DAnd and:
                return new DAnd([.. and.Goals.Select(g => Replace(g, variable, value))]);
            case DOr or:
                return new DOr([.. or.Goals.Select(g => Replace(g, variable, value))]);
            default:
                return goal;
        }
    }

    /// <summary>A deep copy (<c>copy.deepcopy</c>): new identities, the same tokens.</summary>
    public static DTerm Copy(DTerm term) =>
        term switch
        {
            DVarRef v => v with { Identity = new object() },
            DNode n => n with
            {
                Identity = new object(),
                Arguments = [.. n.Arguments.Select(static a => new KeyValuePair<FieldKey, DTerm>(a.Key, Copy(a.Value)))],
                Elements = [.. n.Elements.Select(Copy)],
                Child = n.Child is null ? null : Copy(n.Child),
                Branches = [.. n.Branches.Select(static b => new KeyValuePair<DTerm, DTerm>(Copy(b.Key), Copy(b.Value)))],
            },
            _ => term,
        };
}
