using Logicanet.Compiler.Core;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Tests;

/// <summary>What lowering makes of each construct.</summary>
public sealed class CoreLoweringTests
{
    [Fact]
    public void TablesConditionsUnificationsAndInclusions()
    {
        Clause clause = Single("Q(x) :- T(x, y: 1), x < 3, z == x + 1, w in [1, 2], x ~ Num;");

        Assert.Collection(
            clause.Body!.Goals,
            g => Assert.Equal("T", Assert.IsType<AtomGoal>(g).Predicate),
            g => Assert.Equal("<", Assert.IsType<ConstraintGoal>(g).Operator),
            g => Assert.Equal("+", Assert.IsType<CallTerm>(Assert.IsType<UnifyGoal>(g).Right).Function),
            g => Assert.IsType<ListTerm>(Assert.IsType<InGoal>(g).List),
            g => Assert.Equal("~", Assert.IsType<ConstraintGoal>(g).Operator));
    }

    [Fact]
    public void NegationIsExplicit()
    {
        Clause clause = Single("Q(x) :- T(x), ~S(x), ~(A(x), B(x));");

        NotGoal first = Assert.IsType<NotGoal>(clause.Body!.Goals[1]);
        Assert.Equal("~S(x)", first.Text.ToString());
        Assert.Equal("S", Assert.IsType<AtomGoal>(Assert.Single(first.Body.Goals)).Predicate);
        Assert.Equal(2, Assert.IsType<NotGoal>(clause.Body.Goals[2]).Body.Goals.Length);
    }

    [Fact]
    public void ImplicationIsNestedNegation()
    {
        // A => B is ~(A, ~B).
        Clause clause = Single("Q(x) :- T(x), (A(x) => B(x));");

        NotGoal outer = Assert.IsType<NotGoal>(clause.Body!.Goals[1]);
        Assert.IsType<AtomGoal>(outer.Body.Goals[0]);
        NotGoal inner = Assert.IsType<NotGoal>(outer.Body.Goals[1]);
        Assert.Equal("B", Assert.IsType<AtomGoal>(Assert.Single(inner.Body.Goals)).Predicate);
    }

    [Fact]
    public void NegationAsAValue()
    {
        Clause clause = Single("Q(x, b) :- T(x), b == ~S(x);");

        NotTerm not = Assert.IsType<NotTerm>(Assert.IsType<UnifyGoal>(clause.Body!.Goals[1]).Right);
        Assert.Equal("S", Assert.IsType<AtomGoal>(Assert.Single(not.Body.Goals)).Predicate);
    }

    [Fact]
    public void AWrittenIsNullOverACombineStaysACondition()
    {
        // Only the parser's own encoding is a negation: this aggregation has source text. (A call's arguments may not
        // contain ':-' at depth 0, so it is written with braces.)
        Clause clause = Single("Q(x) :- T(x), IsNull(Min{1 :- S(x)});");

        ConstraintGoal isNull = Assert.IsType<ConstraintGoal>(clause.Body!.Goals[1]);
        Assert.Equal("IsNull", isNull.Operator);
        AggregateTerm aggregate = Assert.IsType<AggregateTerm>(Assert.Single(isNull.Arguments.Items).Value);
        Assert.Equal("Min", aggregate.Function);
    }

    [Fact]
    public void AggregationsInEverySpelling()
    {
        CoreProgram program = Lower(
            "A(s) :- s == (combine += x :- T(x));\n"
            + "B(m) :- m Max= (x :- T(x));\n"
            + "C(Sum{x :- T(x)});\n"
            + "D(k, n? += 1) distinct :- T(k);\n"
            + "E(k) List= v :- T(k, v);");

        Assert.Equal("Agg+", Aggregate(program.Clauses[0]).Function);
        Assert.Equal("Max", Aggregate(program.Clauses[1]).Function);
        Assert.Equal("Sum", Assert.IsType<AggregateTerm>(Assert.Single(program.Clauses[2].Head.Items).Value).Function);

        Argument counted = program.Clauses[3].Head.Items[1];
        Assert.Equal("Agg+", counted.Aggregate!.Function);
        Assert.Equal("+= 1", counted.Aggregate.Text.ToString());

        Argument value = program.Clauses[4].Head.Items[1];
        Assert.Equal(FieldKey.LogicaValue, value.Key);
        Assert.Equal("List", value.Aggregate!.Function);
        Assert.True(program.Clauses[4].IsDistinct);
    }

    [Fact]
    public void AnnotationsAreClausesMarkedAsSuch()
    {
        CoreProgram program = Lower("@Engine(\"duckdb\");\nQ(x) order_by(x) :- T(x);");

        Assert.True(program.Clauses[0].IsAnnotation);
        Assert.Equal("@OrderBy", program.Clauses[1].Predicate);
        Assert.True(program.Clauses[1].IsAnnotation);
        Assert.False(program.Clauses[2].IsAnnotation);
        Assert.NotNull(program.Clauses[2].OrderBy);
    }

    [Fact]
    public void DisjunctionSurvivesOnlyInsideAggregations()
    {
        CoreProgram program = Lower("Q(x) :- A(x) | B(x);\nR(s) :- s == (combine += x :- A(x) | B(x));");

        Assert.Equal(3, program.Clauses.Length);
        AggregateTerm aggregate = Aggregate(program.Clauses[2]);
        Assert.IsType<OrGoal>(Assert.Single(aggregate.Body!.Goals));
    }

    private static AggregateTerm Aggregate(Clause clause) =>
        Assert.IsType<AggregateTerm>(Assert.IsType<UnifyGoal>(Assert.Single(clause.Body!.Goals)).Right);

    private static Clause Single(string program) => Assert.Single(Lower(program).Clauses);

    private static CoreProgram Lower(string program)
    {
        ParsedFile parsed = LogicaParser.ParseFile(program);
        CoreProgram core = CoreLowering.Lower(parsed.Rules);
        Assert.Equal(AstJsonWriter.Write(parsed.Rules), AstJsonWriter.Write(CoreRaising.Raise(core)));
        return core;
    }
}
