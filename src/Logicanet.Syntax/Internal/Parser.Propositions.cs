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
// Ported to C# for Logicanet from parser_py/parse.py (ParseUnification .. NegationTree); changed from the
// original.

using System.Collections.Immutable;

namespace Logicanet.Syntax.Internal;

internal sealed partial class Parser
{
    private (Expression Left, Expression Right)? ParseUnification(SourceSpan s)
    {
        if (!SplitInExactlyTwo(s, "==", out SourceSpan leftText, out SourceSpan rightText))
        {
            return null;
        }

        Expression left = ParseExpression(leftText);
        Expression right = ParseExpression(rightText);
        return (left, right);
    }

    public Proposition ParseProposition(SourceSpan s)
    {
        System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();
        if (ParseDisjunction(s) is { } disjunction)
        {
            return disjunction;
        }

        // The reference splits on ',' here and again in ParseConjunction; the result is the same.
        if (splitter.SplitCount(s, ",", out _) > 0)
        {
            return ParseConjuncts(Split(s, ","));
        }

        if (FunMode && ParsePropositionalEquivalence(s) is { } equivalence)
        {
            return new ConjunctionProposition([equivalence]);
        }

        if (ParsePropositionalImplication(s) is { } implication)
        {
            return implication;
        }

        if (ParseImplication(s) is not null)
        {
            throw new LogicaParseException(
                "If-then-else clause is only supported as an expression, not as a proposition.", s);
        }

        if (ParseCall(s, isAggregationAllowed: false) is { } call)
        {
            return new PredicateProposition(call);
        }

        // At proposition level && binds looser than ||: the reverse of the expression order.
        if (ParseInfix(s, PropositionOperators) is { } logical)
        {
            return new PredicateProposition(logical);
        }

        if (ParseUnification(s) is { } unification)
        {
            return new UnificationProposition(unification.Left, unification.Right);
        }

        if (ParseInclusion(s) is { } inclusion)
        {
            return inclusion;
        }

        // x f= (...) parses to x == (combine f= ...).
        if (ParseConciseCombine(s) is { } conciseCombine)
        {
            return conciseCombine;
        }

        if (ParseInfix(s) is { } infix)
        {
            return new PredicateProposition(infix);
        }

        if (ParseNegation(s) is { } negation)
        {
            return negation;
        }

        throw new LogicaParseException("Could not parse proposition.", s);
    }

    private ConjunctionProposition? ParseConjunction(SourceSpan s, bool allowSingleton = false)
    {
        if (splitter.SplitCount(s, ",", out _) == 0)
        {
            return allowSingleton ? new ConjunctionProposition([ParseProposition(Strip(s))]) : null;
        }

        return ParseConjuncts(Split(s, ","));
    }

    private ConjunctionProposition ParseConjuncts(List<SourceSpan> conjuncts)
    {
        var result = ImmutableArray.CreateBuilder<Proposition>(conjuncts.Count);
        foreach (SourceSpan conjunct in conjuncts)
        {
            result.Add(ParseProposition(conjunct));
        }

        return new ConjunctionProposition(result.MoveToImmutable());
    }

    private DisjunctionProposition? ParseDisjunction(SourceSpan s)
    {
        if (splitter.SplitCount(s, "|", out _) == 0)
        {
            return null;
        }

        List<SourceSpan> disjuncts = Split(s, "|");
        var result = ImmutableArray.CreateBuilder<Proposition>(disjuncts.Count);
        foreach (SourceSpan disjunct in disjuncts)
        {
            result.Add(ParseProposition(disjunct));
        }

        return new DisjunctionProposition(result.MoveToImmutable());
    }

    /// <summary><c>A =&gt; B</c>, as <c>~(A, ~B)</c>.</summary>
    private PredicateProposition? ParsePropositionalImplication(SourceSpan s)
    {
        if (!SplitInExactlyTwo(s, "=>", out SourceSpan conditionText, out SourceSpan consequenceText))
        {
            return null;
        }

        Proposition condition = ParseProposition(conditionText);
        Proposition consequence = ParseProposition(consequenceText);
        return PropositionalImplication(s, consequenceText, condition, consequence);
    }

    internal static PredicateProposition PropositionalImplication(
        SourceSpan s, SourceSpan consequenceText, Proposition condition, Proposition consequence)
    {
        ImmutableArray<Proposition> conjuncts = condition is ConjunctionProposition conjunction
            ? conjunction.Conjuncts
            : [condition];
        ConjunctionProposition negatedConsequence = consequence as ConjunctionProposition ?? new ConjunctionProposition([consequence]);
        conjuncts = conjuncts.Add(NegationTree(consequenceText, negatedConsequence));
        return NegationTree(s, new ConjunctionProposition(conjuncts));
    }

    /// <summary><c>A &lt;=&gt; B</c> (fun mode only), as <c>(A =&gt; B), (B =&gt; A)</c>.</summary>
    private ConjunctionProposition? ParsePropositionalEquivalence(SourceSpan s)
    {
        if (!SplitInExactlyTwo(s, "<=>", out SourceSpan leftText, out SourceSpan rightText))
        {
            return null;
        }

        // The reference parses each side twice so that its in-place rewrites see distinct objects; the trees here
        // are immutable, so once is enough.
        Proposition left = ParseProposition(leftText);
        Proposition right = ParseProposition(rightText);
        return new ConjunctionProposition(
        [
            PropositionalImplication(s, rightText, left, right),
            PropositionalImplication(s, leftText, right, left),
        ]);
    }

    /// <summary><c>~P</c>, as <c>IsNull(combine Min= 1 :- P)</c>.</summary>
    private PredicateProposition? ParseNegation(SourceSpan s)
    {
        int count = splitter.SplitCount(s, "~", out int last);
        if (count == 0)
        {
            return null;
        }

        if (count != 1 || !Strip(s[..last]).IsEmpty)
        {
            throw new LogicaParseException("Negation \"~\" is a unary operator.", s);
        }

        SourceSpan negated = Strip(s[(last + 1)..]);
        return NegationTree(s, ParseConjunction(negated, allowSingleton: true)!);
    }

    internal static PredicateProposition NegationTree(SourceSpan s, Proposition negatedProposition)
    {
        var numberOne = new LiteralExpression(new NumberLiteral("1"), null);
        var combine = new Rule(
            new Call("Combine", new Record([FieldValue.Of(FieldKey.LogicaValue, Aggregation.Create("Min", numberOne, s))])),
            negatedProposition,
            s,
            RuleDenotations.Distinct);
        return new PredicateProposition(
            new Call("IsNull", new Record([FieldValue.Of(FieldKey.Of(0), new CombineExpression(combine, null))])));
    }
}
