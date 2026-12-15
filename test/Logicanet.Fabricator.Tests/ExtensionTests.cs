using System.Text.RegularExpressions;
using Logicanet.Compiler.Tests;

namespace Logicanet.Fabricator.Tests;

/// <summary>
/// F9 (decision of 2026-12-14): the functions of the reference's example extensions (timeline, tkp, mergekv) as this
/// plugin's DuckDB functions. The reference's three integration tests that need them, which its oracle could not run
/// (the extensions are not installed there), give their golden files' rows through <c>logica_file</c> in every run
/// mode; so do its two timeline programs without a golden file (the values their comments name) and the examples of
/// <c>docs/extensions.md</c>. The functions themselves are checked against the reference's Python in
/// <c>Logicanet.Functions.Tests</c>.
/// </summary>
public sealed partial class ExtensionTests
{
    // Every run mode: the default (one statement where the plan fits), at execution, at bind.
    private static readonly string[] Runs = ["", ", run := 'execute'", ", run := 'bind'"];

    public static TheoryData<string, string, string> Goldens()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var (program, goal) in new[] { ("duckdb_timeline_test", "Test"), ("duckdb_tkp_test", "Test"), ("duckdb_tkp_parity_test", "Report") })
        {
            foreach (string run in Runs)
            {
                data.Add(program, goal, run);
            }
        }

        return data;
    }

    // The golden file's rows, cells joined by '|' as DuckDB's list mode prints them.
    [Theory]
    [MemberData(nameof(Goldens))]
    public void TheGoldenIsTheReferences(string program, string goal, string run)
    {
        string root = Path.Combine(Corpus.RepositoryRoot, "corpus", "logica");
        string file = Path.Combine(root, "integration_tests", program + ".l");
        var (lines, errors) = Duck.Run($"SELECT * FROM logica_file({Duck.Literal(file)}, {Duck.Literal(goal)}, import_root := {Duck.Literal(root)}{run});\n");
        Assert.Equal("", errors);
        Assert.Equal(Golden(Path.Combine(root, "integration_tests", program + ".txt")), lines);
    }

    // The reference's two programs of the timeline extension without a golden file (examples/extensions/timeline_tests/,
    // importing from examples/extensions): each goal, in order, and the value its comment in the program names.
    private static readonly Dictionary<string, (string Goal, string Value)[]> TimelinePrograms = new()
    {
        ["timeline_test"] =
        [
            ("UnionNonOverlap", "[{'arg': 1.0, 'value': 5.0}, {'arg': 10.0, 'value': 15.0}]"),
            ("UnionOverlap", "[{'arg': 1.0, 'value': 15.0}]"),
            ("Intersect", "[{'arg': 5.0, 'value': 10.0}]"),
            ("IntersectEmpty", "[]"),
            ("CumSum", "[{'arg': 0.0, 'value': 1.0}, {'arg': 5.0, 'value': 0.0}, {'arg': 10.0, 'value': 2.0}]"),
        ],
        ["timeline_agg_test"] =
        [
            ("AggUnion", "[{'arg': 1.0, 'value': 8.0}, {'arg': 10.0, 'value': 15.0}]"),
            ("AggPulse", "[{'arg': 1.0, 'value': 3.0}, {'arg': 5.0, 'value': -3.0}]"),
        ],
    };

    public static TheoryData<string, string> TimelineRuns()
    {
        var data = new TheoryData<string, string>();
        foreach (string program in TimelinePrograms.Keys)
        {
            foreach (string run in Runs)
            {
                data.Add(program, run);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(TimelineRuns))]
    public void TheTimelineExamplesGiveTheirComments(string program, string run)
    {
        string root = Path.Combine(Corpus.RepositoryRoot, "corpus", "logica", "examples", "extensions");
        string file = Path.Combine(root, "timeline_tests", program + ".l");
        var goals = TimelinePrograms[program];
        var (lines, errors) = Duck.Run(string.Concat(goals.Select(g =>
            $"SELECT * FROM logica_file({Duck.Literal(file)}, {Duck.Literal(g.Goal)}, import_root := {Duck.Literal(root)}{run});\n")));
        Assert.Equal("", errors);
        Assert.Equal(goals.Select(static g => g.Value), lines);
    }

    public static TheoryData<int, string> DocumentExamples()
    {
        var data = new TheoryData<int, string>();
        for (int i = 0; i < ParseDocument().Count; i++)
        {
            foreach (string run in Runs)
            {
                data.Add(i, run);
            }
        }

        return data;
    }

    // The examples of docs/extensions.md: each ```logica block whose first line is "# goal: P", run through logica with
    // the import root corpus/logica, gives the rows of the ```text block after it, in any order.
    [Theory]
    [MemberData(nameof(DocumentExamples))]
    public void TheDocumentsExampleIsRight(int index, string run)
    {
        var (goal, program, expected) = ParseDocument()[index];
        string root = Path.Combine(Corpus.RepositoryRoot, "corpus", "logica");
        var (lines, errors) = Duck.Run($"SELECT * FROM logica({Duck.Literal(program)}, {Duck.Literal(goal)}, import_root := {Duck.Literal(root)}{run});\n");
        Assert.Equal("", errors);
        Assert.Equal(
            expected.Split('\n').Select(static l => l.TrimEnd()).Where(static l => l.Length > 0).Order(StringComparer.Ordinal),
            lines.Order(StringComparer.Ordinal));
    }

    // The functions and aggregates are there, by the reference's names, and a NULL argument gives NULL.
    [Fact]
    public void TheFunctionsAreDuckDbs()
    {
        var (lines, errors) = Duck.Run(
            "SELECT TimelineRender(TimelineUnion([{'arg': 1, 'value': 3}], [{'arg': 2.5, 'value': 4}]));\n"
            + "SELECT TimelineRender(TimelineUnionAgg(x)) FROM (VALUES ([{'arg': 1.0, 'value': 2.0}]), (NULL), ([{'arg': 2.0, 'value': 3.0}])) t(x);\n"
            + "SELECT TkpProbability(TkpTop([{'facts': [{'predicate': 'E', 'args': '1', 'probability': 0.5}]}, {'facts': [{'predicate': 'E', 'args': '2', 'probability': 0.5}]}], 4));\n"
            + "SELECT TkpTop(NULL, 2) IS NULL;\n"
            + "SELECT list_transform(MergeKV(x), lambda e: e.arg || ':' || e.value) FROM (VALUES ([{'arg': 'a', 'value': 1.0}]), ([{'arg': 'a', 'value': 2.0}])) t(x);\n");
        Assert.Equal("", errors);
        Assert.Equal(["1->4", "1->3", "0.75", "true", "['a:3.0']"], lines);
    }

    private static List<(string Goal, string Program, string Expected)> ParseDocument()
    {
        string text = File.ReadAllText(Path.Combine(Corpus.RepositoryRoot, "docs", "extensions.md")).Replace("\r\n", "\n", StringComparison.Ordinal);
        return [.. Example().Matches(text).Select(static m => (m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value))];
    }

    [GeneratedRegex(@"```logica\n(?=# goal: (\w+)\n)(.*?)```\s*(?:[^`]*?)```text\n(.*?)```", RegexOptions.Singleline)]
    private static partial Regex Example();

    // The rows of an ASCII table of the reference's goldens, without its header.
    private static List<string> Golden(string path) =>
        [.. File.ReadAllLines(path)
            .Where(static l => l.StartsWith('|'))
            .Skip(1)
            .Select(static l => string.Join('|', l.Trim('|').Split('|').Select(static c => c.Trim())))];
}
