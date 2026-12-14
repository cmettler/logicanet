using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;

namespace Logicanet.Syntax.Benchmarks;

/// <summary>Logica's programs: LOGICA_ROOT, default this repository's copy, corpus/logica.</summary>
internal static class Corpus
{
    // The directory above the benchmarks' output that holds Logicanet.slnx.
    private static string FindRepository()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Logicanet.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("Logicanet.slnx not found above " + AppContext.BaseDirectory);
    }

    public static string Root { get; } = Environment.GetEnvironmentVariable("LOGICA_ROOT") ?? Path.Combine(FindRepository(), "corpus", "logica");

    /// <summary>Imports are read once and then served from memory, so that the benchmarks measure parsing, not disk.</summary>
    public static ParseOptions Options { get; } =
        new ParseOptions { ImportRoots = [""], FileSystem = new CachedFileSystem(new PhysicalFileSystem(Root)) };

    public static string Read(string path) => PhysicalFileSystem.ReadLikePython(Path.Combine(Root, path));

    /// <summary>Every .l file of the checkout, in ordinal order of path.</summary>
    public static string[] Sources() =>
        [.. Directory.EnumerateFiles(Root, "*.l", SearchOption.AllDirectories)
            .Where(static path => !path.Contains(Path.DirectorySeparatorChar + ".", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .Select(PhysicalFileSystem.ReadLikePython)];

    /// <summary>Parses every source; files that fail count too. Returns a number that depends on the result.</summary>
    public static int ParseAll(string[] sources, int minimumMappedLength = -1)
    {
        int rules = 0;
        foreach (string source in sources)
        {
            try
            {
                rules += (minimumMappedLength < 0
                    ? LogicaParser.ParseFile(source, Options)
                    : LogicaParser.ParseFile(source, Options, minimumMappedLength)).Rules.Length;
            }
            catch (LogicaParseException)
            {
                rules++;
            }
        }

        return rules;
    }
}

/// <summary>Reads each file once.</summary>
internal sealed class CachedFileSystem(ILogicaFileSystem inner) : ILogicaFileSystem
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string?> texts = new System.Collections.Concurrent.ConcurrentDictionary<string, string?>(StringComparer.Ordinal);

    public bool FileExists(string path) => Text(path) is not null;

    public string ReadAllText(string path) => Text(path) ?? throw new FileNotFoundException(path);

    private string? Text(string path) => texts.GetOrAdd(path, p => inner.FileExists(p) ? inner.ReadAllText(p) : null);
}

/// <summary>One file of each shape.</summary>
[MemoryDiagnoser]
public class ParseFileBenchmarks
{
    private string text = "";

    /// <summary>Typical (1.3 KB), DNF-heavy (2 KB, one rule becomes 16), largest (8 KB), long rules (5 KB).</summary>
    [Params(
        "integration_tests/arg_min_max_test.l",
        "integration_tests/disjunction_test.l",
        "integration_tests/neural/neural_animal_fights.l",
        "docs/robots/searcher6.l")]
    public string File { get; set; } = "";

    [GlobalSetup]
    public void Setup() => text = Corpus.Read(File);

    [Benchmark]
    public ParsedFile Parse() => LogicaParser.ParseFile(text, Corpus.Options);
}

/// <summary>
/// All 310 files. The reference parser alone takes 29 s for them (tools/reference/dump_parse.py).
/// </summary>
[MemoryDiagnoser]
public class ParseCorpusBenchmarks
{
    private string[] sources = [];
    private ParsedFile[] parsed = [];

    [GlobalSetup]
    public void Setup()
    {
        sources = Corpus.Sources();
        var files = new List<ParsedFile>();
        foreach (string source in sources)
        {
            try
            {
                files.Add(LogicaParser.ParseFile(source, Corpus.Options));
            }
            catch (LogicaParseException)
            {
            }
        }

        parsed = [.. files];
    }

    /// <summary>Parsing only.</summary>
    [Benchmark]
    public int ParseCorpus() => Corpus.ParseAll(sources);

    /// <summary>Writing the parsed trees as the reference's JSON, as the correspondence tests do.</summary>
    [Benchmark]
    public int WriteCorpusJson()
    {
        int length = 0;
        foreach (ParsedFile file in parsed)
        {
            length += AstJsonWriter.Write(file.Rules).Length;
        }

        return length;
    }
}

/// <summary>Which statements get a structure map: all (0), the default (64), longer ones only, or none.</summary>
[MemoryDiagnoser]
public class MappedLengthBenchmarks
{
    private string[] sources = [];

    [Params(0, 32, 64, 128, 256, int.MaxValue)]
    public int MinimumMappedLength { get; set; }

    [GlobalSetup]
    public void Setup() => sources = Corpus.Sources();

    [Benchmark]
    public int ParseCorpus() => Corpus.ParseAll(sources, MinimumMappedLength);
}

/// <summary>The shapes where the reference's algorithm is quadratic (report 01 §4): long infix chains and deep
/// nesting. The reference takes 1.53 s for an 80-term chain and 0.37 s for depth 80.</summary>
[MemoryDiagnoser]
public class ParseScalingBenchmarks
{
    public enum Shape
    {
        /// <summary><c>x == a + a + ... + a</c>, N terms.</summary>
        InfixChain,

        /// <summary><c>x == F(F(...F(a)...))</c>, depth N.</summary>
        Nesting,

        /// <summary><c>Q(x) :- T1(x), ..., TN(x)</c>, for contrast: linear in the reference too.</summary>
        Conjunction,
    }

    private string text = "";

    [Params(Shape.InfixChain, Shape.Nesting, Shape.Conjunction)]
    public Shape Kind { get; set; }

    [Params(25, 50, 100, 200)]
    public int N { get; set; }

    [GlobalSetup]
    public void Setup() =>
        text = Kind switch
        {
            Shape.InfixChain => $"Q(x) :- T(a), x == {string.Join(" + ", Enumerable.Repeat("a", N))};",
            Shape.Nesting => $"Q(x) :- T(a), x == {string.Concat(Enumerable.Repeat("F(", N))}a{new string(')', N)};",
            _ => $"Q(x) :- {string.Join(", ", Enumerable.Range(1, N).Select(static i => $"T{i}(x)"))};",
        };

    [Benchmark]
    public ParsedFile Parse() => LogicaParser.ParseFile(text);
}

public static class Program
{
    /// <summary>BenchmarkDotNet's command line, or <c>allocations [rounds]</c> for <see cref="AllocationProfile"/>.</summary>
    public static void Main(string[] args)
    {
        if (args is ["allocations", ..])
        {
            AllocationProfile.Run(args.Length > 1 ? int.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture) : 30);
            return;
        }

        BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args);
    }
}
