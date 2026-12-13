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
        Assert.Equal(new[] { "A", "B", "C", "D" }, model.PredicateOrder);
        Assert.Equal(2, model.Predicates["B"].Clauses.Length);
    }

    private static ProgramModel Model(string program, IReadOnlyDictionary<string, string>? flags = null) =>
        ProgramModel.Build(CoreLowering.Lower(LogicaParser.ParseFile(program).Rules), flags);
}
