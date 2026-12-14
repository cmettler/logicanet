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
// Ported to C# for Logicanet from compiler/rule_translate.py (ExtractRuleStructure, DisambiguateCombineVariables,
// InlinePredicateValues, HeadToSelect, ExtractConjunctiveStructure) and compiler/dialects.py (DecorateCombineRule);
// changed from the original.

using System.Collections.Immutable;
using Logicanet.Compiler.Core;
using Logicanet.Compiler.Types;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Queries;

/// <summary>A head field of a rule before extraction.</summary>
internal sealed record DHeadField(FieldKey Key, DTerm Value, bool Aggregated);

/// <summary>A rule before extraction: the reference's rule dictionary, as a fresh deep copy.</summary>
internal sealed class DRule
{
    public required string Predicate { get; init; }

    public required SourceSpan FullText { get; init; }

    public required bool Distinct { get; init; }

    public required List<DHeadField> Head { get; init; }

    public List<DGoal>? Body { get; set; }

    public ImmutableArray<KeyValuePair<FieldKey, DTerm>> OrderBy { get; set; } = [];

    public ImmutableArray<KeyValuePair<FieldKey, DTerm>> Limit { get; set; } = [];
}

/// <summary>
/// Turns a core clause into a fresh draft rule, and a draft rule into a structure (<c>ExtractRuleStructure</c>).
/// </summary>
internal static class Extraction
{
    /// <summary>
    /// A fresh copy of a clause with its own variables. Variables are scoped as the reference disambiguates them: a
    /// variable first seen inside an aggregation or negation is the combine's own, one seen outside is shared (the
    /// correlation).
    /// </summary>
    /// <param name="clause">The clause.</param>
    /// <param name="typing">Its typing in the phase it is compiled in; null for an untyped program (nodes then compare by
    /// structure, as the reference's untyped dictionaries do).</param>
    /// <param name="context">The instance of the clause: what its combines' atoms read.</param>
    public static DRule Instantiate(Clause clause, RuleTyping? typing, QueryContext context)
    {
        var converter = new Converter(typing, context);
        var scope = converter.NewScope(null, LevelNames(clause));
        var head = new List<DHeadField>(clause.Head.Items.Length);
        foreach (Argument argument in clause.Head.Items)
        {
            if (argument.Aggregate is { } aggregate)
            {
                head.Add(new DHeadField(argument.Key, converter.AggregateCall(aggregate.Function, aggregate.Argument, aggregate.Text, aggregate, scope), true));
            }
            else
            {
                head.Add(new DHeadField(argument.Key, converter.Term(argument.Value!, scope), false));
            }
        }

        return new DRule
        {
            Predicate = clause.Predicate,
            FullText = clause.FullText,
            Distinct = clause.IsDistinct,
            Head = head,
            Body = clause.Body is null ? null : [.. clause.Body.Goals.Select(g => converter.Goal(g, scope))],
            OrderBy = clause.OrderBy is null ? [] : converter.Arguments(clause.OrderBy, scope),
            Limit = clause.Limit is null ? [] : converter.Arguments(clause.Limit, scope),
        };
    }

    // The variable names of a level: everything outside aggregations and negations.
    private static HashSet<string> LevelNames(Clause clause)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (Argument argument in clause.Head.Items)
        {
            LevelNames(argument, names);
        }

        if (clause.Body is not null)
        {
            LevelNames(clause.Body, names);
        }

        foreach (Arguments? arguments in (ReadOnlySpan<Arguments?>)[clause.OrderBy, clause.Limit])
        {
            if (arguments is not null)
            {
                foreach (Argument argument in arguments.Items)
                {
                    LevelNames(argument, names);
                }
            }
        }

        return names;
    }

    private static void LevelNames(Argument argument, HashSet<string> names)
    {
        if (argument.Value is not null)
        {
            LevelNames(argument.Value, names);
        }

        if (argument.Aggregate is not null)
        {
            LevelNames(argument.Aggregate.Argument, names);
        }
    }

    private static void LevelNames(Body body, HashSet<string> names)
    {
        foreach (Goal goal in body.Goals)
        {
            LevelNames(goal, names);
        }
    }

    private static void LevelNames(Goal goal, HashSet<string> names)
    {
        switch (goal)
        {
            case AtomGoal atom:
                foreach (Argument a in atom.Arguments.Items)
                {
                    LevelNames(a, names);
                }

                break;
            case ConstraintGoal constraint:
                foreach (Argument a in constraint.Arguments.Items)
                {
                    LevelNames(a, names);
                }

                break;
            case UnifyGoal unify:
                LevelNames(unify.Left, names);
                LevelNames(unify.Right, names);
                break;
            case InGoal inclusion:
                LevelNames(inclusion.Element, names);
                LevelNames(inclusion.List, names);
                break;
            case AndGoal and:
                LevelNames(and.Body, names);
                break;
            case OrGoal or:
                foreach (Goal d in or.Disjuncts)
                {
                    LevelNames(d, names);
                }

                break;
        }
    }

    private static void LevelNames(Term term, HashSet<string> names)
    {
        switch (term)
        {
            case VariableTerm variable:
                names.Add(variable.Name.ToString());
                break;
            case ListTerm list:
                foreach (Term e in list.Elements)
                {
                    LevelNames(e, names);
                }

                break;
            case CallTerm call:
                foreach (Argument a in call.Arguments.Items)
                {
                    LevelNames(a, names);
                }

                break;
            case RecordTerm record:
                foreach (Argument a in record.Fields.Items)
                {
                    LevelNames(a, names);
                }

                break;
            case SubscriptTerm subscript:
                LevelNames(subscript.Record, names);
                break;
            case IfTerm @if:
                foreach (IfBranch branch in @if.Branches)
                {
                    LevelNames(branch.Condition, names);
                    LevelNames(branch.Consequence, names);
                }

                LevelNames(@if.Otherwise, names);
                break;
        }
    }

    private static HashSet<string> CombineNames(Term argument, Body? body)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        LevelNames(argument, names);
        if (body is not null)
        {
            LevelNames(body, names);
        }

        return names;
    }

    private sealed class Scope(Scope? outer)
    {
        public Scope? Outer { get; } = outer;

        public Dictionary<string, DVar> Variables { get; } = new(StringComparer.Ordinal);

        public DVar? Find(string name)
        {
            for (Scope? s = this; s is not null; s = s.Outer)
            {
                if (s.Variables.TryGetValue(name, out DVar? v))
                {
                    return v;
                }
            }

            return null;
        }
    }

    private sealed class Converter(RuleTyping? typing, QueryContext context)
    {
        public Scope NewScope(Scope? outer, HashSet<string> names)
        {
            var scope = new Scope(outer);
            foreach (string name in names)
            {
                if (outer?.Find(name) is null)
                {
                    scope.Variables[name] = new DVar(name, !name.StartsWith("x_", StringComparison.Ordinal));
                }
            }

            return scope;
        }

        private NodeToken? Token(object source, NodeRole role) => NodeToken.Of(typing, ShapeNode(source, role));

        private int ShapeNode(object source, NodeRole role) => typing?.Shape.NodeOf(source, role) ?? -1;

        private DNode Node(DKind kind, object source, NodeRole role, SourceSpan? heritage, bool hasHeritage = true) =>
            new DNode
            {
                Kind = kind,
                Heritage = hasHeritage ? DHeritage.Of(heritage) : DHeritage.Absent,
                Token = Token(source, role),
                Typing = typing,
                ShapeNode = ShapeNode(source, role),
            };

        public ImmutableArray<KeyValuePair<FieldKey, DTerm>> Arguments(Arguments arguments, Scope scope) =>
            [.. arguments.Items.Select(a => new KeyValuePair<FieldKey, DTerm>(a.Key, Term(a.Value!, scope)))];

        public DNode AggregateCall(string function, Term argument, SourceSpan text, object source, Scope scope) =>
            Node(DKind.Call, source, NodeRole.AggregateCall, text) with
            {
                Name = function,
                Arguments = [DNode.Arg(FieldKey.Of(0), Term(argument, scope))],
            };

        public DTerm Term(Term term, Scope scope)
        {
            switch (term)
            {
                case VariableTerm variable:
                {
                    DVar v = scope.Find(variable.Name.ToString()) ?? throw new InvalidOperationException($"Variable {variable.Name} has no scope.");
                    int node = ShapeNode(term, NodeRole.Term);
                    return new DVarRef(v, DHeritage.Of(term.Heritage), Token(term, NodeRole.Term)) { Typing = typing, ShapeNode = node };
                }

                case NumberTerm number:
                    return Node(DKind.Number, term, NodeRole.Term, term.Heritage, term.Heritage is not null) with { Name = number.Text };
                case StringTerm text:
                    return Node(DKind.String, term, NodeRole.Term, term.Heritage, term.Heritage is not null) with { Name = text.Value };
                case BoolTerm boolean:
                    return Node(DKind.Bool, term, NodeRole.Term, term.Heritage, term.Heritage is not null) with { BoolValue = boolean.Value };
                case NullTerm:
                    return Node(DKind.Null, term, NodeRole.Term, term.Heritage, term.Heritage is not null);
                case PredicateTerm predicate:
                    return Node(DKind.PredicateLiteral, term, NodeRole.Term, term.Heritage, term.Heritage is not null) with { Name = predicate.Predicate };
                case ListTerm list:
                    return Node(DKind.List, term, NodeRole.Term, term.Heritage, term.Heritage is not null) with
                    {
                        Elements = [.. list.Elements.Select(e => Term(e, scope))],
                    };
                case CallTerm call:
                    return Node(DKind.Call, term, NodeRole.Term, term.Heritage, term.Heritage is not null) with
                    {
                        Name = call.Function,
                        Arguments = Arguments(call.Arguments, scope),
                    };
                case RecordTerm record:
                    return Node(DKind.Record, term, NodeRole.Term, term.Heritage, term.Heritage is not null) with
                    {
                        Arguments = Arguments(record.Fields, scope),
                    };
                case SubscriptTerm subscript:
                    return Node(DKind.Subscript, term, NodeRole.Term, term.Heritage, term.Heritage is not null) with
                    {
                        Field = FieldKey.Of(subscript.Field),
                        Child = Term(subscript.Record, scope),
                    };
                case IfTerm @if:
                    return Node(DKind.If, term, NodeRole.Term, term.Heritage, term.Heritage is not null) with
                    {
                        Branches = [.. @if.Branches.Select(b => new KeyValuePair<DTerm, DTerm>(Term(b.Condition, scope), Term(b.Consequence, scope)))],
                        Child = Term(@if.Otherwise, scope),
                    };
                case AggregateTerm aggregate:
                {
                    Scope inner = NewScope(scope, CombineNames(aggregate.Argument, aggregate.Body));
                    return Node(DKind.Combine, term, NodeRole.Term, term.Heritage, term.Heritage is not null) with
                    {
                        Combine = new DCombine
                        {
                            Kind = CombineKind.Aggregate,
                            Aggregation = AggregateCall(aggregate.Function, aggregate.Argument, aggregate.FullText, aggregate, inner),
                            Body = aggregate.Body is null ? [] : [.. aggregate.Body.Goals.Select(g => Goal(g, inner))],
                            FullText = aggregate.FullText,
                            Context = context,
                        },
                    };
                }

                case NotTerm not:
                    return Node(DKind.Call, term, NodeRole.Term, term.Heritage, term.Heritage is not null) with
                    {
                        Name = "IsNull",
                        Arguments = [DNode.Arg(FieldKey.Of(0), Negation(not.Body, not.Text, not, scope))],
                    };
                default:
                    throw new InvalidOperationException($"Unexpected term {term.GetType().Name}.");
            }
        }

        // IsNull(combine Min= 1 :- body): the combine and the 1 without text.
        private DNode Negation(Body body, SourceSpan text, object source, Scope scope)
        {
            Scope inner = NewScope(scope, CombineNames(new NullTerm(null), body));
            DNode one = Node(DKind.Number, source, NodeRole.NegationOne, null, hasHeritage: false) with { Name = "1" };
            return Node(DKind.Combine, source, NodeRole.NegationCombine, null, hasHeritage: false) with
            {
                Combine = new DCombine
                {
                    Kind = CombineKind.Negation,
                    Aggregation = Node(DKind.Call, source, NodeRole.NegationMin, text) with
                    {
                        Name = "Min",
                        Arguments = [DNode.Arg(FieldKey.Of(0), one)],
                    },
                    Body = [.. body.Goals.Select(g => Goal(g, inner))],
                    FullText = text,
                    Context = context,
                },
            };
        }

        public DGoal Goal(Goal goal, Scope scope) =>
            goal switch
            {
                AtomGoal atom => new DAtom(atom.Predicate, Arguments(atom.Arguments, scope), [.. atom.Arguments.Items.Select(static a => a.Except)]),
                ConstraintGoal constraint => new DAtom(constraint.Operator, Arguments(constraint.Arguments, scope), [.. constraint.Arguments.Items.Select(static a => a.Except)]),
                NotGoal not => new DAtom("IsNull", [DNode.Arg(FieldKey.Of(0), Negation(not.Body, not.Text, not, scope))], [[]]),
                UnifyGoal unify => new DUnify(Term(unify.Left, scope), Term(unify.Right, scope)),
                InGoal inclusion => new DInclusion(Term(inclusion.Element, scope), Term(inclusion.List, scope)),
                AndGoal and => new DAnd([.. and.Body.Goals.Select(g => Goal(g, scope))]),
                OrGoal or => new DOr([.. or.Disjuncts.Select(g => Goal(g, scope))]),
                _ => throw new InvalidOperationException($"Unexpected goal {goal.GetType().Name}."),
            };
    }

    /// <summary>A combine's rule as <c>SingleRuleSql(..., is_combine=True)</c> sees it: <c>Combine(logica_value? Agg=
    /// MagicalEntangle(e, v))</c>, its body with <c>v in [0]</c> appended (<c>DecorateCombineRule</c>), as a fresh
    /// copy.</summary>
    public static DRule Decorate(DCombine combine)
    {
        var v = new DVar("x", false);
        DNode aggregation = (DNode)Terms.Copy(combine.Aggregation);
        if (aggregation.Arguments.IsEmpty)
        {
            throw new LogicaCompileException($"Aggregation {aggregation.Name} has no argument.", combine.FullText);
        }

        DTerm entangled = DNode.Call("MagicalEntangle", DNode.Arg(FieldKey.Of(0), aggregation.Arguments[0].Value), DNode.Arg(FieldKey.Of(1), DVarRef.Plain(v)));
        aggregation = aggregation.With(arguments: aggregation.Arguments.SetItem(0, DNode.Arg(aggregation.Arguments[0].Key, entangled)));
        List<DGoal> body = [.. combine.Body.Select(CopyGoal)];
        body.Add(new DInclusion(DVarRef.Plain(v), new DNode { Kind = DKind.List, Elements = [new DNode { Kind = DKind.Number, Name = "0" }] }));
        return new DRule
        {
            Predicate = "Combine",
            FullText = combine.FullText,
            Distinct = true,
            Head = [new DHeadField(FieldKey.LogicaValue, aggregation, true)],
            Body = body,
        };
    }

    private static DGoal CopyGoal(DGoal goal) =>
        goal switch
        {
            DAtom atom => new DAtom(atom.Predicate, [.. atom.Arguments.Select(static a => DNode.Arg(a.Key, Terms.Copy(a.Value)))], atom.Excepts) { CallHeritage = atom.CallHeritage },
            DUnify unify => new DUnify(Terms.Copy(unify.Left), Terms.Copy(unify.Right)),
            DInclusion inclusion => new DInclusion(Terms.Copy(inclusion.Element), Terms.Copy(inclusion.List)),
            DAnd and => new DAnd([.. and.Goals.Select(CopyGoal)]),
            DOr or => new DOr([.. or.Goals.Select(CopyGoal)]),
            _ => goal,
        };

    /// <summary>
    /// <c>ExtractRuleStructure</c> after the copy: predicate values to variables and conjuncts, the head to the select
    /// list, a fresh variable for each select variable, then the conjuncts.
    /// </summary>
    /// <param name="rule">A fresh rule; changed.</param>
    /// <param name="outer">For a combine: the structure of the rule it is printed from.</param>
    /// <param name="isFunction">Whether a call is a function rather than a predicate value.</param>
    /// <param name="resolve">What a table's predicate reads, in the rule's phase.</param>
    public static Structure Extract(DRule rule, Structure? outer, Func<string, bool> isFunction, Func<string, DTable> resolve)
    {
        InlinePredicateValues(rule, isFunction);
        var s = new Structure { Predicate = rule.Predicate, FullText = rule.FullText, Outer = outer };
        foreach (DHeadField field in rule.Head)
        {
            s.Select.Add(new KeyValuePair<FieldKey, DTerm>(field.Key, field.Value));
            if (field.Aggregated)
            {
                s.Aggregated.Add(field.Key);
            }
        }

        if (s.Select.Count == 0)
        {
            s.Select.Add(new KeyValuePair<FieldKey, DTerm>(FieldKey.Of("atom"), new DNode { Kind = DKind.String, Name = "yes" }));
        }

        foreach (var (_, term) in s.Select)
        {
            if (term is DVarRef)
            {
                s.Unifications.Add(new DUnification(term, DVarRef.Plain(new DVar("x", false))));
            }
        }

        if (rule.Body is not null)
        {
            Conjuncts(rule.Body, s, resolve);
        }

        s.Distinct = rule.Distinct;
        if (s.Aggregated.Count > 0 && !s.Distinct)
        {
            throw new LogicaCompileException("Aggregating predicate must be distinct denoted.", s.FullText);
        }

        return s;
    }

    private static readonly HashSet<string> ConstraintNames = new(StringComparer.Ordinal)
    {
        "<=", "<", ">", ">=", "!=", "&&", "||", "!", "IsNull", "Like", "Constraint", "is", "is not", "~",
    };

    private static void Conjuncts(IEnumerable<DGoal> goals, Structure s, Func<string, DTable> resolve)
    {
        foreach (DGoal goal in goals)
        {
            switch (goal)
            {
                case DAtom atom when ConstraintNames.Contains(atom.Predicate):
                    s.Constraints.Add(DNode.Call(atom.Predicate, [.. atom.Arguments]));
                    break;
                case DAtom atom:
                {
                    DTable table = resolve(atom.Predicate);
                    if (table.Function is not null && atom.CallHeritage is not null)
                    {
                        // The value of a predicate, F(x) for F(x, logica_value: v), is a table's: a table function is
                        // an atom as written (U2).
                        table = new DTable(atom.Predicate, new PredicateRelation(atom.Predicate));
                    }

                    s.Tables.Add(table);
                    for (int i = 0; i < atom.Arguments.Length; i++)
                    {
                        var (field, value) = atom.Arguments[i];

                        // A DuckDB table function (U2): positional arguments and named ones that are its parameters go
                        // into the call; the other named arguments are its result's columns.
                        if (table.Function is { } function && field != FieldKey.Rest
                            && (field.IsIndex || function.Parameters.Contains(field.Name, StringComparer.OrdinalIgnoreCase)))
                        {
                            table.Inputs.Add(new KeyValuePair<FieldKey, DTerm>(field, value));
                            continue;
                        }

                        // ..r after other fields is the row without them; the reference names the column with BigQuery's
                        // SELECT AS STRUCT ... EXCEPT, which DuckDB does not have (defect C3 of report 09, fixed).
                        var variable = new DVar("x", false);
                        s.Columns.Add(new DColumn(table, field, variable) { Except = atom.Excepts[i].IsDefault ? [] : atom.Excepts[i] });
                        DHeritage heritage = value switch
                        {
                            DNode n => new DHeritage(true, n.Heritage.Text, n.Heritage.Span),
                            DVarRef v => new DHeritage(true, v.Heritage.Text, v.Heritage.Span),
                            _ => new DHeritage(true, null, null),
                        };
                        s.Unifications.Add(new DUnification(new DVarRef(variable, heritage, null), value));
                    }

                    break;
                }

                case DUnify unify:
                    if (unify.Left is DVarRef || unify.Right is DVarRef || unify.Left is DNode { Kind: DKind.Record } || unify.Right is DNode { Kind: DKind.Record })
                    {
                        s.Unifications.Add(new DUnification(unify.Left, unify.Right));
                    }
                    else if (!Terms.Same(unify.Left, unify.Right))
                    {
                        s.Constraints.Add(DNode.Call("==", DNode.Arg(FieldKey.Left, unify.Left), DNode.Arg(FieldKey.Right, unify.Right)));
                    }

                    break;
                case DInclusion inclusion when inclusion.List is DNode { Kind: DKind.Call, Name: "Container" }:
                    s.Constraints.Add(DNode.Call("In", DNode.Arg(FieldKey.Left, inclusion.Element), DNode.Arg(FieldKey.Right, inclusion.List)));
                    break;
                case DInclusion inclusion:
                {
                    var variable = new DVar("x", false);
                    s.Columns.Add(new DColumn(null, FieldKey.Of("unnest"), variable));
                    s.Unnestings.Add(new KeyValuePair<DVar, DTerm>(variable, inclusion.List));
                    s.Unifications.Add(new DUnification(
                        inclusion.Element,
                        DNode.Call("ValueOfUnnested", DNode.Arg(FieldKey.Of(0), new DVarRef(variable, DHeritage.Absent, null, DontExpand: true)))));
                    break;
                }

                case DOr:
                    throw new LogicaCompileException("Disjunction is disallowed inside of aggregation and negation, please refactor.", s.FullText);
                case DAnd and:
                    // A parenthesised conjunction inside a negation or aggregation: the reference asserts (defect C7 of
                    // report 09); conjunction is associative.
                    Conjuncts(and.Goals, s, resolve);
                    break;
            }
        }
    }

    // InlinePredicateValues: walks the rule with dictionary keys sorted (body before head), children first, not into
    // combines; every call of something that is not a function becomes a fresh variable and the conjunct
    // P(args..., logica_value: v), appended to the body in that order.
    private static void InlinePredicateValues(DRule rule, Func<string, bool> isFunction)
    {
        var extra = new List<DGoal>();
        DTerm Inline(DTerm term)
        {
            if (term is not DNode n || n.Kind == DKind.Combine)
            {
                return term;
            }

            DNode node = n;
            switch (n.Kind)
            {
                case DKind.Call:
                case DKind.Record:
                    node = n.With(arguments: [.. n.Arguments.Select(a => DNode.Arg(a.Key, Inline(a.Value)))]);
                    break;
                case DKind.List:
                    node = n.With(elements: [.. n.Elements.Select(Inline)]);
                    break;
                case DKind.Subscript:
                    node = n.With(child: Inline(n.Child!));
                    break;
                case DKind.If:
                {
                    var branches = n.Branches.Select(b => new KeyValuePair<DTerm, DTerm>(Inline(b.Key), Inline(b.Value))).ToImmutableArray();
                    node = n.With(branches: branches, child: Inline(n.Child!));
                    break;
                }
            }

            if (node.Kind == DKind.Call && !isFunction(node.Name))
            {
                var variable = new DVar("x", false);
                DTerm value = new DVarRef(variable, node.Heritage, null);
                var arguments = node.Arguments.Select(static a => DNode.Arg(a.Key, Terms.Copy(a.Value))).ToList();
                arguments.Add(DNode.Arg(FieldKey.LogicaValue, value));
                extra.Add(new DAtom(node.Name, [.. arguments], [.. arguments.Select(static _ => ImmutableArray<string>.Empty)]) { CallHeritage = node.Heritage.Span });
                return new DVarRef(variable, node.Heritage, node.Token) { Typing = node.Typing, ShapeNode = node.ShapeNode };
            }

            return node;
        }

        DGoal InlineGoal(DGoal goal) =>
            goal switch
            {
                DAtom atom => new DAtom(atom.Predicate, [.. atom.Arguments.Select(a => DNode.Arg(a.Key, Inline(a.Value)))], atom.Excepts) { CallHeritage = atom.CallHeritage },
                DUnify unify => InlineUnify(unify),
                DInclusion inclusion => InlineInclusion(inclusion),
                DAnd and => new DAnd([.. and.Goals.Select(InlineGoal)]),
                DOr or => new DOr([.. or.Goals.Select(InlineGoal)]),
                _ => goal,
            };

        DGoal InlineUnify(DUnify unify)
        {
            DTerm left = Inline(unify.Left);
            DTerm right = Inline(unify.Right);
            return new DUnify(left, right);
        }

        // An inclusion's keys sort as element, list.
        DGoal InlineInclusion(DInclusion inclusion)
        {
            DTerm element = Inline(inclusion.Element);
            DTerm list = Inline(inclusion.List);
            return new DInclusion(element, list);
        }

        if (rule.Body is not null)
        {
            rule.Body = [.. rule.Body.Select(InlineGoal)];
        }

        for (int i = 0; i < rule.Head.Count; i++)
        {
            rule.Head[i] = rule.Head[i] with { Value = Inline(rule.Head[i].Value) };
        }

        rule.Limit = [.. rule.Limit.Select(a => DNode.Arg(a.Key, Inline(a.Value)))];
        rule.OrderBy = [.. rule.OrderBy.Select(a => DNode.Arg(a.Key, Inline(a.Value)))];
        if (extra.Count > 0)
        {
            rule.Body = [.. rule.Body ?? [], .. extra];
        }
    }
}
