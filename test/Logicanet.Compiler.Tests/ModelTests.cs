using Logicanet.Compiler.Core;
using Logicanet.Compiler.Model;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Tests;

/// <summary>The program model's accessors and checks, on small programs.</summary>
public sealed class ModelTests
{
    [Fact]
    public void DefaultsAreDuckDbs()
    {
        ProgramModel model = Model("Q(1);");
        Assert.Equal("duckdb", model.Annotations.Engine);
        Assert.Equal("logica_home", model.Annotations.Dataset);
        Assert.Null(model.Annotations.Limit("Q"));
        Assert.True(model.Annotations.OkInjection("Q"));
    }

    [Fact]
    public void OrderingAndLimits()
    {
        Annotations annotations = Model("Q(x) limit(10) :- T(x);\n@OrderBy(Q, \"col0\", \"DESC\");").Annotations;

        Assert.Equal(10L, annotations.Limit("Q"));
        Assert.Equal<AnnotationValue>([new StringValue("col0"), new StringValue("DESC")], annotations.OrderBy("Q")!.Value);
        Assert.False(annotations.OkInjection("Q"));
    }

    [Fact]
    public void Grounding()
    {
        Annotations annotations = Model(
            "@Ground(A); @Ground(B, \"db.b\"); @Ground(C, A); @Ground(D, overwrite: false, copy_to_file: \"d.csv\");\n"
            + "A(1); B(1); C(1); D(1);").Annotations;

        Assert.Equal(new GroundSpec("logica_home.A", true, null), annotations.Ground("A"));
        Assert.Equal("db.b", annotations.Ground("B")!.TableName);
        Assert.Equal("logica_home.A", annotations.Ground("C")!.TableName);
        Assert.Equal(new GroundSpec("logica_home.D", false, "d.csv"), annotations.Ground("D"));
        Assert.Null(annotations.Ground("Q"));
        Assert.False(annotations.With("A"));
    }

    [Fact]
    public void FlagsComeFromDefaultsResetsAndTheUser()
    {
        const string program = "@DefineFlag(\"table\", \"a\");\n@Ground(Q, FlagValue(\"table\"));\nQ(1);";

        Assert.Equal("a", Model(program).Annotations.Ground("Q")!.TableName);
        Assert.Equal("b", Model(program, new Dictionary<string, string> { ["table"] = "b" }).Annotations.Ground("Q")!.TableName);
        Assert.Equal("c", Model(program + "\n@ResetFlagValue(\"table\", \"c\");").Annotations.Ground("Q")!.TableName);

        LogicaCompileException e = Assert.Throws<LogicaCompileException>(
            () => Model(program, new Dictionary<string, string> { ["other"] = "x" }));
        Assert.Equal("Undefined flags used: ['other']", e.Message);
    }

    [Theory]
    [InlineData("@Foo(Q); Q(1);", "Only @Limit, @OrderBy, @Ground, @Flag, @DefineFlag, @NoInject, @Make, @CompileAsTvf, @With, @NoWith, @CompileAsUdf, @ResetFlagValue, @Dataset, @AttachDatabase, @Engine, @Recursive, @Iteration, @BareAggregation, @DifferentiallyPrivate, @Extension and @NeuralTarget special predicates are allowed.")]
    [InlineData("@Limit(Q, x); Q(1);", "Annotation may not use variables, but this one uses variable x.")]
    [InlineData("@Ground(Q); @Ground(Q); Q(1);", "@Ground annotates Q more than once: @Ground(Q), @Ground(Q)")]
    [InlineData("@NoInject(Missing); Q(1);", "Annotation @NoInject must be applied to an existing predicate, but it was applied to a non-existing predicate Missing.")]
    [InlineData("@Limit(Q, 1, 2); Q(1);", "Annotation @Limit must have exactly two arguments: predicate and limit.")]
    [InlineData("@Limit(Q, n: 1); Q(1);", "@OrderBy and @Limit may only have positional arguments.")]
    [InlineData("@Ground(Q, 1 + 2); Q(1);", "Could not understand arguments of annotation.")]
    [InlineData("@Ground(Q, 1_000); Q(1);", "Could not understand arguments of annotation.")]
    [InlineData("@Ground(Q, FlagValue(\"nope\")); Q(1);", "Can not understand annotation.")]
    [InlineData("Q(x) :- T(x);\nQ(x) distinct :- S(x);", "Either all rules of a predicate must be distinct denoted or none. Predicate Q violates it.")]
    public void ErrorsAreTheReferences(string program, string message) =>
        Assert.Equal(message, Assert.Throws<LogicaCompileException>(() => Model(program)).Message);

    [Theory]
    [InlineData("1", "int:1")]
    [InlineData("-1", "int:-1")]
    [InlineData("1e3", "float:1000")]
    [InlineData("1.5", "float:1.5")]
    [InlineData("Infinity", "float:Infinity")]
    [InlineData("1_000", null)]
    [InlineData("+1", null)]
    [InlineData(".5", null)]
    [InlineData("5.", null)]
    [InlineData("01", null)]
    [InlineData("inf", null)]
    public void NumbersAreReadAsJson(string text, string? expected)
    {
        string? actual = AnnotationEvaluator.Number(text) switch
        {
            IntegerValue i => "int:" + i.Value,
            FloatValue f => "float:" + f.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
            null => null,
            var other => other.ToString(),
        };
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void CallsAreFunctionsOrPredicateValues()
    {
        ProgramModel model = Model("F(x) --> x + 1;\nQ(y) :- T(x), y == F(x) + Size([1]) + G(x);\nG(x) = x;");

        Assert.True(model.IsFunction("+"));
        Assert.True(model.IsFunction("Size"));
        Assert.True(model.IsFunction("ToString"));
        Assert.True(model.IsFunction("F"));
        Assert.False(model.IsFunction("G"));
        Assert.False(model.IsFunction("Q"));
    }

    [Fact]
    public void RecursionIsAComponent()
    {
        ProgramModel model = Model("A(x) :- B(x);\nB(x) :- A(x);\nB(x) :- T(x);\nC(x) :- A(x);\nD(x) :- D(x), T(x);");
        DependencyGraph graph = model.Dependencies;

        Assert.True(graph.IsRecursive("A"));
        Assert.True(graph.IsRecursive("B"));
        Assert.Equal(graph.ComponentOf("A"), graph.ComponentOf("B"));
        Assert.False(graph.IsRecursive("C"));
        Assert.True(graph.IsRecursive("D"));
        Assert.True(graph.ComponentOf("A") < graph.ComponentOf("C"));
        Assert.Equal(new[] { "A", "B", "C", "D" }, model.PredicateOrder[..4]); // then the library
        Assert.Equal(2, model.Predicates["B"].Clauses.Length);
    }

    // Transitive closure; its two rules are distinct, so they become TC_MultBodyAggAux plus one aggregating rule.
    private const string Closure = "E(1, 2); TC(x, y) distinct :- E(x, y); TC(x, z) distinct :- TC(x, y), E(y, z);\n";

    private const string EvenOdd = "Even(0); Odd(x + 1) :- Even(x), x < 6; Even(x + 1) :- Odd(x), x < 6;\n";

    // Expected values from the reference (tools/reference/dump_model.py's Recursion on these programs).
    [Theory]
    [InlineData(Closure, RecursionStyle.Diamond, 32L, 32L)]
    [InlineData(Closure + "@Recursive(TC, 5, mode: null);", RecursionStyle.Vertical, 5L, null)]
    [InlineData(Closure + "@Recursive(TC, 25, mode: null, iterative: false);", RecursionStyle.Vertical, 25L, null)]
    [InlineData(Closure + "@Recursive(TC, ∞, mode: null);", RecursionStyle.Iterative, RecursiveComponent.Unbounded, 499_999_999L)]
    [InlineData(EvenOdd + "@Recursive(Even, 6, mode: \"iterative\");", RecursionStyle.Iterative, 6L, 2L)]
    [InlineData(EvenOdd + "@Recursive(Even, 6, mode: \"iterative\", ignition: 8);", RecursionStyle.Iterative, 6L, 0L)]
    [InlineData("@Engine(\"psql\");\n" + Closure, RecursionStyle.Vertical, 8L, null)]
    public void RecursionStyleAndDepthAreTheReferences(string program, RecursionStyle style, long depth, long? repetitions)
    {
        RecursiveComponent component = Assert.Single(Model(program).Recursion);

        Assert.Equal(style, component.Style);
        Assert.Equal(depth, component.Depth);
        Assert.Equal(repetitions, component.Repetitions);
    }

    [Fact]
    public void ADiamondHasAMainAnOrderAndAStop()
    {
        ProgramModel model = Model(Closure + "Stop() :- TC(1, 3);\n@Recursive(TC, 7, stop: Stop);");
        RecursiveComponent component = Assert.Single(model.Recursion);

        // The stop predicate is an orbit of TC: TC mentions it, so it joins the component.
        Assert.Equal(["Stop", "TC", "TC_MultBodyAggAux"], component.Members);
        Assert.Equal("TC", component.Main);
        Assert.Equal(["TC", "Stop"], component.Order);
        Assert.Equal("Stop", component.Stop);
        Assert.False(component.Fixpoint);
        Assert.Same(component, model.RecursionOf("TC_MultBodyAggAux"));
        Assert.Null(model.RecursionOf("E"));
    }

    [Fact]
    public void ARingIsOrderedByWhatIsAlreadyComputed()
    {
        RecursiveComponent component = Assert.Single(
            Model("A(0); A(x) :- C(x), x < 5; B(x + 1) :- A(x); C(x) :- B(x);\n@Recursive(A, 3, stop_cadence: 2);").Recursion);

        Assert.Equal(["A", "B", "C"], component.Order);
        Assert.Equal(["C"], component.Reads["A"]);
        Assert.Equal(2L, component.StopCadence);
    }

    [Fact]
    public void AnUnboundedDiamondStopsAtItsFixpoint()
    {
        RecursiveComponent component = Assert.Single(Model(Closure + "@Recursive(TC, -1);").Recursion);

        Assert.Equal(RecursiveComponent.Unbounded, component.Depth);
        Assert.True(component.Fixpoint);
    }

    [Fact]
    public void DepthZeroIsNotUnfolded() =>
        Assert.False(Assert.Single(Model(Closure + "@Recursive(TC, 0);").Recursion).IsUnfolded);

    [Fact]
    public void SatellitesJoinTheComponent()
    {
        ProgramModel model = Model(Closure + "Seen(x) distinct :- E(x, y);\n@Recursive(TC, 5, satellites: [Seen]);");
        RecursiveComponent component = Assert.Single(model.Recursion);

        Assert.Equal(["Seen", "TC", "TC_MultBodyAggAux"], component.Members);
        Assert.Equal(["TC", "Seen"], component.Order);
        Assert.Contains("TC", model.Dependencies.Direct["Seen"]);
        Assert.Equal(["Seen"], Assert.Single(model.Annotations.Recursive).Satellites!.Value);
    }

    [Fact]
    public void ACycleThatAvoidsTheRepresentativeIsUnrolledHorizontally()
    {
        RecursiveComponent component = Assert.Single(Model(
            "@Recursive(A, 2, mode: null);\nA(0) distinct;\nA(x) distinct :- B(x);\nB(x + 1) distinct :- A(x), x < 3;\n"
            + "B(x) distinct :- C(x);\nC(x) distinct :- B(x);").Recursion);

        Assert.Equal(RecursionStyle.Horizontal, component.Style);
        Assert.Equal(["A", "B", "C"], component.Order);
        Assert.Equal(["A", "C"], component.Reads["B"]);
    }

    [Theory]
    [InlineData(Closure + "@Recursive(TC, 5, mode: \"fast\");", "Recursive predicate TC has unknown mode fast. Valid modes: diamond, iterative.")]
    [InlineData(Closure + "Stop() :- E(1, 2);\n@Recursive(TC, 5, stop: Stop);", "Recursive predicate TC uses stop signal Stop that does not belong to its recursive component.")]
    [InlineData(Closure + "Stop() :- E(1, 2);\n@Recursive(TC, 5, mode: \"iterative\", stop: Stop);", "Recursive predicate TC uses stop signal Stop that does not exist or is outside of the recurvisve component. This means that Stop does not depend on TC which means it would not change over iteration. There is a bug in rules, or you need to specify satellites of TC which should run in the iteration as well and which Stop monitors.")]
    [InlineData(Closure + "@Recursive(TC, \"5\");", "The depth of @Recursive(TC) must be an integer.")]
    [InlineData(Closure + "@Recursive(TC, 5, stop: \"S\");", "The stop of @Recursive(TC) must be a predicate.")]
    public void RecursionErrors(string program, string message) =>
        Assert.Equal(message, Assert.Throws<LogicaCompileException>(() => Model(program)).Message);

    [Fact]
    public void IterationsAttachmentsAndExtensions()
    {
        Annotations annotations = Model(
            "@Iteration(Loop, predicates: [A, B], repetitions: 3, stop_signal: \"s.json\");\n"
            + "@AttachDatabase(\"db\", \"file.sqlite\");\n@Extension(\"spatial\");\nA(1); B(1);").Annotations;

        IterationSpec loop = Assert.Single(annotations.Iterations);
        Assert.Equal(["A", "B"], loop.Predicates);
        Assert.Equal(3L, loop.Repetitions);
        Assert.Equal("s.json", loop.StopSignal);
        Assert.Equal([new KeyValuePair<string, string>("db", "file.sqlite")], annotations.AttachedDatabases);
        Assert.Equal(["spatial"], annotations.Extensions);
    }

    [Fact]
    public void TheLibraryIsAppended()
    {
        ProgramModel model = Model("Q(x) = ArgMin(x) :- T(x);\nStr(x) = x ++ \"!\";");

        Assert.Contains("ArgMin", model.Predicates.Keys);
        Assert.Equal(2, model.Predicates["Str"].Clauses.Length); // the program's clause, then the library's
        Assert.Equal("Q", model.PredicateOrder[0]);
        Assert.DoesNotContain("ArgMin", model.Dependencies.Direct.Keys);
        Assert.Empty(Model("@Engine(\"psql\");\nQ(1);").Library.Clauses);
        Assert.Equal(
            "Either all rules of a predicate must be distinct denoted or none. Predicate Num violates it.",
            Assert.Throws<LogicaCompileException>(() => Model("T(1);\nNum(x) distinct :- T(x);")).Message);
    }

    // Expected values from the reference (tools/reference/dump_model.py's Make on these programs); the reference
    // orders the copies of one call by their Python text, Logicanet by program order.
    [Fact]
    public void FunctorsCopyWhatDependsOnTheirArguments()
    {
        ProgramModel model = Model(
            "A(1); A(2); B(3);\nTwice(x) :- P(x);\nBoth(x) :- Twice(x);\n@OrderBy(Twice, \"col0\");\n"
            + "T1 := Both(P: A);\nT2 := Both(P: B);\nT3 := Both(P: A);");

        Assert.Equal(
            ["A", "A", "B", "Twice", "Both", "@OrderBy", "@Make", "@Make", "@Make", "T1", "Twice_f1", "@OrderBy", "T2", "Twice_f2", "@OrderBy", "T3"],
            model.Expanded.Clauses.Select(static c => c.Predicate));
        Assert.Equal("Twice_f1", Assert.IsType<AtomGoal>(Assert.Single(model.Predicates["T3"].Clauses).Body!.Goals[0]).Predicate);
        Assert.Equal("A", Assert.IsType<AtomGoal>(Assert.Single(model.Predicates["Twice_f1"].Clauses).Body!.Goals[0]).Predicate);
        Assert.NotNull(model.Annotations.OrderBy("Twice_f2"));
        Assert.Equal("Both", model.OriginOf("T3"));
        Assert.Equal("Twice", model.OriginOf("Twice_f2"));
        Assert.Equal("A", model.OriginOf("A"));
    }

    [Fact]
    public void ConstantArgumentsBecomeConstantPredicates()
    {
        ProgramModel model = Model("F(x, y) :- x == N(), y == S();\nC := F(N: 5, S: \"x\");\nD := F(N: 5, S: 7);");

        Assert.Equal(
            ["LogicaCompilerConstant0() = 5", "LogicaCompilerConstant1() = \"x\"", "LogicaCompilerConstant2() = 7"],
            model.Expanded.Clauses[^3..].Select(static c => c.FullText.ToString()));
    }

    [Fact]
    public void PredicatesProvenEmptyAreNullified()
    {
        ProgramModel model = Model("P(x) :- R(x);\nQ(x) :- R(x);\nQ(1);\nE_x := P(R: nil);\nF_x := Q(R: nil);\nU(x) :- E_x(x);\nU(2);");

        Assert.Contains("NullifiedE_x", model.Predicates.Keys);
        Assert.DoesNotContain("E_x", model.Predicates.Keys);
        Assert.Equal(2, model.Predicates["F_x"].Clauses.Length);
        Assert.Equal("nil", Assert.IsType<AtomGoal>(model.Predicates["U"].Clauses[0].Body!.Goals[0]).Predicate);
    }

    [Fact]
    public void ARecursiveFunctorIsCopiedWithItsComponent()
    {
        ProgramModel model = Model(
            "E(1, 2); E(2, 3);\nTC(x, y) distinct :- R(x, y);\nTC(x, z) distinct :- TC(x, y), R(y, z);\n"
            + "@Recursive(TC, 5, mode: null);\nFriends := TC(R: E);\nAgain := Friends();");

        Assert.Equal(3, model.Recursion.Length);
        RecursiveComponent friends = Assert.Single(model.Recursion, static c => c.Members.Contains("Friends"));
        Assert.Equal(["Friends", "TC_MultBodyAggAux_f1"], friends.Members);
        Assert.Equal("Friends", friends.Representative);
        Assert.Equal(RecursionStyle.Vertical, friends.Style);
        Assert.Equal(5L, friends.Depth);

        // Copying without arguments still copies the whole component, so that the copy is the same recursion.
        RecursiveComponent again = Assert.Single(model.Recursion, static c => c.Members.Contains("Again"));
        Assert.Equal(["Again", "TC_MultBodyAggAux_f1_f2"], again.Members);
        Assert.Equal("TC", model.OriginOf("Again"));
    }

    [Theory]
    [InlineData("P(x) :- R(x);\nE := P(R: nil);", "Predicate E was proven to be empty. Most likely initial base condition of recursion is missing, or flat recursion is not given enough steps.")]
    [InlineData("A(1);\nP(x) :- R(x);\nT := P(Q: A);", "Functor P is applied to arguments Q, which it does not have.")]
    [InlineData("P(x) :- R(x);\nX := P(R: Y);\nY := P(R: X);", "Could not resolve Make order.")]
    [InlineData("X := G(R: A);", "Functor G is not defined, so X can not be made from it.")]
    [InlineData("P(x) :- R(x);\nS := P(R: U);\nU(x) :- S(x);", "Predicates S, U are recursive only after functor expansion; Logicanet does not support that.")]
    public void FunctorErrors(string program, string message) =>
        Assert.Equal(message, Assert.Throws<LogicaCompileException>(() => Model(program)).Message);

    private static ProgramModel Model(string program, IReadOnlyDictionary<string, string>? flags = null) =>
        ProgramModel.Build(CoreLowering.Lower(LogicaParser.ParseFile(program).Rules), flags);
}
