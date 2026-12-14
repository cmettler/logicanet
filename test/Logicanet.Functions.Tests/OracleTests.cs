using System.Globalization;
using System.Text.Json;

namespace Logicanet.Functions.Tests;

/// <summary>
/// The functions against the reference's own Python (<c>examples/extensions/*.py</c>) on random inputs: the oracle of
/// <c>tools/reference/dump_functions.py</c> in <c>artifacts/reference/functions</c>. Every case's result equals the
/// reference's, numbers to the last bit.
/// </summary>
public sealed class OracleTests
{
    public static TheoryData<string> Extensions() => new("timeline", "tkp", "mergekv");

    [Theory]
    [MemberData(nameof(Extensions))]
    public void EveryCaseIsTheReferences(string extension)
    {
        string path = Path.Combine(RepositoryRoot, "artifacts", "reference", "functions", extension + ".json");
        Assert.True(File.Exists(path), $"{path} is missing: run python -X utf8 -B tools/reference/dump_functions.py --out artifacts/reference/functions");
        using JsonDocument oracle = JsonDocument.Parse(File.ReadAllText(path));
        var failures = new List<string>();
        int count = 0;
        foreach (JsonElement c in oracle.RootElement.GetProperty("cases").EnumerateArray())
        {
            string function = c.GetProperty("function").GetString()!;
            JsonElement[] args = [.. c.GetProperty("args").EnumerateArray()];
            string expected = c.GetProperty("result").GetRawText();
            string actual = JsonSerializer.Serialize(Call(function, args));
            count++;
            if (Canonical(expected) != Canonical(actual))
            {
                failures.Add($"{function}({JsonSerializer.Serialize(c.GetProperty("args"))}):\n  reference {JsonSerializer.Serialize(c.GetProperty("result"))}\n  Logicanet {actual}");
            }
        }

        Assert.True(count > 100, $"Only {count} cases.");
        Assert.True(failures.Count == 0, $"{failures.Count} of {count} cases differ:\n" + string.Join('\n', failures.Take(5)));
    }

    private static object Call(string function, JsonElement[] args) =>
        function switch
        {
            "PulseAdd" => Plain(Timeline.PulseAdd(Pulse(args[0]), Pulse(args[1]))),
            "PulseMult" => Plain(Timeline.PulseMult(Pulse(args[0]), args[1].GetDouble())),
            "PulseSum" => Plain(Timeline.PulseSum(Pulse(args[0]))),
            "Threshold" => Plain(Timeline.Threshold(Pulse(args[0]), args[1].GetDouble())),
            "TimelineUnion" => Plain(Timeline.TimelineUnion(Pulse(args[0]), Pulse(args[1]))),
            "TimelineIntersect" or "TimelineIntersectAgg" => Plain(Timeline.TimelineIntersect(Pulse(args[0]), Pulse(args[1]))),
            "TimelineToPulse" => Plain(Timeline.TimelineToPulse(Pulse(args[0]))),
            "PulseConcat" => Plain(Timeline.PulseConcat(Pulse(args[0]), Pulse(args[1]))),
            "TimelineUnionFinalize" => Plain(Timeline.TimelineUnionFinalize(Pulse(args[0]))),
            "TimelineRender" => Timeline.TimelineRender(Pulse(args[0])),
            "TkpProbConjunction" => Plain(Tkp.TkpProbConjunction(Proofs(args[0]), Proofs(args[1]))),
            "TkpTop" => Plain(Tkp.TkpTop(Proofs(args[0]), args[1].GetInt64())),
            "TkpProbability" => Tkp.TkpProbability(Proofs(args[0])),
            "MergeKV" => MergeKv.MergeKV(Named(args[0]), Named(args[1])).Select(static e => new Dictionary<string, object> { ["arg"] = e.Arg, ["value"] = e.Value }).ToList(),
            _ => throw new InvalidOperationException($"Unknown function {function}."),
        };

    private static List<KeyValue> Pulse(JsonElement list) =>
        [.. list.EnumerateArray().Select(static p => new KeyValue(p[0].GetDouble(), p[1].GetDouble()))];

    private static List<NamedValue> Named(JsonElement list) =>
        [.. list.EnumerateArray().Select(static p => new NamedValue(p[0].GetString()!, p[1].GetDouble()))];

    private static List<Proof> Proofs(JsonElement list) =>
        [.. list.EnumerateArray().Select(static proof => new Proof(
            [.. proof.EnumerateArray().Select(static f => new Fact(f[0].GetString()!, f[1].GetString()!, f[2].GetDouble()))]))];

    private static List<Dictionary<string, object>> Plain(List<KeyValue> pulse) =>
        [.. pulse.Select(static e => new Dictionary<string, object> { ["arg"] = e.Arg, ["value"] = e.Value })];

    private static List<Dictionary<string, object>> Plain(List<Proof> proofs) =>
        [.. proofs.Select(static p => new Dictionary<string, object>
        {
            ["facts"] = p.Facts.Select(static f => new Dictionary<string, object> { ["predicate"] = f.Predicate, ["args"] = f.Args, ["probability"] = f.Probability }).ToList(),
        })];

    // The JSON of a result with every number as the shortest text of its double: Python writes 1.0, .NET 1.
    private static string Canonical(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        var text = new System.Text.StringBuilder();
        Write(document.RootElement, text);
        return text.ToString();

        static void Write(JsonElement e, System.Text.StringBuilder text)
        {
            switch (e.ValueKind)
            {
                case JsonValueKind.Array:
                    text.Append('[');
                    foreach (JsonElement item in e.EnumerateArray())
                    {
                        Write(item, text);
                        text.Append(',');
                    }

                    text.Append(']');
                    break;
                case JsonValueKind.Object:
                    text.Append('{');
                    foreach (JsonProperty p in e.EnumerateObject().OrderBy(static p => p.Name, StringComparer.Ordinal))
                    {
                        text.Append(p.Name).Append(':');
                        Write(p.Value, text);
                        text.Append(',');
                    }

                    text.Append('}');
                    break;
                case JsonValueKind.Number:
                    text.Append(e.GetDouble().ToString("R", CultureInfo.InvariantCulture));
                    break;
                case JsonValueKind.String:
                    text.Append(JsonSerializer.Serialize(e.GetString()));
                    break;
                default:
                    text.Append(e.GetRawText());
                    break;
            }
        }
    }

    private static string RepositoryRoot
    {
        get
        {
            for (DirectoryInfo? d = new(AppContext.BaseDirectory); d is not null; d = d.Parent)
            {
                if (File.Exists(Path.Combine(d.FullName, "Logicanet.slnx")))
                {
                    return d.FullName;
                }
            }

            throw new InvalidOperationException("No Logicanet.slnx above the test's directory.");
        }
    }
}
