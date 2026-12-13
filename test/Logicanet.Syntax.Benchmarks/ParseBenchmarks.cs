using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;

namespace Logicanet.Syntax.Benchmarks;

/// <summary>Programs from the Logica checkout: LOGICA_ROOT, default D:\repos\logica.</summary>
internal static class Corpus
{
    public static string Root { get; } = Environment.GetEnvironmentVariable("LOGICA_ROOT") ?? @"D:\repos\logica";

    public static ParseOptions Options { get; } =
        new ParseOptions { ImportRoots = [""], FileSystem = new PhysicalFileSystem(Root) };

    public static string Read(string path) => PhysicalFileSystem.ReadLikePython(Path.Combine(Root, path));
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
/// All 310 files, parsed and written as JSON, as the correspondence test does (files that fail count too). The
/// reference parser alone takes 29 s for them (tools/reference/dump_parse.py).
/// </summary>
[MemoryDiagnoser]
public class ParseCorpusBenchmarks
{
    private string[] sources = [];

    [GlobalSetup]
    public void Setup() =>
        sources = [.. Directory.EnumerateFiles(Corpus.Root, "*.l", SearchOption.AllDirectories)
            .Where(static path => !path.Contains(Path.DirectorySeparatorChar + ".", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .Select(PhysicalFileSystem.ReadLikePython)];

    [Benchmark]
    public int ParseCorpus()
    {
        int length = 0;
        foreach (string source in sources)
        {
            try
            {
                length += AstJsonWriter.Write(LogicaParser.ParseFile(source, Corpus.Options).Rules).Length;
            }
            catch (LogicaParseException)
            {
                length++;
            }
        }

        return length;
    }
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
    public static void Main(string[] args) => BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args);
}
