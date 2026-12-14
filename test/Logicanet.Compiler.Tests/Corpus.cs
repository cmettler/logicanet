using System.Text.Json;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Tests;

/// <summary>
/// The programs of both reference corpora that parse: the Logica checkout's <c>.l</c> files and the parser's quirk
/// corpus, as listed by the manifests of <c>tools/reference/dump_parse.py</c> (see docs/parser.md).
/// </summary>
internal static class Corpus
{
    private static readonly Lazy<string> Root = new Lazy<string>(FindRepositoryRoot);

    private static readonly Lazy<Dictionary<string, (string Source, string ImportRoot)>> Programs =
        new Lazy<Dictionary<string, (string, string)>>(Load);

    public const string Missing = "(reference output missing)";

    public static string Instructions =>
        "The corpus manifests are missing. From the repository root, with Python 3.12:\n"
        + "  python -X utf8 -B tools/reference/dump_parse.py --logica D:/repos/logica --out artifacts/reference/parse\n"
        + "  python -X utf8 -B tools/reference/dump_parse.py --logica D:/repos/logica --sources "
        + "test/Logicanet.Syntax.Tests/Quirks --out artifacts/reference/quirks";

    /// <summary>Names (<c>parse/path</c> or <c>quirks/path</c>) of the programs that parse, in ordinal order.</summary>
    public static TheoryData<string> Names() =>
        Programs.Value.Count == 0 ? [Missing] : new TheoryData<string>(Programs.Value.Keys.Order(StringComparer.Ordinal));

    public static int Count => Programs.Value.Count;

    /// <summary>Where the reference's outputs are: <c>artifacts/reference</c>.</summary>
    public static string ReferenceDirectory => Path.Combine(Root.Value, "artifacts", "reference");

    /// <summary>The expectations of Logicanet's own (ExpectedResultsTests): <c>test/Logicanet.Compiler.Tests/Expected</c>.</summary>
    public static string ExpectedDirectory => Path.Combine(Root.Value, "test", "Logicanet.Compiler.Tests", "Expected");

    /// <summary>The repository's root directory.</summary>
    public static string RepositoryRoot => Root.Value;

    /// <summary>A program's file and the root its imports are resolved against.</summary>
    public static (string Path, string ImportRoot) Location(string name)
    {
        Assert.True(name != Missing, Instructions);
        return Programs.Value[name];
    }

    public static ParsedFile Parse(string name)
    {
        Assert.True(name != Missing, Instructions);
        var (source, importRoot) = Programs.Value[name];
        var options = new ParseOptions { ImportRoots = [""], FileSystem = new PhysicalFileSystem(importRoot) };
        return LogicaParser.ParseFile(PhysicalFileSystem.ReadLikePython(source), options);
    }

    private static Dictionary<string, (string, string)> Load()
    {
        var programs = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
        foreach (string corpus in (ReadOnlySpan<string>)["parse", "quirks"])
        {
            string manifest = Path.Combine(Root.Value, "artifacts", "reference", corpus, "manifest.json");
            if (!File.Exists(manifest))
            {
                continue;
            }

            using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(manifest));
            string reference = document.RootElement.GetProperty("reference").GetString()!;
            string sources = document.RootElement.TryGetProperty("sources", out JsonElement s) ? s.GetString()! : reference;
            string copy = Path.Combine(Root.Value, "corpus", "logica");
            if (corpus == "parse" && Directory.Exists(copy))
            {
                // The reference's programs as this repository holds them (corpus/logica, tools/reference/copy_corpus.py).
                sources = copy;
                reference = copy;
            }
            foreach (JsonElement file in document.RootElement.GetProperty("files").EnumerateArray())
            {
                if (file.GetProperty("outcome").GetString() == "rules")
                {
                    string path = file.GetProperty("path").GetString()!;
                    programs[$"{corpus}/{path}"] = (Path.Combine(sources, path), reference);
                }
            }
        }

        return programs;
    }

    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Logicanet.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException($"Logicanet.slnx not found above {AppContext.BaseDirectory}.");
    }
}
