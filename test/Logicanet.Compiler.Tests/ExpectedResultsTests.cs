using System.Text;
using System.Text.Json;
using Logicanet.Compiler.Algebra;
using Logicanet.Compiler.Model;
using Logicanet.Compiler.Sql;
using Logicanet.Compiler.Types;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Tests;

/// <summary>
/// Results Logicanet must give where the corpus oracle (ResultsCorrespondenceTests) has none, from the review of the
/// deferred items (docs/deferred.md): one JSON file per program in <c>Expected/</c>, in the format of
/// <c>tools/reference/dump_results.py</c>, with a <c>why</c>. Its program is a corpus program (<c>corpus</c> parse or
/// quirks) or the <c>.l</c> file beside it (<c>corpus</c> expected). The goals are compiled, run on DuckDB 2.0.1 and
/// compared as the corpus oracle's are.
/// </summary>
public sealed class ExpectedResultsTests
{
    public static TheoryData<string> Files() =>
        new(Directory.GetFiles(Corpus.ExpectedDirectory, "*.json").Select(static f => Path.GetFileName(f)).Order(StringComparer.Ordinal));

    [Theory]
    [MemberData(nameof(Files))]
    public void ResultsAreExpected(string file)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(Corpus.ExpectedDirectory, file)));
        JsonElement expected = document.RootElement;
        Assert.False(string.IsNullOrWhiteSpace(expected.GetProperty("why").GetString()), "Every expectation says why it is there.");
        string corpus = expected.GetProperty("corpus").GetString()!;
        string program = expected.GetProperty("program").GetString()!;
        ProgramModel model = corpus == "expected"
            ? TypesCorrespondenceTests.DuckDbModel(
                LogicaParser.ParseFile(PhysicalFileSystem.ReadLikePython(Path.Combine(Corpus.ExpectedDirectory, program))).Rules)
            : TypesCorrespondenceTests.Model($"{corpus}/{program}");
        ProgramTypes types = ProgramTypes.Infer(model);
        var compiler = new SqlCompiler(model, types, new ProgramAlgebra(model, types));
        var failures = new StringBuilder();
        var goals = expected.GetProperty("goals").EnumerateArray().ToList();
        Assert.NotEmpty(goals);
        foreach (JsonElement goal in goals)
        {
            ResultsCorrespondenceTests.Compare(failures, compiler, goal);
        }

        Assert.True(failures.Length == 0, failures.ToString());
    }
}
