using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Logicanet.Compiler.Core;
using Logicanet.Compiler.Model;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Tests;

/// <summary>
/// Correspondence of the program model with the reference's: for every program of both corpora, the annotations
/// (<c>universe.Annotations</c>), what each predicate mentions directly and transitively
/// (<c>functors.Functors.direct_args_of</c>, <c>args_of</c>, with the orbits of <c>@Recursive</c>), and the
/// recursive components with the reference's decisions about them (<c>RecursiveAnalysis</c>, <c>UnfoldRecursions</c>),
/// as dumped by <c>tools/reference/dump_model.py</c>.
/// </summary>
public sealed class ModelCorrespondenceTests
{
    public static TheoryData<string> Programs() => Corpus.Names();

    [Theory]
    [MemberData(nameof(Programs))]
    public void AnnotationsAreTheReferences(string name)
    {
        JsonElement expected = Reference(name);
        CoreProgram core = CoreLowering.Lower(Corpus.Parse(name).Rules);
        if (expected.TryGetProperty("annotations_error", out JsonElement error))
        {
            LogicaCompileException e = Assert.Throws<LogicaCompileException>(() => Annotations.Collect(core.Clauses));
            Assert.Equal(error.GetString(), e.Message);
            return;
        }

        Annotations annotations = Annotations.Collect(core.Clauses);
        foreach (JsonProperty kind in expected.GetProperty("annotations").EnumerateObject())
        {
            string reference = Canonical(kind.Value);
            string logicanet = "[" + string.Join(",", annotations.All(kind.Name).Select(static a =>
                $"[{Canonical(new StringValue(a.Subject))},{Canonical(a.Arguments)}]")) + "]";
            Assert.True(reference == logicanet, $"{kind.Name}:\n  reference: {reference}\n  Logicanet: {logicanet}");
        }
    }

    [Theory]
    [MemberData(nameof(Programs))]
    public void DependenciesAreTheReferences(string name)
    {
        JsonElement expected = Reference(name);
        CoreProgram core = CoreLowering.Lower(Corpus.Parse(name).Rules);
        DependencyGraph graph = expected.TryGetProperty("annotations_error", out _)
            ? DependencyGraph.Build(core.Clauses)
            : DependencyGraph.Build(core.Clauses, RecursionAnalysis.Orbits(Annotations.Collect(core.Clauses).Recursive));

        JsonElement direct = expected.GetProperty("direct_args_of");
        Assert.Equal(direct.EnumerateObject().Select(static p => p.Name).Order(StringComparer.Ordinal), graph.Direct.Keys.Order(StringComparer.Ordinal));
        foreach (JsonProperty predicate in direct.EnumerateObject())
        {
            Assert.Equal(Names(predicate.Value).ToArray(), graph.Direct[predicate.Name].ToArray());
        }

        foreach (JsonProperty predicate in expected.GetProperty("args_of").EnumerateObject())
        {
            Assert.Equal(Names(predicate.Value).ToArray(), graph.Closure(predicate.Name).ToArray());
        }
    }

    [Theory]
    [MemberData(nameof(Programs))]
    public void RecursionIsTheReferences(string name)
    {
        JsonElement expected = Reference(name);
        CoreProgram core = CoreLowering.Lower(Corpus.Parse(name).Rules);
        if (expected.TryGetProperty("annotations_error", out _))
        {
            return; // The reference stopped at its annotations; AnnotationsAreTheReferences checks that.
        }

        // What ProgramModel.Build does first; it checks the clauses of each predicate only afterwards.
        Annotations annotations = Annotations.Collect(core.Clauses);
        ImmutableArray<RecursiveComponent> Analyse()
        {
            ImmutableArray<RecursionSpec> specs = annotations.Recursive;
            DependencyGraph graph = DependencyGraph.Build(core.Clauses, RecursionAnalysis.Orbits(specs));
            return RecursionAnalysis.Analyse(graph, specs, annotations.Engine);
        }

        if (expected.TryGetProperty("recursion_error", out JsonElement error))
        {
            LogicaCompileException e = Assert.Throws<LogicaCompileException>(() => Analyse());
            Assert.Equal(error.GetString(), e.Message);
            return;
        }

        JsonElement components = expected.GetProperty("recursion");
        string reference = string.Join("\n", components.EnumerateArray().Select(Describe));
        string logicanet = string.Join("\n", Analyse().Select(Describe));
        Assert.True(reference == logicanet, $"\n  reference:\n{reference}\n  Logicanet:\n{logicanet}");
    }

    [Theory]
    [MemberData(nameof(Programs))]
    public void FunctorsAreTheReferences(string name)
    {
        JsonElement expected = Reference(name);
        if (expected.TryGetProperty("annotations_error", out _))
        {
            return;
        }

        CoreProgram core = CoreLowering.Lower(Corpus.Parse(name).Rules);
        Annotations written = Annotations.Collect(core.Clauses);
        Dictionary<string, ImmutableArray<string>> orbits = RecursionAnalysis.Orbits(written.Recursive);
        FunctorExpansion Expand() => Functors.Expand(core.Clauses, written.All("@Make"), orbits);
        if (expected.TryGetProperty("make_error", out JsonElement error))
        {
            string message = error.GetString()!;
            const string Recursive = "Failed to eliminate recursion of ";
            if (message.StartsWith(Recursive, StringComparison.Ordinal))
            {
                // The reference copies recursion only after unfolding it; Logicanet copies the functor's component,
                // which keeps its origin's decisions.
                string functor = message[Recursive.Length..^1];
                FunctorExpansion expansion = Expand();
                DependencyGraph graph = DependencyGraph.Build(core.Clauses, orbits);
                ImmutableArray<RecursiveComponent> before = RecursionAnalysis.Analyse(graph, written.Recursive, written.Engine);
                ImmutableArray<RecursiveComponent> after = RecursionAnalysis.Carry(
                    DependencyGraph.Build(expansion.Clauses, expansion.Orbits), before, p => Origin(expansion, p));
                RecursiveComponent origin = Assert.Single(before, c => c.Members.Contains(functor));
                RecursiveComponent copy = Assert.Single(after, c => !c.Members.SequenceEqual(origin.Members)
                    && c.Members.Select(m => Origin(expansion, m)).Order(StringComparer.Ordinal).SequenceEqual(origin.Members));
                Assert.Equal(origin.Style, copy.Style);
                Assert.Equal(origin.Depth, copy.Depth);
                Assert.Equal(origin.Order.Select(static m => m), copy.Order.Select(m => Origin(expansion, m)));
            }
            else if (System.Text.RegularExpressions.Regex.IsMatch(message, "^[A-Za-z]+Error: "))
            {
                // The reference crashes; Logicanet expands or reports an error.
                try
                {
                    _ = Expand();
                }
                catch (LogicaCompileException)
                {
                }
            }
            else
            {
                Assert.Equal(message, Assert.Throws<LogicaCompileException>(Expand).Message);
            }

            return;
        }

        string[] reference = [.. expected.GetProperty("make").EnumerateArray().Select(static r => r.GetString()!).Order(StringComparer.Ordinal)];
        string[] logicanet = [.. Expand().Clauses.Select(static c => AstJsonWriter.Write([CoreRaising.Raise(c)])).Order(StringComparer.Ordinal)];
        string[] missing = [.. reference.Except(logicanet)];
        string[] extra = [.. logicanet.Except(reference)];
        Assert.True(
            missing.Length == 0 && extra.Length == 0 && reference.Length == logicanet.Length,
            $"{reference.Length} rules in the reference, {logicanet.Length} here.\n  only in the reference:\n"
            + string.Join("\n", missing.Take(3)) + "\n  only here:\n" + string.Join("\n", extra.Take(3)));
    }

    private static string Origin(FunctorExpansion expansion, string predicate)
    {
        while (expansion.OriginOf.TryGetValue(predicate, out string? from))
        {
            predicate = from;
        }

        return predicate;
    }

    [Fact]
    public void BasisFunctionsAreTheReferences()
    {
        string path = Path.Combine(ModelDirectory, "functions.json");
        Assert.True(File.Exists(path), Instructions);
        using JsonDocument functions = JsonDocument.Parse(File.ReadAllBytes(path));
        Assert.Equal(Names(functions.RootElement), BasisFunctions.Names.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void TheLibraryIsTheReferences()
    {
        string path = Path.Combine(ModelDirectory, "duckdb_library.l");
        Assert.True(File.Exists(path), Instructions);
        Assert.Equal(DuckDbLibrary.Text, File.ReadAllText(path));
        Assert.Contains(DuckDbLibrary.Program.Clauses, static c => c.Predicate == "ArgMin");
    }

    private static string ModelDirectory => Path.Combine(Corpus.ReferenceDirectory, "model");

    private static string Instructions =>
        "The program model reference is missing. From the repository root, with Python 3.12, after dump_parse.py:\n"
        + "  python -X utf8 -B tools/reference/dump_model.py --logica D:/repos/logica --out artifacts/reference/model";

    private static JsonElement Reference(string name)
    {
        string path = Path.Combine(ModelDirectory, name + ".json");
        Assert.True(File.Exists(path), Instructions);
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
        return document.RootElement.Clone();
    }

    // One line per component, with the unfolding arguments the reference passes for its style.
    private static string Describe(JsonElement component)
    {
        var text = new StringBuilder()
            .Append(component.GetProperty("representative").GetString()).Append(' ')
            .Append(component.GetProperty("style").GetString())
            .Append(" members=").Append(string.Join(",", Names(component.GetProperty("members"))))
            .Append(" depth=").Append(Canonical(component.GetProperty("depth")))
            .Append(" unfolded=").Append(component.GetProperty("unfolded").GetBoolean());
        if (component.TryGetProperty("unfolding", out JsonElement unfolding))
        {
            foreach (JsonProperty argument in unfolding.EnumerateObject().OrderBy(static p => p.Name, StringComparer.Ordinal))
            {
                text.Append(' ').Append(argument.Name).Append('=').Append(argument.Name switch
                {
                    "visible" or "order" => string.Join(",", argument.Value.EnumerateArray().Select(static e => e.GetString())),
                    "reads" => string.Join(";", argument.Value.EnumerateObject().Select(static r =>
                        r.Name + ":" + string.Join(",", r.Value.EnumerateArray().Select(static e => e.GetString())))),
                    "main" => argument.Value.GetString(),
                    "stop" => argument.Value.ValueKind == JsonValueKind.Null ? "null" : argument.Value.GetString(),
                    "neural" or "socratic" or "fixpoint" => argument.Value.GetBoolean().ToString(),
                    _ => Canonical(argument.Value),
                });
            }
        }

        return text.ToString();
    }

    private static string Describe(RecursiveComponent component)
    {
        string style = component.Style switch
        {
            RecursionStyle.Diamond => "diamond",
            RecursionStyle.Iterative => "iterative_horizontal",
            RecursionStyle.Vertical => "vertical",
            _ => "horizontal",
        };
        var text = new StringBuilder()
            .Append(component.Representative).Append(' ').Append(style)
            .Append(" members=").Append(string.Join(",", component.Members))
            .Append(" depth=int:").Append(component.Depth)
            .Append(" unfolded=").Append(component.IsUnfolded);
        if (!component.IsUnfolded || component.Style == RecursionStyle.Vertical)
        {
            return text.ToString();
        }

        var arguments = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["visible"] = string.Join(",", component.Members.Where(static m => !m.Contains("_MultBodyAggAux", StringComparison.Ordinal))),
            ["reads"] = string.Join(";", component.Reads.OrderBy(static r => r.Key, StringComparer.Ordinal).Select(static r => r.Key + ":" + string.Join(",", r.Value))),
        };
        if (component.Style == RecursionStyle.Iterative)
        {
            arguments["ignition"] = "int:" + component.Ignition;
            arguments["stop"] = component.Stop ?? "null";
            arguments["repetitions"] = "int:" + component.Repetitions;
        }
        else if (component.Style == RecursionStyle.Diamond)
        {
            arguments["main"] = component.Main;
            arguments["order"] = string.Join(",", component.Order);
            arguments["repetitions"] = "int:" + component.Repetitions;
            arguments["stop"] = component.Stop ?? "null";
            arguments["stop_cadence"] = component.StopCadence is { } cadence ? "int:" + cadence : "null";
            arguments["neural"] = component.Neural.ToString();
            arguments["socratic"] = component.Socratic.ToString();
            arguments["fixpoint"] = component.Fixpoint.ToString();
        }

        foreach (var (key, value) in arguments)
        {
            text.Append(' ').Append(key).Append('=').Append(value);
        }

        return text.ToString();
    }

    private static IEnumerable<string> Names(JsonElement array) =>
        array.EnumerateArray().Select(static e => e.GetString()!).Order(StringComparer.Ordinal);

    // One text for a reference value (type-tagged by dump_model.py) and for a Logicanet value.
    private static string Canonical(JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Null:
                return "null";
            case JsonValueKind.Array:
                return "[" + string.Join(",", value.EnumerateArray().Select(Canonical)) + "]";
        }

        JsonProperty tag = value.EnumerateObject().Single();
        return tag.Name switch
        {
            "bool" => tag.Value.GetBoolean() ? "true" : "false",
            "int" => "int:" + tag.Value.GetString(),
            "float" => "float:" + Float(PythonFloat(tag.Value.GetString()!)),
            "str" => Text(tag.Value.GetString()!),
            "dict" => "{" + string.Join(",", tag.Value.EnumerateArray().Select(static kv => Text(kv[0].GetString()!) + "=" + Canonical(kv[1]))) + "}",
            _ => throw new InvalidOperationException(tag.Name),
        };
    }

    private static string Canonical(AnnotationValue value) =>
        value switch
        {
            NullValue => "null",
            BoolValue b => b.Value ? "true" : "false",
            IntegerValue i => "int:" + i.Value.ToString(CultureInfo.InvariantCulture),
            FloatValue f => "float:" + Float(f.Value),
            StringValue s => Text(s.Value),
            ListValue l => "[" + string.Join(",", l.Elements.Select(Canonical)) + "]",
            PredicateValue p => "{" + Text("predicate_name") + "=" + Text(p.Predicate) + "}",
            RecordValue r => "{" + string.Join(",", r.Fields.Select(static kv => Text(kv.Key) + "=" + Canonical(kv.Value))) + "}",
            _ => throw new InvalidOperationException(value.GetType().Name),
        };

    private static string Text(string s) => new StringBuilder("str:").Append(s.Length).Append(':').Append(s).ToString();

    private static string Float(double d) => d.ToString("R", CultureInfo.InvariantCulture);

    private static double PythonFloat(string repr) =>
        repr switch
        {
            "nan" => double.NaN,
            "inf" => double.PositiveInfinity,
            "-inf" => double.NegativeInfinity,
            _ => double.Parse(repr, CultureInfo.InvariantCulture),
        };
}
