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
// Ported to C# for Logicanet from parser_py/parse.py (DefinedPredicatesRules, MadePredicatesRules,
// RenamePredicate, MultiBodyAggregation, DisjunctiveNormalForm, AnnotationsFromDenotations); changed from the
// original: the passes build new immutable trees instead of mutating dicts in place.

using System.Collections.Immutable;
using System.Text;

namespace Logicanet.Syntax.Internal;

/// <summary>The reference's <c>DisjunctiveNormalForm</c>: one rule per conjunction of the body's DNF.</summary>
internal static class DisjunctiveNormalForm
{
    public static List<Rule> Rewrite(List<Rule> rules)
    {
        var result = new List<Rule>(rules.Count);
        foreach (Rule rule in rules)
        {
            if (rule.Body is null || IsFlatConjunction(rule.Body))
            {
                // A conjunction of simple propositions is its own DNF: the reference rebuilds the same rule.
                result.Add(rule);
                continue;
            }

            if (rule.Body is not (ConjunctionProposition or DisjunctionProposition))
            {
                result.Add(rule with { Body = new ConjunctionProposition([rule.Body]) });
                continue;
            }

            foreach (List<Proposition> conjuncts in PropositionToDnf(rule.Body))
            {
                result.Add(rule with { Body = new ConjunctionProposition([.. conjuncts]) });
            }
        }

        return result;
    }

    private static bool IsFlatConjunction(Proposition body)
    {
        if (body is not ConjunctionProposition conjunction)
        {
            return false;
        }

        foreach (Proposition conjunct in conjunction.Conjuncts)
        {
            if (conjunct is ConjunctionProposition or DisjunctionProposition)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Only conjunctions and disjunctions are flattened; propositions inside combines stay as they are.</summary>
    public static List<List<Proposition>> PropositionToDnf(Proposition proposition)
    {
        switch (proposition)
        {
            case ConjunctionProposition conjunction:
            {
                var dnfs = new List<List<List<Proposition>>>(conjunction.Conjuncts.Length);
                foreach (Proposition conjunct in conjunction.Conjuncts)
                {
                    dnfs.Add(PropositionToDnf(conjunct));
                }

                return ConjunctionOfDnfs(dnfs, 0);
            }

            case DisjunctionProposition disjunction:
            {
                var result = new List<List<Proposition>>();
                foreach (Proposition disjunct in disjunction.Disjuncts)
                {
                    result.AddRange(PropositionToDnf(disjunct));
                }

                return result;
            }

            default:
                return [[proposition]];
        }
    }

    // The product of DNFs, first DNF outermost: (a | b), (c | d) -> ac, ad, bc, bd.
    private static List<List<Proposition>> ConjunctionOfDnfs(List<List<List<Proposition>>> dnfs, int first)
    {
        if (first == dnfs.Count - 1)
        {
            return dnfs[first];
        }

        List<List<Proposition>> rest = ConjunctionOfDnfs(dnfs, first + 1);
        var result = new List<List<Proposition>>(dnfs[first].Count * rest.Count);
        foreach (List<Proposition> a in dnfs[first])
        {
            foreach (List<Proposition> b in rest)
            {
                result.Add([.. a, .. b]);
            }
        }

        return result;
    }
}

/// <summary>
/// The reference's <c>MultiBodyAggregation</c>: a distinct predicate with several rules is computed by an auxiliary
/// predicate <c>P_MultBodyAggAux</c> holding the rules' bodies, and one aggregating rule for <c>P</c>, appended at
/// the end.
/// </summary>
internal static class MultiBodyAggregation
{
    public const string Suffix = "_MultBodyAggAux";

    public static List<Rule> Rewrite(List<Rule> rules)
    {
        // Predicates with several rules, the first of them distinct, in order of first appearance.
        var rulesPerPredicate = new Dictionary<string, (int Count, bool FirstIsDistinct)>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (Rule rule in rules)
        {
            string name = rule.Head.PredicateName;
            if (rulesPerPredicate.TryGetValue(name, out var entry))
            {
                rulesPerPredicate[name] = (entry.Count + 1, entry.FirstIsDistinct);
            }
            else
            {
                rulesPerPredicate[name] = (1, rule.IsDistinct);
                order.Add(name);
            }
        }

        var multiBody = new List<string>();
        foreach (string name in order)
        {
            var (count, firstIsDistinct) = rulesPerPredicate[name];
            if (count > 1 && firstIsDistinct)
            {
                multiBody.Add(name);
            }
        }

        if (multiBody.Count == 0)
        {
            return rules;
        }

        var multiBodySet = new HashSet<string>(multiBody, StringComparer.Ordinal);
        var aggregationPerPredicate = new Dictionary<string, ImmutableArray<FieldValue>>(StringComparer.Ordinal);
        var fullTextPerPredicate = new Dictionary<string, SourceSpan>(StringComparer.Ordinal);
        var newRules = new List<Rule>(rules.Count + multiBody.Count);
        foreach (Rule rule in rules)
        {
            string name = rule.Head.PredicateName;
            fullTextPerPredicate[name] = rule.FullText;
            if (!multiBodySet.Contains(name))
            {
                newRules.Add(rule);
                continue;
            }

            var (aggregation, newRule) = SplitAggregation(rule);
            if (aggregationPerPredicate.TryGetValue(name, out ImmutableArray<FieldValue> expected))
            {
                if (!SameSignature(expected, aggregation))
                {
                    throw new LogicaParseException(
                        $"Signature differs for bodies of >>{name}<<. Signatures observed: >>({Signature(expected)}, {Signature(aggregation)})<<",
                        new SourceSpan(rule.FullText.ToString()));
                }
            }
            else
            {
                aggregationPerPredicate[name] = aggregation;
            }

            newRules.Add(newRule);
        }

        foreach (string name in multiBody)
        {
            ImmutableArray<FieldValue> aggregation = aggregationPerPredicate[name];
            var passFieldValues = ImmutableArray.CreateBuilder<FieldValue>(aggregation.Length);
            foreach (FieldValue fieldValue in aggregation)
            {
                passFieldValues.Add(FieldValue.Of(fieldValue.Field, new VariableExpression(fieldValue.Field, null)));
            }

            var body = new ConjunctionProposition(
                [new PredicateProposition(new Call(name + Suffix, new Record(passFieldValues.MoveToImmutable())))]);
            newRules.Add(new Rule(new Call(name, new Record(aggregation)), body, fullTextPerPredicate[name], RuleDenotations.Distinct));
        }

        return newRules;
    }

    /// <summary>Replaces the aggregations of the head with their arguments.</summary>
    /// <returns>The aggregating head's fields, and the rule renamed to the auxiliary predicate.</returns>
    private static (ImmutableArray<FieldValue> Aggregation, Rule Rule) SplitAggregation(Rule rule)
    {
        if (!rule.IsDistinct)
        {
            throw new LogicaParseException(
                $"Inconsistency in >>distinct<< denoting for predicate >>{rule.Head.PredicateName}<<.", rule.FullText);
        }

        ImmutableArray<FieldValue> fieldValues = rule.Head.Record.FieldValues;
        var transformation = ImmutableArray.CreateBuilder<FieldValue>(fieldValues.Length);
        var aggregation = ImmutableArray.CreateBuilder<FieldValue>(fieldValues.Length);
        foreach (FieldValue fieldValue in fieldValues)
        {
            if (fieldValue.Aggregation is { } a)
            {
                Aggregation passed = Aggregation.Create(a.Operator, new VariableExpression(fieldValue.Field, null), a.Heritage);
                aggregation.Add(FieldValue.Of(fieldValue.Field, passed));
                transformation.Add(FieldValue.Of(fieldValue.Field, a.Argument));
            }
            else
            {
                aggregation.Add(FieldValue.Of(fieldValue.Field, new VariableExpression(fieldValue.Field, null)));
                transformation.Add(fieldValue);
            }
        }

        var head = new Call(rule.Head.PredicateName + Suffix, new Record(transformation.MoveToImmutable()));
        return (aggregation.MoveToImmutable(), rule with { Head = head, Denotations = rule.Denotations & ~RuleDenotations.Distinct });
    }

    // The reference compares the field-value dicts without the aggregations' heritage: same fields, same kinds,
    // same operators (the arguments are variables named by the field).
    private static bool SameSignature(ImmutableArray<FieldValue> a, ImmutableArray<FieldValue> b)
    {
        if (a.Length != b.Length)
        {
            return false;
        }

        for (int i = 0; i < a.Length; i++)
        {
            if (a[i].Field != b[i].Field
                || (a[i].Aggregation is null) != (b[i].Aggregation is null)
                || !string.Equals(a[i].Aggregation?.Operator, b[i].Aggregation?.Operator, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    // The reference embeds Python's repr of the dicts here; this is a readable equivalent.
    private static string Signature(ImmutableArray<FieldValue> fieldValues)
    {
        var builder = new StringBuilder("[");
        for (int i = 0; i < fieldValues.Length; i++)
        {
            if (i > 0)
            {
                builder.Append(", ");
            }

            builder.Append(fieldValues[i].Field.ToString());
            if (fieldValues[i].Aggregation is { } a)
            {
                builder.Append("? ").Append(a.Operator).Append('=');
            }
        }

        return builder.Append(']').ToString();
    }
}

/// <summary>The reference's <c>AnnotationsFromDenotations</c>: <c>order_by(...)</c> and <c>limit(...)</c> as rules.</summary>
internal static class Denotations
{
    /// <summary>
    /// Shifts the denotation arguments by one, on the rule too, and returns the <c>@OrderBy(P, ...)</c> and
    /// <c>@Limit(P, ...)</c> rules that go before it.
    /// </summary>
    public static (List<Rule> Annotations, Rule Rule) Annotations(Rule rule)
    {
        var annotations = new List<Rule>(2);
        if (rule.OrderBy is { } orderBy)
        {
            orderBy = Shift(orderBy, rule);
            rule = rule with { OrderBy = orderBy };
            annotations.Add(Annotation(rule, "@OrderBy", orderBy));
        }

        if (rule.Limit is { } limit)
        {
            limit = Shift(limit, rule);
            rule = rule with { Limit = limit };
            annotations.Add(Annotation(rule, "@Limit", limit));
        }

        return (annotations, rule);
    }

    private static Rule Annotation(Rule rule, string annotation, Record arguments)
    {
        var predicate = new LiteralExpression(new PredicateLiteral(rule.Head.PredicateName), null);
        var head = new Call(annotation, new Record([FieldValue.Of(FieldKey.Of(0), predicate), .. arguments.FieldValues]));
        return new Rule(head, null, rule.FullText);
    }

    private static Record Shift(Record record, Rule rule)
    {
        var shifted = ImmutableArray.CreateBuilder<FieldValue>(record.FieldValues.Length);
        foreach (FieldValue fieldValue in record.FieldValues)
        {
            if (!fieldValue.Field.IsIndex)
            {
                // Python: fv['field'] += 1 on a string.
                throw LogicaParseException.Crash(
                    "TypeError", $"can only concatenate str (not \"int\") to str: denotation argument >>{fieldValue.Field}<<", rule.FullText);
            }

            shifted.Add(fieldValue with { Field = FieldKey.Of(fieldValue.Field.Index + 1) });
        }

        return new Record(shifted.MoveToImmutable());
    }
}

/// <summary>Predicates defined (rule heads) and made (<c>@Make</c> first argument) by a list of rules.</summary>
internal static class Definitions
{
    /// <summary>Head predicate names in order of first appearance.</summary>
    public static List<string> Defined(IEnumerable<Rule> rules)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<string>();
        foreach (Rule rule in rules)
        {
            if (seen.Add(rule.Head.PredicateName))
            {
                result.Add(rule.Head.PredicateName);
            }
        }

        return result;
    }

    /// <summary>Predicates made by <c>@Make</c> rules, in order of first appearance.</summary>
    public static List<string> Made(IEnumerable<Rule> rules)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<string>();
        foreach (Rule rule in rules)
        {
            if (!string.Equals(rule.Head.PredicateName, "@Make", StringComparison.Ordinal))
            {
                continue;
            }

            ImmutableArray<FieldValue> fieldValues = rule.Head.Record.FieldValues;
            if (fieldValues.IsEmpty || fieldValues[0].Expression is not LiteralExpression { Literal: PredicateLiteral made })
            {
                throw LogicaParseException.Crash(
                    "KeyError", "The first argument of @Make is not a predicate literal.", rule.FullText);
            }

            if (seen.Add(made.PredicateName))
            {
                result.Add(made.PredicateName);
            }
        }

        return result;
    }
}

/// <summary>
/// The reference's <c>RenamePredicate</c>: renames every predicate name, and every field, equal to
/// <c>oldName</c> (fields double as functor arguments), and counts the renames.
/// </summary>
internal sealed class PredicateRenamer(string oldName, string newName)
{
    public int Count { get; private set; }

    public List<Rule> Rename(List<Rule> rules)
    {
        var result = new List<Rule>(rules.Count);
        foreach (Rule rule in rules)
        {
            result.Add(Rename(rule));
        }

        return result;
    }

    private Rule Rename(Rule rule)
    {
        Call head = Rename(rule.Head);
        Proposition? body = rule.Body is null ? null : Rename(rule.Body);
        Record? orderBy = rule.OrderBy is null ? null : Rename(rule.OrderBy);
        Record? limit = rule.Limit is null ? null : Rename(rule.Limit);
        if (ReferenceEquals(head, rule.Head) && ReferenceEquals(body, rule.Body)
            && ReferenceEquals(orderBy, rule.OrderBy) && ReferenceEquals(limit, rule.Limit))
        {
            return rule;
        }

        return rule with { Head = head, Body = body, OrderBy = orderBy, Limit = limit };
    }

    private string Rename(string name)
    {
        if (string.Equals(name, oldName, StringComparison.Ordinal))
        {
            Count++;
            return newName;
        }

        return name;
    }

    private Call Rename(Call call)
    {
        string name = Rename(call.PredicateName);
        Record record = Rename(call.Record);
        return ReferenceEquals(name, call.PredicateName) && ReferenceEquals(record, call.Record) ? call : new Call(name, record);
    }

    private Record Rename(Record record)
    {
        ImmutableArray<FieldValue>.Builder? builder = null;
        ImmutableArray<FieldValue> fieldValues = record.FieldValues;
        for (int i = 0; i < fieldValues.Length; i++)
        {
            FieldValue renamed = Rename(fieldValues[i]);
            if (builder is null && !ReferenceEquals(renamed, fieldValues[i]))
            {
                builder = ImmutableArray.CreateBuilder<FieldValue>(fieldValues.Length);
                builder.AddRange(fieldValues, i);
            }

            builder?.Add(renamed);
        }

        return builder is null ? record : new Record(builder.MoveToImmutable());
    }

    private FieldValue Rename(FieldValue fieldValue)
    {
        FieldKey field = fieldValue.Field;
        if (field.IsName(oldName))
        {
            Count++;
            field = FieldKey.Of(newName);
        }

        Expression? expression = fieldValue.Expression is null ? null : Rename(fieldValue.Expression);
        Aggregation? aggregation = fieldValue.Aggregation is null ? null : Rename(fieldValue.Aggregation);
        if (field == fieldValue.Field && ReferenceEquals(expression, fieldValue.Expression)
            && ReferenceEquals(aggregation, fieldValue.Aggregation))
        {
            return fieldValue;
        }

        return fieldValue with { Field = field, Expression = expression, Aggregation = aggregation };
    }

    private Aggregation Rename(Aggregation aggregation)
    {
        var expression = (CallExpression)Rename(aggregation.Expression);
        return ReferenceEquals(expression, aggregation.Expression) ? aggregation : aggregation with { Expression = expression };
    }

    private Proposition Rename(Proposition proposition)
    {
        switch (proposition)
        {
            case PredicateProposition p:
            {
                Call call = Rename(p.Call);
                return ReferenceEquals(call, p.Call) ? p : new PredicateProposition(call);
            }

            case UnificationProposition u:
            {
                Expression left = Rename(u.Left);
                Expression right = Rename(u.Right);
                return ReferenceEquals(left, u.Left) && ReferenceEquals(right, u.Right) ? u : new UnificationProposition(left, right);
            }

            case InclusionProposition i:
            {
                Expression element = Rename(i.Element);
                Expression list = Rename(i.List);
                return ReferenceEquals(element, i.Element) && ReferenceEquals(list, i.List) ? i : new InclusionProposition(element, list);
            }

            case ConjunctionProposition c:
            {
                ImmutableArray<Proposition> conjuncts = Rename(c.Conjuncts);
                return conjuncts == c.Conjuncts ? c : new ConjunctionProposition(conjuncts);
            }

            case DisjunctionProposition d:
            {
                ImmutableArray<Proposition> disjuncts = Rename(d.Disjuncts);
                return disjuncts == d.Disjuncts ? d : new DisjunctionProposition(disjuncts);
            }

            default:
                throw new InvalidOperationException($"Unexpected proposition {proposition.GetType().Name}.");
        }
    }

    private ImmutableArray<Proposition> Rename(ImmutableArray<Proposition> propositions)
    {
        ImmutableArray<Proposition>.Builder? builder = null;
        for (int i = 0; i < propositions.Length; i++)
        {
            Proposition renamed = Rename(propositions[i]);
            if (builder is null && !ReferenceEquals(renamed, propositions[i]))
            {
                builder = ImmutableArray.CreateBuilder<Proposition>(propositions.Length);
                builder.AddRange(propositions, i);
            }

            builder?.Add(renamed);
        }

        return builder is null ? propositions : builder.MoveToImmutable();
    }

    private Expression Rename(Expression expression)
    {
        switch (expression)
        {
            case LiteralExpression { Literal: PredicateLiteral predicate } literal:
            {
                string name = Rename(predicate.PredicateName);
                return ReferenceEquals(name, predicate.PredicateName) ? literal : literal with { Literal = new PredicateLiteral(name) };
            }

            case LiteralExpression { Literal: ListLiteral list } literal:
            {
                ImmutableArray<Expression>.Builder? builder = null;
                for (int i = 0; i < list.Elements.Length; i++)
                {
                    Expression renamed = Rename(list.Elements[i]);
                    if (builder is null && !ReferenceEquals(renamed, list.Elements[i]))
                    {
                        builder = ImmutableArray.CreateBuilder<Expression>(list.Elements.Length);
                        builder.AddRange(list.Elements, i);
                    }

                    builder?.Add(renamed);
                }

                return builder is null ? literal : literal with { Literal = new ListLiteral(builder.MoveToImmutable()) };
            }

            case LiteralExpression or VariableExpression:
                return expression;
            case CallExpression c:
            {
                Call call = Rename(c.Call);
                return ReferenceEquals(call, c.Call) ? c : c with { Call = call };
            }

            case RecordExpression r:
            {
                Record record = Rename(r.Record);
                return ReferenceEquals(record, r.Record) ? r : r with { Record = record };
            }

            case SubscriptExpression s:
            {
                Expression record = Rename(s.Record);
                return ReferenceEquals(record, s.Record) ? s : s with { Record = record };
            }

            case CombineExpression c:
            {
                Rule rule = Rename(c.Rule);
                return ReferenceEquals(rule, c.Rule) ? c : c with { Rule = rule };
            }

            case ImplicationExpression i:
            {
                ImmutableArray<IfThen>.Builder? builder = null;
                for (int k = 0; k < i.IfThens.Length; k++)
                {
                    IfThen ifThen = i.IfThens[k];
                    Expression condition = Rename(ifThen.Condition);
                    Expression consequence = Rename(ifThen.Consequence);
                    IfThen renamed = ReferenceEquals(condition, ifThen.Condition) && ReferenceEquals(consequence, ifThen.Consequence)
                        ? ifThen
                        : new IfThen(condition, consequence);
                    if (builder is null && !ReferenceEquals(renamed, ifThen))
                    {
                        builder = ImmutableArray.CreateBuilder<IfThen>(i.IfThens.Length);
                        builder.AddRange(i.IfThens, k);
                    }

                    builder?.Add(renamed);
                }

                Expression otherwise = Rename(i.Otherwise);
                if (builder is null && ReferenceEquals(otherwise, i.Otherwise))
                {
                    return i;
                }

                return i with { IfThens = builder?.MoveToImmutable() ?? i.IfThens, Otherwise = otherwise };
            }

            default:
                throw new InvalidOperationException($"Unexpected expression {expression.GetType().Name}.");
        }
    }
}
