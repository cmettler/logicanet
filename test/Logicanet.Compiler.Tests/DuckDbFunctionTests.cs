using System.Text.Json;
using Logicanet.Compiler.Algebra;
using Logicanet.Compiler.Core;
using Logicanet.Compiler.Model;
using Logicanet.Compiler.Sql;
using Logicanet.Compiler.Types;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Tests;

/// <summary>U2 (decision of 2026-12-14): DuckDB's functions, macros, aggregates and table functions called from a
/// program, on small programs; the guide's examples are <see cref="DocExampleTests"/>.</summary>
public sealed class DuckDbFunctionTests
{
    // A predicate of the program comes before DuckDB's function of the same name.
    [Fact]
    public void TheProgramsPredicateComesFirst()
    {
        Assert.Equal(["2.0"], Run("Hamming(x) = x + 1 :- x in [1];\nTest(Hamming(1));"));
        Assert.Equal(["1"], Run("Test(Hamming(\"ab\", \"ac\"));"));
    }

    // Logica's own function comes before DuckDB's: Range is Logica's list; lowercase range in a body is DuckDB's table.
    [Fact]
    public void LogicasOwnFunctionComesFirst()
    {
        Assert.Equal(["[0,1,2]"], Run("Test(Range(3));"));
        Assert.Equal(["0", "1", "2"], Run("Test(x) :- range(3, range: x);"));
    }

    // An unknown capitalized call is the value of a table, as in Logica; an unknown lowercase one is an error.
    [Fact]
    public void AnUnknownNameIsATableOrAnError()
    {
        Assert.Contains("FROM\n  Rating AS Rating", Sql("Test(x) :- x = Rating(\"m\");"), StringComparison.Ordinal);
        Assert.Contains("Function rating is neither one of Logica's nor one of DuckDB's", Error("Test(x) :- x = rating(\"m\");"), StringComparison.Ordinal);
    }

    // Without a host the compiler knows DuckDB 2.0.1's functions; a macro of a database comes with its catalog.
    [Fact]
    public void AMacroComesWithTheDatabasesCatalog()
    {
        const string Program = "Test(score(2, b: 3));";
        Assert.Contains("Function score is neither", Error(Program), StringComparison.Ordinal);
        Assert.Equal(["23"], Run(Program, "CREATE MACRO score(a, b := 1) AS a * 10 + b"));
    }

    [Fact]
    public void AnAggregateTakesNoNamedArgument()
    {
        Assert.Contains(
            "DuckDB's aggregate approx_count_distinct takes no named arguments",
            Error("E(1);\nTest(n? approx_count_distinct= x) distinct :- E(y), x = y;\nTest2(approx_count_distinct(1, x: 2));", "Test2"),
            StringComparison.Ordinal);
    }

    // A table function's named parameters go into the call; its other named arguments are its columns.
    [Fact]
    public void AFileIsReadWithItsOptions()
    {
        string directory = Path.Combine(Path.GetTempPath(), "logicanet-u2-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string file = Path.Combine(directory, "sales.csv").Replace('\\', '/');
            File.WriteAllText(file, "region;amount\nnorth;3\nsouth;4\nnorth;5\n");
            string program = $"Test(region, total? += amount) distinct :- read_csv(\"{file}\", header: true, sep: \";\", region:, amount:);";
            Assert.Equal(["\"north\" | 8", "\"south\" | 4"], Run(program));
            Assert.Matches(@"FROM\n  read_csv\(E'[^']*/sales\.csv', header := \w+, sep := E';'\) AS read_csv", Sql(program));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // A table function's arguments may use the other atoms and unnestings of the body, in any order written.
    [Fact]
    public void ACallIsLateral()
    {
        Assert.Equal(["0 | 0", "1 | 0", "2 | 0", "2 | 1"], Run("Test(x, y) :- range(x, range: y), x in Range(3), x > 0;\nTest(0, 0);"));
    }

    private static ProgramModel Model(string program, DuckDbCatalog? catalog) =>
        ProgramModel.Build(CoreLowering.Lower(LogicaParser.ParseFile("@Engine(\"duckdb\");\n" + program).Rules), null, catalog);

    private static ExecutionPlan Plan(string program, string goal, DuckDbCatalog? catalog = null)
    {
        ProgramModel model = Model(program, catalog);
        ProgramTypes types = ProgramTypes.Infer(model);
        return new SqlCompiler(model, types, new ProgramAlgebra(model, types), Materialization.Temporary).Compile(goal);
    }

    private static string Sql(string program)
    {
        ExecutionPlan plan = Plan(program, "Test");
        Assert.True(plan.Error is null, plan.Error?.Message);
        return SqlPrinter.Print(plan.Result!);
    }

    private static string Error(string program, string goal = "Test") =>
        Plan(program, goal).Error?.Message ?? throw new InvalidOperationException("It compiles.");

    private static List<string> Run(string program, string? setup = null)
    {
        using var host = new DuckDbHost();
        DuckDbCatalog? catalog = null;
        if (setup is not null)
        {
            host.Execute(setup);
            catalog = DuckDbCatalog.FromRows(host.FunctionRows(DuckDbCatalogTests.Rows));
        }

        ExecutionPlan plan = Plan(program, "Test", catalog);
        Assert.True(plan.Error is null, plan.Error?.Message);
        PlanRunner.Run(plan, host);
        var (_, _, rows) = host.Query(SqlPrinter.Print(plan.Result!));
        return [.. rows.Select(static r => string.Join(" | ", r.Select(static c => c.ValueKind == JsonValueKind.Undefined ? "null" : c.GetRawText()))).Order(StringComparer.Ordinal)];
    }
}
