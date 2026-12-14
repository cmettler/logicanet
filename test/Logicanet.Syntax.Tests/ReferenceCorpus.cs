using System.Globalization;
using System.Text;
using System.Text.Json;
using Logicanet.Syntax.Internal;

namespace Logicanet.Syntax.Tests;

/// <summary>
/// What the reference parser made of a corpus of <c>.l</c> files, as written by
/// <c>tools/reference/dump_parse.py</c> into <c>artifacts/reference/&lt;name&gt;/</c>: one JSON file per source
/// file and a <c>manifest.json</c> naming the source root, the reference commit and each file's outcome.
/// </summary>
internal sealed class ReferenceCorpus
{
    private static readonly Lazy<string> Root = new Lazy<string>(FindRepositoryRoot);

    private ReferenceCorpus(
        string name, string directory, string sourceRoot, string importRoot, string commit, Dictionary<string, string> outcomes)
    {
        Name = name;
        Directory = directory;
        SourceRoot = sourceRoot;
        ImportRoot = importRoot;
        Commit = commit;
        Outcomes = outcomes;
    }

    /// <summary>The repository root (the directory holding Logicanet.slnx).</summary>
    public static string RepositoryRoot => Root.Value;

    public string Name { get; }

    /// <summary>Where the reference output is.</summary>
    public string Directory { get; }

    /// <summary>Where the sources are.</summary>
    public string SourceRoot { get; }

    /// <summary>The Logica checkout: imports are resolved against it, as the reference ran with it as the current
    /// directory and an empty import root.</summary>
    public string ImportRoot { get; }

    public string Commit { get; }

    /// <summary>Source path (relative, '/') → outcome: <c>rules</c>, <c>parsing_exception</c> or <c>crash</c>.</summary>
    public IReadOnlyDictionary<string, string> Outcomes { get; }

    /// <summary>How to produce the reference output, for failure messages.</summary>
    public static string Instructions(string name, string? sources = null) =>
        $"The reference output for '{name}' is missing. Generate it with Python 3.12 from the repository root:\n"
        + $"  python -X utf8 -B tools/reference/dump_parse.py --logica D:/repos/logica "
        + (sources is null ? "" : $"--sources {sources} ")
        + $"--out artifacts/reference/{name}";

    /// <summary>The copy of the reference's programs in this repository: <c>corpus/logica</c>.</summary>
    public static string CopyRoot => Path.Combine(RepositoryRoot, "corpus", "logica");

    public static ReferenceCorpus? Load(string name)
    {
        string directory = Path.Combine(RepositoryRoot, "artifacts", "reference", name);
        string manifestPath = Path.Combine(directory, "manifest.json");
        if (!File.Exists(manifestPath))
        {
            return null;
        }

        using JsonDocument manifest = JsonDocument.Parse(File.ReadAllBytes(manifestPath));
        JsonElement root = manifest.RootElement;
        var outcomes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (JsonElement file in root.GetProperty("files").EnumerateArray())
        {
            outcomes[file.GetProperty("path").GetString()!] = file.GetProperty("outcome").GetString()!;
        }

        string reference = root.GetProperty("reference").GetString()!;
        string sources = root.TryGetProperty("sources", out JsonElement s) ? s.GetString()! : reference;
        if (name == "parse" && System.IO.Directory.Exists(CopyRoot))
        {
            // The reference's programs as this repository holds them (corpus/logica, tools/reference/copy_corpus.py).
            sources = CopyRoot;
            reference = CopyRoot;
        }

        return new ReferenceCorpus(name, directory, sources, reference, root.GetProperty("commit").GetString()!, outcomes);
    }

    /// <summary>The reference's output for <paramref name="path"/>, exactly as written.</summary>
    public string Expected(string path) => File.ReadAllText(Path.Combine(Directory, path + ".json"), Encoding.UTF8);

    /// <summary>Logicanet's output for <paramref name="path"/>, in the same format.</summary>
    /// <param name="path">The source file, relative to <see cref="SourceRoot"/>.</param>
    /// <param name="minimumMappedLength">Which statements the parser answers from a structure map: the default,
    /// 0 for all, <see cref="int.MaxValue"/> for none.</param>
    public string Actual(string path, int minimumMappedLength = Splitter.DefaultMinimumMappedLength)
    {
        string source = PhysicalFileSystem.ReadLikePython(Path.Combine(SourceRoot, path));
        var options = new ParseOptions { ImportRoots = [""], FileSystem = new PhysicalFileSystem(ImportRoot) };
        try
        {
            return AstJsonWriter.Write(LogicaParser.ParseFile(source, options, minimumMappedLength).Rules);
        }
        catch (LogicaParseException e) when (e.ReferenceCrash is null)
        {
            var (before, error, after) = e.Location.Pieces();
            var w = new PythonJsonWriter();
            w.StartObject();
            w.Key("location");
            w.StartArray();
            w.String(before);
            w.String(error);
            w.String(after);
            w.EndArray();
            w.Key("message");
            w.String(e.Message);
            w.Key("show_message");
            w.String(e.ShowMessage());
            w.EndObject();
            return w.ToString();
        }
    }

    /// <summary>Saves Logicanet's output next to the reference's, for diffing by hand.</summary>
    public string SaveActual(string path, string actual)
    {
        string target = Path.Combine(RepositoryRoot, "artifacts", "actual", Name, path + ".json");
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, actual, new UTF8Encoding(false));
        return target;
    }

    /// <summary>The first line where the two texts differ, with a little context.</summary>
    public static string FirstDifference(string expected, string actual)
    {
        string[] e = expected.Split('\n');
        string[] a = actual.Split('\n');
        int line = 0;
        while (line < e.Length && line < a.Length && e[line] == a[line])
        {
            line++;
        }

        var builder = new StringBuilder();
        builder.Append(CultureInfo.InvariantCulture, $"First difference at line {line + 1} (reference {e.Length} lines, Logicanet {a.Length}).\n");
        int from = Math.Max(0, line - 3);
        builder.Append("reference:\n");
        for (int i = from; i < Math.Min(e.Length, line + 4); i++)
        {
            builder.Append(i == line ? "> " : "  ").Append(e[i]).Append('\n');
        }

        builder.Append("Logicanet:\n");
        for (int i = from; i < Math.Min(a.Length, line + 4); i++)
        {
            builder.Append(i == line ? "> " : "  ").Append(a[i]).Append('\n');
        }

        return builder.ToString();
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
