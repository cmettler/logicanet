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

namespace Logicanet.Syntax.Internal;

internal sealed partial class Parser
{
    internal const string FunctorSyntaxErrorMessage =
        "Incorrect syntax for functor call. Functor call to be made as\n  R := F(A: V, ...)\nor\n  @Make(R, F, {A: V, ...})\n"
        + "Where R, F, A's and V's are all predicate names.";

    internal const string DenotationOrder = "Denotations go as [distrinct] [order_by(...)] [limit(...)].";

    /// <summary>The rule head without <c>distinct</c>: the call, and its value (<c>= e</c> or <c>Op= e</c>).</summary>
    /// <returns>The call, and whether it has an aggregating value (which makes the rule distinct).</returns>
    private (Call Call, bool IsDistinct) ParseHeadCall(SourceSpan s, bool distinctFromOutside)
    {
        int idx = splitter.HeadCallEnd(s);
        SourceSpan callText = s[..(idx + 1)];
        SourceSpan postCallText = s[(idx + 1)..];
        Call call = ParseCall(callText, isAggregationAllowed: true)
            ?? throw new LogicaParseException("Could not parse predicate call.", callText);
        int count = splitter.SplitCount(postCallText, "=", out int last);
        if (count == 0)
        {
            SourceSpan rest = Strip(postCallText);
            if (!rest.IsEmpty)
            {
                throw new LogicaParseException("Unexpected text in the head of a rule.", rest);
            }

            CheckAggregationCoherence(call, callText, distinctFromOutside);
            return (call, false);
        }

        // We have a value!
        if (count > 1)
        {
            throw new LogicaParseException("Too many '=' in predicate value.", postCallText);
        }

        (SourceSpan op, SourceSpan expression) = splitter.Halves(postCallText, last, "=");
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

    internal static void CheckAggregationCoherence(Call call, SourceSpan callText, bool distinctFromOutside)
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
        if (!SplitInExactlyTwo(s, ":=", out SourceSpan newPredicateText, out SourceSpan definitionText))
        {
            return null;
        }

        Expression newPredicate = ParseExpression(newPredicateText);
        Expression definitionExpression = ParseExpression(definitionText);
        if (definitionExpression is not CallExpression { Call: var definition })
        {
            throw new LogicaParseException(FunctorSyntaxErrorMessage, definitionText);
        }

        if (newPredicate is not LiteralExpression { Literal: PredicateLiteral })
        {
            throw new LogicaParseException(FunctorSyntaxErrorMessage, newPredicateText);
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
        if (splitter.SplitCount(s, "-->", out int last) != 1)
        {
            return null;
        }

        SourceSpan call = s[..last];
        SourceSpan value = s[(last + "-->".Length)..];
        Call thisPredicateCall = ParseCall(call, isAggregationAllowed: false)
            ?? throw new LogicaParseException("Left hand side of function definition must be a predicate call.", call);
        Rule annotation = ParseRule(new SourceSpan($"@CompileAsUdf({thisPredicateCall.PredicateName})"));
        Rule rule = ParseRule(new SourceSpan(call.ToString() + " = " + value.ToString()));
        return (annotation, rule);
    }

    private (SourceSpan Head, bool Found) GrabDenotation(SourceSpan head, string denotation)
    {
        int count = splitter.SplitCount(head, denotation, out int last);
        if (count > 1)
        {
            throw new LogicaParseException(
                $"Too many >>{denotation}'s<<, or on it is on incorrect place.{DenotationOrder}", head);
        }

        if (count == 0)
        {
            return (Strip(head), false);
        }

        (SourceSpan before, SourceSpan after) = splitter.Halves(head, last, denotation);
        if (!after.IsEmpty)
        {
            throw new LogicaParseException($"Too many >>{denotation}'s<<, or on incorrect place.{DenotationOrder}", head);
        }

        return (before, true);
    }

    private (SourceSpan Head, Record? Arguments) GrabDenotationWithArguments(SourceSpan head, string denotation)
    {
        int count = splitter.SplitCount(head, denotation, out int last);
        if (count > 1)
        {
            throw new LogicaParseException(
                $"Too many >>{denotation}'s<<, or on it is on incorrect place.{DenotationOrder}", head);
        }

        if (count == 0)
        {
            return (head, null);
        }

        (SourceSpan before, SourceSpan after) = splitter.Halves(head, last, denotation);
        SourceSpan arguments = Strip(after);
        if (!arguments.IsEmpty && arguments[0] == '(')
        {
            throw new LogicaParseException(
                $"Can not parse denotations when extracting >>{denotation}<<. Denotations should go as "
                + "[distinct][order_by][limit].",
                head);
        }

        return (before, ParseRecordInternals(arguments));
    }

    public Rule ParseRule(SourceSpan s)
    {
        int count = splitter.SplitCount(s, ":-", out int last);
        if (count > 1)
        {
            throw new LogicaParseException("Too many :- in a rule. Did you forget >>semicolon<<?", s);
        }

        SourceSpan head;
        SourceSpan bodyText = default;
        if (count == 0)
        {
            head = Strip(s);
        }
        else
        {
            (head, bodyText) = splitter.Halves(s, last, ":-");
        }

        // Parsing search directing modalities.
        (head, bool couldBe) = GrabDenotation(head, "couldbe");
        (head, bool cantBe) = GrabDenotation(head, "cantbe");
        (head, bool shouldBe) = GrabDenotation(head, "shouldbe");
        (head, Record? limit) = GrabDenotationWithArguments(head, "limit");
        (head, Record? orderBy) = GrabDenotationWithArguments(head, "order_by");

        int distinctCount = splitter.SplitCount(head, "distinct", out int distinctAt);
        Call call;
        bool distinct;
        if (distinctCount == 0)
        {
            (call, distinct) = ParseHeadCall(head, distinctFromOutside: false);
        }
        else
        {
            (SourceSpan before, SourceSpan after) = distinctCount == 1 ? splitter.Halves(head, distinctAt, "distinct") : default;
            if (distinctCount != 1 || !after.IsEmpty)
            {
                throw new LogicaParseException(
                    "Can not parse rule head. Something is wrong with how >>distinct<< is used.", head);
            }

            (call, _) = ParseHeadCall(before, distinctFromOutside: true);
            distinct = true;
        }

        RuleDenotations denotations = (distinct ? RuleDenotations.Distinct : RuleDenotations.None)
            | (couldBe ? RuleDenotations.CouldBe : RuleDenotations.None)
            | (cantBe ? RuleDenotations.CantBe : RuleDenotations.None)
            | (shouldBe ? RuleDenotations.ShouldBe : RuleDenotations.None);
        Proposition? body = count == 1 ? ParseProposition(bodyText) : null;
        return new Rule(call, body, s, denotations, orderBy, limit);
    }
}
