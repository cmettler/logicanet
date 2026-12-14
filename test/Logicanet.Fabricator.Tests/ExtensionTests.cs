using Logicanet.Compiler.Tests;

namespace Logicanet.Fabricator.Tests;

/// <summary>
/// F9 (decision of 2026-12-14): the functions of the reference's example extensions (timeline, tkp, mergekv) as this
/// plugin's DuckDB functions. The reference's three integration tests that need them, which its oracle could not run
/// (the extensions are not installed there), give their golden files' rows through <c>logica_file</c> in every run
/// mode; the functions themselves are checked against the reference's Python in <c>Logicanet.Functions.Tests</c>.
/// </summary>
public sealed class ExtensionTests
{
    public static TheoryData<string, string, string> Goldens()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var (program, goal) in new[] { ("duckdb_timeline_test", "Test"), ("duckdb_tkp_test", "Test"), ("duckdb_tkp_parity_test", "Report") })
        {
            foreach (string run in new[] { "", ", run := 'execute'", ", run := 'bind'" })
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

    // The rows of an ASCII table of the reference's goldens, without its header.
    private static List<string> Golden(string path) =>
        [.. File.ReadAllLines(path)
            .Where(static l => l.StartsWith('|'))
            .Skip(1)
            .Select(static l => string.Join('|', l.Trim('|').Split('|').Select(static c => c.Trim())))];
}
