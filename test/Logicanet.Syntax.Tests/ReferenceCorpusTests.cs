using System.Text.Json;
using Logicanet.Syntax.Internal;

namespace Logicanet.Syntax.Tests;

/// <summary>
/// Correspondence with the reference parser: for every <c>.l</c> file of the Logica checkout, the syntax tree
/// printed as JSON equals the reference's <c>logica.py &lt;file&gt; parse</c> output byte for byte, and a file the
/// reference rejects is rejected with the same message, location and <c>ShowMessage()</c> text.
/// </summary>
public sealed class ReferenceCorpusTests
{
    private const string Missing = "(reference output missing)";

    private const string QuirkSources = "test/Logicanet.Syntax.Tests/Quirks";

    private static readonly Lazy<ReferenceCorpus?> Logica = new Lazy<ReferenceCorpus?>(() => ReferenceCorpus.Load("parse"));

    private static readonly Lazy<ReferenceCorpus?> Quirks = new Lazy<ReferenceCorpus?>(() => ReferenceCorpus.Load("quirks"));

    public static TheoryData<string> LogicaFiles() => Files(Logica.Value);

    /// <summary>Small programs aimed at the quirks of report 01 §7.4 and at the error paths; half of them fail.</summary>
    public static TheoryData<string> QuirkFiles() => Files(Quirks.Value);

    [Theory]
    [MemberData(nameof(LogicaFiles))]
    public void ParsesLikeTheReference(string path)
    {
        Assert.True(path != Missing && Logica.Value is not null, ReferenceCorpus.Instructions("parse"));
        Check(Logica.Value!, path);
    }

    [Theory]
    [MemberData(nameof(QuirkFiles))]
    public void ParsesQuirksLikeTheReference(string path)
    {
        Assert.True(path != Missing && Quirks.Value is not null, ReferenceCorpus.Instructions("quirks", QuirkSources));
        Check(Quirks.Value!, path);
    }

    [Fact]
    public void TheQuirkCorpusIsCurrent()
    {
        ReferenceCorpus corpus = Quirks.Value ?? throw new InvalidOperationException(ReferenceCorpus.Instructions("quirks", QuirkSources));
        string[] sources = [.. Directory.EnumerateFiles(Path.Combine(ReferenceCorpus.RepositoryRoot, QuirkSources), "*.l")
            .Select(Path.GetFileName).Order(StringComparer.Ordinal)!];
        Assert.Equal(sources, corpus.Outcomes.Keys.Order(StringComparer.Ordinal));
    }

    private static TheoryData<string> Files(ReferenceCorpus? corpus) =>
        corpus is null ? [Missing] : new TheoryData<string>(corpus.Outcomes.Keys.Order(StringComparer.Ordinal));

    /// <summary>The parser answers splitting questions from a structure map where it can, by re-traversing
    /// otherwise; both paths alone must reproduce the reference too.</summary>
    public static TheoryData<string, string> LogicaFilesOnEachPath() => FilesOnEachPath(Logica.Value);

    public static TheoryData<string, string> QuirkFilesOnEachPath() => FilesOnEachPath(Quirks.Value);

    [Theory]
    [MemberData(nameof(LogicaFilesOnEachPath))]
    public void ParsesLikeTheReferenceOnEachPath(string path, string splitting)
    {
        Assert.True(path != Missing && Logica.Value is not null, ReferenceCorpus.Instructions("parse"));
        Check(Logica.Value!, path, MinimumMappedLength(splitting));
    }

    [Theory]
    [MemberData(nameof(QuirkFilesOnEachPath))]
    public void ParsesQuirksLikeTheReferenceOnEachPath(string path, string splitting)
    {
        Assert.True(path != Missing && Quirks.Value is not null, ReferenceCorpus.Instructions("quirks", QuirkSources));
        Check(Quirks.Value!, path, MinimumMappedLength(splitting));
    }

    private static TheoryData<string, string> FilesOnEachPath(ReferenceCorpus? corpus)
    {
        var data = new TheoryData<string, string>();
        IEnumerable<string> paths = corpus is null ? [Missing] : corpus.Outcomes.Keys.Order(StringComparer.Ordinal);
        foreach (string path in paths)
        {
            data.Add(path, "every statement mapped");
            data.Add(path, "traversal only");
        }

        return data;
    }

    private static int MinimumMappedLength(string splitting) => splitting == "traversal only" ? int.MaxValue : 0;

    [Fact]
    public void TheCorpusIsComplete()
    {
        ReferenceCorpus corpus = Logica.Value ?? throw new InvalidOperationException(ReferenceCorpus.Instructions("parse"));
        Assert.Equal(310, corpus.Outcomes.Count);
        Assert.Equal("dd47d3089332cceaec2168a5497b08e6386d307a", corpus.Commit);
    }

    private static void Check(ReferenceCorpus corpus, string path, int minimumMappedLength = Splitter.DefaultMinimumMappedLength)
    {
        string expected = corpus.Expected(path);
        if (corpus.Outcomes[path] == "crash")
        {
            // The reference raised a Python exception other than ParsingException: Logicanet must reject the file
            // and name the same exception.
            string exception = JsonDocument.Parse(expected).RootElement.GetProperty("exception").GetString()!;
            LogicaParseException e = Assert.Throws<LogicaParseException>(() => corpus.Actual(path, minimumMappedLength));
            Assert.Equal(exception, e.ReferenceCrash);
            return;
        }

        string actual = corpus.Actual(path, minimumMappedLength);
        if (!string.Equals(expected, actual, StringComparison.Ordinal))
        {
            string saved = corpus.SaveActual(path, actual);
            Assert.Fail($"{path}: Logicanet's output differs from the reference's (saved to {saved}).\n"
                + ReferenceCorpus.FirstDifference(expected, actual));
        }
    }
}
