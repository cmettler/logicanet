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
// Ported to C# for Logicanet from parser_py/parse.py (ParseHeadCall .. ParseRule); changed from the original.

using static Logicanet.Syntax.Internal.Splitting;

namespace Logicanet.Syntax.Internal;

internal sealed partial class Parser
{
    private const string FunctorSyntaxErrorMessage =
        "Incorrect syntax for functor call. Functor call to be made as\n  R := F(A: V, ...)\nor\n  @Make(R, F, {A: V, ...})\n"
        + "Where R, F, A's and V's are all predicate names.";

    private const string DenotationOrder = "Denotations go as [distrinct] [order_by(...)] [limit(...)].";

    /// <summary>The rule head without <c>distinct</c>: the call, and its value (<c>= e</c> or <c>Op= e</c>).</summary>
    /// <returns>The call, and whether it has an aggregating value (which makes the rule distinct).</returns>
    private (Call Call, bool IsDistinct) ParseHeadCall(SourceSpan s, bool distinctFromOutside)
    {
        int idx = -1;
        bool found = false;
        Span<char> buffer = stackalloc char[Traversal.InlineDepth];
        using (var traverse = new Traversal(s.Text, buffer))
        {
            bool sawOpen = false;
            while (traverse.MoveNext())
            {
                idx = traverse.Index;
                if (traverse.Status != TraversalStatus.Ok)
                {
                    throw new LogicaParseException("Parenthesis matches nothing.", s.Slice(idx, 1));
                }

                if (traverse.StateIs('('))
                {
                    sawOpen = true;
                }

                if (sawOpen && traverse.IsTopLevel)
                {
                    found = true;
                    break;
                }
            }
        }

        if (!found)
        {
            throw new LogicaParseException("Found no call in rule head.", s);
        }

        SourceSpan callText = s[..(idx + 1)];
        SourceSpan postCallText = s[(idx + 1)..];
        Call call = ParseCall(callText, isAggregationAllowed: true)
            ?? throw new LogicaParseException("Could not parse predicate call.", callText);
        List<SourceSpan> operatorExpression = Split(postCallText, "=");

        if (operatorExpression.Count == 1)
        {
            if (!operatorExpression[0].IsEmpty)
            {
                throw new LogicaParseException("Unexpected text in the head of a rule.", operatorExpression[0]);
            }

            CheckAggregationCoherence(call, callText, distinctFromOutside);
            return (call, false);
        }

        // We have a value!
        if (operatorExpression.Count > 2)
        {
            throw new LogicaParseException("Too many '=' in predicate value.", postCallText);
        }

        SourceSpan op = operatorExpression[0];
        SourceSpan expression = operatorExpression[1];
        if (op.IsEmpty)
        {
            call = call with
            {
                Record = new Record(call.Record.FieldValues.Add(FieldValue.Of(FieldKey.LogicaValue, ParseExpression(expression)))),
            };
            CheckAggregationCoherence(call, callText, distinctFromOutside);
            return (call, false);
        }

        Aggregation aggregation = Aggregation.Create(op.ToString(), ParseExpression(expression), postCallText);
        call = call with { Record = new Record(call.Record.FieldValues.Add(FieldValue.Of(FieldKey.LogicaValue, aggregation))) };
        return (call, true);
    }

    private static void CheckAggregationCoherence(Call call, SourceSpan callText, bool distinctFromOutside)
    {
        if (distinctFromOutside)
        {
            return;
        }

        foreach (FieldValue fieldValue in call.Record.FieldValues)
        {
            if (fieldValue.Aggregation is not null)
            {
                throw new LogicaParseException(
                    "Aggregation appears in a non-distinct predicate. Did you forget >>distinct<<?", callText);
            }
        }
    }

    /// <summary><c>P := F(A: B)</c>, as a rule with head <c>@Make(P, F, {A: B})</c>.</summary>
    public Rule? ParseFunctorRule(SourceSpan s)
    {
        List<SourceSpan> parts = Split(s, ":=");
        if (parts.Count != 2)
        {
            return null;
        }

        Expression newPredicate = ParseExpression(parts[0]);
        Expression definitionExpression = ParseExpression(parts[1]);
        if (definitionExpression is not CallExpression { Call: var definition })
        {
            throw new LogicaParseException(FunctorSyntaxErrorMessage, parts[1]);
        }

        if (newPredicate is not LiteralExpression { Literal: PredicateLiteral })
        {
            throw new LogicaParseException(FunctorSyntaxErrorMessage, parts[0]);
        }

        var applicant = new LiteralExpression(new PredicateLiteral(definition.PredicateName), null);
        var arguments = new RecordExpression(definition.Record, null);
        var head = new Call(
            "@Make",
            new Record(
            [
                FieldValue.Of(FieldKey.Of(0), newPredicate),
                FieldValue.Of(FieldKey.Of(1), applicant),
                FieldValue.Of(FieldKey.Of(2), arguments),
            ]));
        return new Rule(head, null, s);
    }

    /// <summary><c>F(x) --&gt; e</c>, as <c>@CompileAsUdf(F)</c> and <c>F(x) = e</c>.</summary>
    public (Rule Annotation, Rule Rule)? ParseFunctionRule(SourceSpan s)
    {
        List<SourceSpan> parts = SplitRaw(s, "-->");
        if (parts.Count != 2)
        {
            return null;
        }

        Call thisPredicateCall = ParseCall(parts[0], isAggregationAllowed: false)
            ?? throw new LogicaParseException("Left hand side of function definition must be a predicate call.", parts[0]);
        Rule annotation = ParseRule(new SourceSpan($"@CompileAsUdf({thisPredicateCall.PredicateName})"));
        Rule rule = ParseRule(new SourceSpan(parts[0].ToString() + " = " + parts[1].ToString()));
        return (annotation, rule);
    }

    private static (SourceSpan Head, bool Found) GrabDenotation(SourceSpan head, string denotation)
    {
        List<SourceSpan> parts = Split(head, denotation);
        if (parts.Count > 2)
        {
            throw new LogicaParseException(
                $"Too many >>{denotation}'s<<, or on it is on incorrect place.{DenotationOrder}", head);
        }

        if (parts.Count == 2 && !parts[1].IsEmpty)
        {
            throw new LogicaParseException($"Too many >>{denotation}'s<<, or on incorrect place.{DenotationOrder}", head);
        }

        return (parts[0], parts.Count == 2);
    }

    private (SourceSpan Head, Record? Arguments) GrabDenotationWithArguments(SourceSpan head, string denotation)
    {
        List<SourceSpan> parts = Split(head, denotation);
        if (parts.Count > 2)
        {
            throw new LogicaParseException(
                $"Too many >>{denotation}'s<<, or on it is on incorrect place.{DenotationOrder}", head);
        }

        if (parts.Count != 2)
        {
            return (head, null);
        }

        SourceSpan arguments = Strip(parts[1]);
        if (!arguments.IsEmpty && arguments[0] == '(')
        {
            throw new LogicaParseException(
                $"Can not parse denotations when extracting >>{denotation}<<. Denotations should go as "
                + "[distinct][order_by][limit].",
                head);
        }

        return (parts[0], ParseRecordInternals(arguments));
    }

    public Rule ParseRule(SourceSpan s)
    {
        List<SourceSpan> parts = Split(s, ":-");
        if (parts.Count > 2)
        {
            throw new LogicaParseException("Too many :- in a rule. Did you forget >>semicolon<<?", s);
        }

        SourceSpan head = parts[0];
        // Parsing search directing modalities.
        (head, bool couldBe) = GrabDenotation(head, "couldbe");
        (head, bool cantBe) = GrabDenotation(head, "cantbe");
        (head, bool shouldBe) = GrabDenotation(head, "shouldbe");
        (head, Record? limit) = GrabDenotationWithArguments(head, "limit");
        (head, Record? orderBy) = GrabDenotationWithArguments(head, "order_by");

        List<SourceSpan> headDistinct = Split(head, "distinct");
        Call call;
        bool distinct;
        if (headDistinct.Count == 1)
        {
            (call, distinct) = ParseHeadCall(head, distinctFromOutside: false);
        }
        else
        {
            if (!(headDistinct.Count == 2 && headDistinct[1].IsEmpty))
            {
                throw new LogicaParseException(
                    "Can not parse rule head. Something is wrong with how >>distinct<< is used.", head);
            }

            (call, _) = ParseHeadCall(headDistinct[0], distinctFromOutside: true);
            distinct = true;
        }

        RuleDenotations denotations = (distinct ? RuleDenotations.Distinct : RuleDenotations.None)
            | (couldBe ? RuleDenotations.CouldBe : RuleDenotations.None)
            | (cantBe ? RuleDenotations.CantBe : RuleDenotations.None)
            | (shouldBe ? RuleDenotations.ShouldBe : RuleDenotations.None);
        Proposition? body = parts.Count == 2 ? ParseProposition(parts[1]) : null;
        return new Rule(call, body, s, denotations, orderBy, limit);
    }
}
