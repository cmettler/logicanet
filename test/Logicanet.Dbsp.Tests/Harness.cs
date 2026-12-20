using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using DbspNet.Core.Algebra;
using DbspNet.Core.Collections;
using DbspNet.Sql.Compiler;
using DbspNet.Sql.Plan;
using Logicanet.Compiler.Algebra;
using Logicanet.Compiler.Core;
using Logicanet.Compiler.Dbsp;
using Logicanet.Compiler.Model;
using Logicanet.Compiler.Sql;
using Logicanet.Compiler.Tests;
using Logicanet.Compiler.Types;
using Logicanet.Syntax;
using DbspSqlType = DbspNet.Sql.TypeSystem.SqlType;

namespace Logicanet.Dbsp.Tests;

/// <summary>A corpus program as both lowerings take it.</summary>
internal sealed record Built(CoreProgram Core, ProgramModel Model, ProgramTypes Types, ProgramAlgebra Algebra, string ImportRoot);

/// <summary>
/// What the corpus tests share: the oracle's goals, a program built for DuckDB, and DbspNet's rows rendered as DuckDB
/// renders rung 7's (each row as literals of the columns' types, then DuckDB's JSON of the row).
/// </summary>
internal static partial class Harness
{
    /// <summary>The goals the reference ran whose results are reproducible (not volatile, and the reference's two runs
    /// agree).</summary>
    public static List<string>? Goals(string name)
    {
        Assert.True(name != Corpus.Missing, Corpus.Instructions);
        int slash = name.IndexOf('/', StringComparison.Ordinal);
        string path = Path.Combine(Corpus.ReferenceDirectory, "results-own", name[..slash], name[(slash + 1)..] + ".json");
        if (!File.Exists(path))
        {
            return null;
        }

        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path), new JsonDocumentOptions { MaxDepth = 4096 });
        return [.. document.RootElement.GetProperty("goals").EnumerateArray()
            .Where(static g => g.GetProperty("outcome").GetString() == "ok"
                && !(g.TryGetProperty("volatile", out JsonElement v) && v.GetBoolean())
                && (g.TryGetProperty("second", out JsonElement s) ? s.GetString() : "same") is not ("differs" or "lists"))
            .Select(static g => g.GetProperty("goal").GetString()!)];
    }

    /// <summary>A program's text as a DuckDB program; <paramref name="change"/> edits its core program first, and
    /// <paramref name="tables"/> are the column types of its tables (<see cref="ProgramTypes.Infer"/>).</summary>
    public static Built BuildText(string text, Func<CoreProgram, CoreProgram>? change = null, IEnumerable<PredicateSignature>? tables = null)
    {
        CoreProgram core = CoreLowering.Lower(LogicaParser.ParseFile("@Engine(\"duckdb\");\n" + text).Rules);
        if (change is not null)
        {
            core = change(core);
        }

        ProgramModel model = ProgramModel.Build(core);
        ProgramTypes types = ProgramTypes.Infer(model, tables);
        return new Built(core, model, types, new ProgramAlgebra(model, types), Directory.GetCurrentDirectory());
    }

    /// <summary>A corpus program as a DuckDB program; <paramref name="change"/> edits its core program first, and
    /// <paramref name="tables"/> are the column types of its tables (<see cref="ProgramTypes.Infer"/>).</summary>
    public static Built Build(string name, Func<CoreProgram, CoreProgram>? change = null, IEnumerable<PredicateSignature>? tables = null)
    {
        var (path, importRoot) = Corpus.Location(name);
        string text = EngineOf().Replace(PhysicalFileSystem.ReadLikePython(path), "@Engine(\"duckdb\"");
        var options = new ParseOptions { ImportRoots = [""], FileSystem = new PhysicalFileSystem(importRoot) };
        CoreProgram core = CoreLowering.Lower(LogicaParser.ParseFile(text, options).Rules);
        if (change is not null)
        {
            core = change(core);
        }

        ProgramModel model = ProgramModel.Build(core);
        ProgramTypes types = ProgramTypes.Infer(model, tables);
        return new Built(core, model, types, new ProgramAlgebra(model, types), importRoot);
    }

    /// <summary>A goal on DbspNet, stepped once, against rung 7's plan of it run on DuckDB: "ok", or what went wrong
    /// first: "logicanet: …", "dbspnet &lt;exception&gt;: …", "header: …", "rows: …".</summary>
    /// <summary>The options a goal's program compiles with: DOUBLE sums exact, so a goal's rows after a sequence
    /// of changes are those of its data, whatever the sequence.</summary>
    public static CompileOptions Options { get; } = new() { ExactDoubleSums = true };

    /// <summary><paramref name="program"/> compiled by DbspNet, its goal the only output, in DuckDB's dialect (the
    /// text of a DOUBLE or a BOOLEAN DuckDB's).</summary>
    public static CompiledProgram Compile(DbspProgram program) =>
        SqlProgram.Compile(
            program.Statements, new HashSet<string>([program.Output!], StringComparer.Ordinal), options: Options,
            dialect: DbspNet.Sql.TypeSystem.SqlDialect.DuckDb);

    /// <summary>The columns of <paramref name="view"/> of a DbspNet program as DbspNet types them, compiled as
    /// <see cref="Compile"/> compiles: what <see cref="DbspCompiler.ViewColumns"/> asks a host.</summary>
    public static IReadOnlyList<ColumnType> ViewColumns(IReadOnlyList<string> statements, string view) =>
        [.. SqlProgram.Compile(
                statements, new HashSet<string>([view], StringComparer.Ordinal), options: Options,
                dialect: DbspNet.Sql.TypeSystem.SqlDialect.DuckDb)
            .Outputs[view].Schema.Columns.Select(static c => new ColumnType(c.Name, c.Type.Name))];

    public static string Outcome(ExecutionPlan plan, DbspProgram program, string importRoot)
    {
        if (program.Error is not null)
        {
            return "logicanet: " + program.Error.Message;
        }

        using var host = new DuckDbHost(importRoot);
        PlanRunner.Run(plan, host);
        string result = SqlPrinter.Print(plan.Result!);
        List<ColumnType> columns = host.DescribeQuery(result);
        List<string> theirs = [.. host.Lines($"SELECT CAST(to_json(t) AS VARCHAR) FROM ({result}) AS t").Select(static r => r ?? "null")];

        CompiledProgram compiled;
        try
        {
            compiled = Harness.Compile(program);
            compiled.Step();
        }
        catch (Exception e)
        {
            return $"dbspnet {e.GetType().Name}: {e.Message}";
        }

        ProgramOutput output = compiled.Outputs[program.Output!];
        string[] header = [.. output.Schema.Columns.Select(static c => c.Name)];
        if (!header.SequenceEqual(columns.Select(static c => c.Name), StringComparer.OrdinalIgnoreCase))
        {
            return $"header: {string.Join(", ", columns.Select(static c => c.Name))} against {string.Join(", ", header)}";
        }

        try
        {
            return Compare(theirs, Json(host, output.CurrentView, output.Schema, columns));
        }
        catch (Exception e)
        {
            return $"rows {e.GetType().Name}: {e.Message}";
        }
    }

    /// <summary>The rows of a DbspNet output as DuckDB's JSON of each row: each row's values as literals cast to
    /// <paramref name="columns"/>' types, repeated by its weight. A negative weight is an error.</summary>
    public static List<string> Json(DuckDbHost host, ZSet<StructuralRow, Z64> view, Schema schema, IReadOnlyList<ColumnType> columns)
    {
        var rows = new List<string>();
        foreach (var (row, weight) in view)
        {
            if (weight.Value < 0)
            {
                throw new InvalidOperationException($"a row of weight {weight.Value}");
            }

            string values = "(" + string.Join(", ", Enumerable.Range(0, row.Count)
                .Select(i => $"CAST({Literal(row[i], schema[i].Type)} AS {columns[i].Type})")) + ")";
            for (long n = 0; n < weight.Value; n++)
            {
                rows.Add(values);
            }
        }

        string names = string.Join(", ", columns.Select(static c => SqlPrinter.Name(c.Name)));
        var lines = new List<string>();
        foreach (var chunk in rows.Chunk(500))
        {
            lines.AddRange(host.Lines($"SELECT CAST(to_json(t) AS VARCHAR) FROM (VALUES {string.Join(", ", chunk)}) AS t({names})")
                .Select(static r => r ?? "null"));
        }

        return lines;
    }

    /// <summary>A DbspNet value as a DuckDB literal of its DbspNet type.</summary>
    public static string Literal(object? value, DbspSqlType type) => value switch
    {
        null => "NULL",
        StructuralRow list when type is DbspNet.Sql.TypeSystem.SqlListType l =>
            "[" + string.Join(", ", Enumerable.Range(0, list.Count).Select(i => Literal(list[i], l.Element))) + "]",
        StructuralRow record when type is DbspNet.Sql.TypeSystem.SqlStructType s =>
            "{" + string.Join(", ", s.Fields.Select((f, i) => $"{Quote(f.Name)}: {Literal(record[i], f.Type)}")) + "}",
        bool b => b ? "true" : "false",
        double d when double.IsNaN(d) || double.IsInfinity(d) => $"CAST('{d.ToString(CultureInfo.InvariantCulture)}' AS DOUBLE)",
        double d => $"CAST({d.ToString("R", CultureInfo.InvariantCulture)} AS DOUBLE)",
        float f => $"CAST({f.ToString("R", CultureInfo.InvariantCulture)} AS FLOAT)",
        sbyte or byte or short or int or long or Int128 => Convert.ToString(value, CultureInfo.InvariantCulture)!,

        // A DECIMAL's value is its unscaled integer; the scale is the type's.
        Clast.DatabaseDecimal.Values.Decimal128 when type is DbspNet.Sql.TypeSystem.SqlDecimalType d =>
            Scaled(Convert.ToString(value, CultureInfo.InvariantCulture)!, d.Scale),
        _ => Quote(Convert.ToString(value, CultureInfo.InvariantCulture)!),
    };

    /// <summary>"ok" when the bags agree, "ok, lists in another order" when they agree once every list is sorted (a
    /// list aggregated without an order: SQL leaves the order open, DuckDB keeps the input's, DbspNet sorts), else
    /// where they differ first.</summary>
    public static string Compare(List<string> theirs, List<string> ours)
    {
        theirs.Sort(StringComparer.Ordinal);
        ours.Sort(StringComparer.Ordinal);
        if (theirs.SequenceEqual(ours))
        {
            return "ok";
        }

        // DbspNet does not tell -0.0 from 0.0 (row equality makes them one value, as Feldera's); SQL's = does not either.
        if (theirs.Select(ZeroUnsigned).Order(StringComparer.Ordinal).SequenceEqual(ours.Select(ZeroUnsigned).Order(StringComparer.Ordinal)))
        {
            return "ok, -0.0 as 0.0";
        }

        if (theirs.Select(ListsSorted).Order(StringComparer.Ordinal).SequenceEqual(ours.Select(ListsSorted).Order(StringComparer.Ordinal)))
        {
            return "ok, lists in another order";
        }

        // A DOUBLE summed incrementally depends on the order of the changes in its last bits; DuckDB sums anew.
        if (theirs.Select(Rounded).Order(StringComparer.Ordinal).SequenceEqual(ours.Select(Rounded).Order(StringComparer.Ordinal)))
        {
            return "ok, doubles equal to 12 digits";
        }

        int at = Enumerable.Range(0, Math.Min(theirs.Count, ours.Count)).FirstOrDefault(i => theirs[i] != ours[i], Math.Min(theirs.Count, ours.Count));
        return $"rows: {theirs.Count} against {ours.Count}, first at {at}: rung 7 {(at < theirs.Count ? theirs[at] : "-")}; dbspnet {(at < ours.Count ? ours[at] : "-")}";
    }

    /// <summary>
    /// Checks a program's outcomes (lines <c>program, goal, outcome</c>, tab-separated) against the committed ledger
    /// <c>Expected/<paramref name="ledger"/></c>, so that a goal that starts or stops working on DbspNet is seen. With
    /// <c>LOGICANET_WRITE_DBSP=1</c> the ledger is rewritten instead.
    /// </summary>
    public static void Check(string ledger, string program, string lines)
    {
        string path = Path.Combine(Corpus.RepositoryRoot, "test", "Logicanet.Dbsp.Tests", "Expected", ledger);
        string prefix = program + "\t";
        lock (ReportLock)
        {
            List<string> all = File.Exists(path) ? [.. File.ReadAllLines(path)] : [];
            if (Environment.GetEnvironmentVariable("LOGICANET_WRITE_DBSP") == "1")
            {
                all.RemoveAll(l => l.StartsWith(prefix, StringComparison.Ordinal));
                all.AddRange(lines.Split('\n', StringSplitOptions.RemoveEmptyEntries));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllLines(path, all.Order(StringComparer.Ordinal));
                return;
            }

            string expected = string.Join("\n", all.Where(l => l.StartsWith(prefix, StringComparison.Ordinal)));
            string actual = string.Join("\n", lines.Split('\n', StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal));
            Assert.True(
                expected == actual,
                $"{program}: the outcomes differ from Expected/{ledger} (LOGICANET_WRITE_DBSP=1 rewrites it)\nexpected:\n{expected}\nactual:\n{actual}");
        }
    }

    private static readonly Lock ReportLock = new();

    private static string ListsSorted(string json) => Sorted(JsonDocument.Parse(json).RootElement);

    private static string Rounded(string json) => Rounded(JsonDocument.Parse(json).RootElement);

    private static string Rounded(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Array => "[" + string.Join(",", e.EnumerateArray().Select(Rounded)) + "]",
        JsonValueKind.Object => "{" + string.Join(",", e.EnumerateObject().Select(p => JsonSerializer.Serialize(p.Name) + ":" + Rounded(p.Value))) + "}",
        JsonValueKind.Number when !e.TryGetInt64(out _) => e.GetDouble().ToString("G12", CultureInfo.InvariantCulture),
        _ => e.GetRawText(),
    };

    private static string ZeroUnsigned(string json) => ZeroUnsigned(JsonDocument.Parse(json).RootElement);

    private static string ZeroUnsigned(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Array => "[" + string.Join(",", e.EnumerateArray().Select(ZeroUnsigned)) + "]",
        JsonValueKind.Object => "{" + string.Join(",", e.EnumerateObject().Select(p => JsonSerializer.Serialize(p.Name) + ":" + ZeroUnsigned(p.Value))) + "}",
        JsonValueKind.Number when e.GetRawText().StartsWith('-') && e.GetDouble() == 0 => e.GetRawText()[1..],
        _ => e.GetRawText(),
    };

    private static string Sorted(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Array => "[" + string.Join(",", e.EnumerateArray().Select(Sorted).Order(StringComparer.Ordinal)) + "]",
        JsonValueKind.Object => "{" + string.Join(",", e.EnumerateObject().Select(p => JsonSerializer.Serialize(p.Name) + ":" + Sorted(p.Value))) + "}",
        _ => e.GetRawText(),
    };

    private static string Scaled(string unscaled, int scale)
    {
        if (scale == 0)
        {
            return unscaled;
        }

        bool negative = unscaled.StartsWith('-');
        string digits = (negative ? unscaled[1..] : unscaled).PadLeft(scale + 1, '0');
        return (negative ? "-" : string.Empty) + digits[..^scale] + "." + digits[^scale..];
    }

    private static string Quote(string text) => "'" + text.Replace("'", "''", StringComparison.Ordinal) + "'";

    [GeneratedRegex(@"@Engine\(\s*""[^""]*""")]
    private static partial Regex EngineOf();
}
