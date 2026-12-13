using System.Globalization;
using System.Text;
using System.Text.Json;
using Logicanet.Compiler.Core;
using Logicanet.Compiler.Model;

namespace Logicanet.Compiler.Tests;

/// <summary>
/// Correspondence of the program model with the reference's: for every program of both corpora, the annotations
/// (<c>universe.Annotations</c>), and what each predicate mentions directly and transitively
/// (<c>functors.Functors.direct_args_of</c>, <c>args_of</c>), as dumped by <c>tools/reference/dump_model.py</c>.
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
        DependencyGraph graph = DependencyGraph.Build(CoreLowering.Lower(Corpus.Parse(name).Rules).Clauses);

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

    [Fact]
    public void BasisFunctionsAreTheReferences()
    {
        string path = Path.Combine(ModelDirectory, "functions.json");
        Assert.True(File.Exists(path), Instructions);
        using JsonDocument functions = JsonDocument.Parse(File.ReadAllBytes(path));
        Assert.Equal(Names(functions.RootElement), BasisFunctions.Names.Order(StringComparer.Ordinal));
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
