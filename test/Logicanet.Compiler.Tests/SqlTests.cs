using System.Text.Json;
using Logicanet.Compiler.Algebra;
using Logicanet.Compiler.Core;
using Logicanet.Compiler.Model;
using Logicanet.Compiler.Sql;
using Logicanet.Compiler.Types;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Tests;

/// <summary>Rung 7 on small programs run on DuckDB 2.0.1: the printer, the built-ins the reference breaks on DuckDB
/// (report 11 §7, fixed), and the decisions of 2026-12-14 (macros, loop state, fixpoint detection, stored goals).</summary>
public sealed class SqlTests
{
    [Theory]
    [InlineData("Test(Sort([3, 1, 2]));", "[1.0,2.0,3.0]")] // S1
    [InlineData("Test(x? Median= y) distinct :- y in [1, 2, 3, 10];", "2.0")] // S2, decision D6
    [InlineData("Test(ToString(DateAddDay(\"2020-01-01\", 4)));", "\"2020-01-05\"")] // S3: a DATE
    [InlineData("Test(DateDiffDay(\"2020-01-05\", \"2020-01-01\"));", "4")] // S4
    [InlineData("Test(x? SomeValue= y) distinct :- y in [null, 7];", "7.0")] // S5
    [InlineData("Test(RangeOf([\"a\", \"b\", \"c\"]));", "[0,1,2]")] // S6
    [InlineData("Test(Unique([3, 1, 3, 2]));", "[1.0,2.0,3.0]")] // S7
    [InlineData("Test(ToString(TimestampAddDays(\"2020-01-01\", 4)));", "\"2020-01-05 00:00:00\"")] // S8: a TIMESTAMP
    [InlineData("@Recursive(T, 3);\nT(x) distinct :- x = strptime(\"2020-01-01\", \"%Y-%m-%d\");\nT(TimestampAddDays(t, 1)) distinct :- T(t);\n"
        + "Test(ToString(Max{t :- T(t)}));", "\"2020-01-04 00:00:00\"")] // S8 in a loop: the state's untyped column is NULL (S21)
    [InlineData("Test(x? ++= y) distinct :- y in [\"ab\"];", "\"ab\"")] // S9: no arrow lambda on 2.0.1
    [InlineData("Test(Size(Range(x))) :- x in [3];", "3")] // S15
    [InlineData("Test(from: 1, end: 2);", "1 | 2")] // S13: keyword columns
    [InlineData("Test({from: 1, end: \"e\"});", "{\"from\":1,\"end\":\"e\"}")] // S13: keyword fields
    [InlineData("Test(LogicalOr{x :- x in [true, false]});", "true")] // D7
    public void BuiltInsWork(string program, string expected)
    {
        Assert.Equal([expected], Run(program, "Test").Rows);
    }

    [Theory]
    [InlineData("Test(FarmFingerprint(\"a\"));", "Function FarmFingerprint is not supported by DuckDB dialect.")] // D7
    [InlineData("Test(x) :- PrintToConsole(\"hi\"), x = 1;", "PrintToConsole needs a host that offers it; DuckDB has no such function.")] // D9
    [InlineData("Test({});", "An empty record has no value in DuckDB.")] // S26
    public void WhatDuckDbCannotDoIsAnError(string program, string message)
    {
        Assert.Equal(message, Compile(program, "Test").Error?.Message);
    }

    // F8 (out of scope): a goal that needs what a @NeuralTarget learns, or a recursion of mode "neural" or "socratic", is
    // an error; before, the first ran with the unlearned values, the second never ended, the third failed on injection.
    // A goal that needs none of it compiles and runs.
    private const string Learning =
        "W(x) = 0.0 :- x in [1, 2];\nP(x) = 1.0 / (1.0 + Exp(-W(x))) :- x in [1, 2];\nLoss() += -Log(P(x)) :- x in [1, 2];\n"
        + "@NeuralTarget(Loss, learn: [W], steps: 10, learning_rate: 0.1);\nTest(x, p: P(x)) :- x in [1, 2];\nOther(x) :- x in [3];\n";

    [Theory]
    [InlineData(Learning, "Test", "The goal Test needs W, learned by @NeuralTarget(Loss); neural Logica is not supported.")]
    [InlineData(Learning, "W", "The goal W is learned by @NeuralTarget(Loss); neural Logica is not supported.")]
    [InlineData(Learning, "Loss", "The goal Loss is the loss of @NeuralTarget(Loss); neural Logica is not supported.")]
    [InlineData("@Recursive(V, mode: \"neural\");\nV(x) Max= 0 :- x in [1, 2];\nV(x) Max= Least(V(x) + 1, 5) :- x in [1, 2];\nTest(x, v) :- v = V(x);",
        "Test", "The goal Test needs V, recursive with mode \"neural\"; neural Logica is not supported.")]
    [InlineData("@Recursive(P, mode: \"socratic\");\nE(1, 2);\nE(2, 3);\nP(a, b) distinct :- E(a, b);\nP(a, c) distinct :- P(a, b), P(b, c);\nTest(a, b) :- P(a, b);",
        "Test", "The goal Test needs P, recursive with mode \"socratic\"; Socrates' recursion engine is not supported.")]
    public void NeuralAndSocraticAreErrors(string program, string goal, string message)
    {
        Assert.Equal(message, Compile(program, goal).Error?.Message);
    }

    [Fact]
    public void AGoalBesideANeuralTargetRuns()
    {
        Assert.Equal(["3.0"], Run(Learning, "Other").Rows);
    }

    // D8: a function of @CompileAsUdf is a macro.
    [Fact]
    public void AFunctionIsAMacro()
    {
        const string Program = "F(x) --> 2 * x;\nG(a:, b:) --> a + b;\nTest(F(3), G(a: 1, b: 2));";
        ExecutionPlan plan = Compile(Program, "Test");
        Assert.Contains(plan.Setup, static s => SqlPrinter.Print(s).StartsWith("CREATE OR REPLACE TEMP MACRO F(x) AS", StringComparison.Ordinal));
        Assert.Equal(["6 | 3"], Run(Program, "Test").Rows);
        Assert.Single(Compile(Program, "F").Setup);
    }

    // D1: fixpoint detection compares every member; the reference stops on M alone and returns M = {1}.
    [Fact]
    public void FixpointDetectionWaitsForEveryMember()
    {
        const string Program = "@Recursive(M, -1, satellites: [C]);\nC() = 0 :- ~C();\nC() = C() + 1 :- C() < 10;\n"
            + "C() = 10 :- C() >= 10;\nM(1) distinct;\nM(x) distinct :- M(x);\nM(2) distinct :- C() >= 5;\nTest(x) :- M(x);";
        Assert.Equal(["1", "2"], Run(Program, "Test").Rows.Order(StringComparer.Ordinal));
    }

    // D3 and D3 of rung 7: a stored goal is a table; a loop's state is temporary and gone afterwards.
    [Fact]
    public void StoredTablesStayAndLoopStateGoes()
    {
        const string Program = "@Ground(G);\nG(x) :- x in [1, 2];\n@Recursive(N, 5);\nN(0);\nN(x + 1) :- N(x), x < 3;\nTest(x) :- N(x);";
        using var host = new DuckDbHost();
        ExecutionPlan stored = Compile(Program, "G");
        PlanRunner.Run(stored, host);
        Assert.Equal(2, host.Query(SqlPrinter.Print(stored.Result!)).Rows.Count);
        ExecutionPlan loop = Compile(Program, "Test");
        PlanRunner.Run(loop, host);
        Assert.Equal(4, host.Query(SqlPrinter.Print(loop.Result!)).Rows.Count);
        foreach (SqlStatement drop in loop.Cleanup)
        {
            host.Execute(SqlPrinter.Print(drop));
        }

        var tables = host.Query("SELECT schema_name || '.' || table_name AS t FROM duckdb_tables()").Rows.Select(static r => r[0].GetString());
        Assert.Equal(["logica_home.G"], tables);
    }

    // Materialization.Temporary (the adapter's logica(), decision of 2026-12-14): a stored relation is a temporary
    // table, dropped with the loop state, and nothing is copied to a file; the rows are the same.
    [Fact]
    public void TemporaryMaterializationLeavesNothing()
    {
        string file = Path.Combine(Path.GetTempPath(), $"logicanet-{Guid.NewGuid():N}.csv");
        string program = $"@Ground(G, copy_to_file: \"{file.Replace('\\', '/')}\");\nG(x) :- x in [1, 2];\nTest(x) :- G(x);";
        using var host = new DuckDbHost();
        ExecutionPlan plan = Compile(program, "Test", materialization: Materialization.Temporary);
        Assert.DoesNotContain(plan.Units.OfType<TableUnit>().SelectMany(static u => u.Statements), static s => s is SqlCopyTo or SqlCreateTableAs { Temporary: false });
        PlanRunner.Run(plan, host);
        Assert.Equal(2, host.Query(SqlPrinter.Print(plan.Result!)).Rows.Count);
        foreach (SqlStatement drop in plan.Cleanup)
        {
            host.Execute(SqlPrinter.Print(drop));
        }

        Assert.Empty(host.Lines("SELECT table_name FROM duckdb_tables()"));
        Assert.False(File.Exists(file));
    }

    // The plan of a goal without stored tables or loops is one SELECT (what a table function returns).
    [Fact]
    public void APlanWithoutTablesIsOneStatement()
    {
        Assert.True(Compile("T(1);\nT(2);\nTest(x + 1) :- T(x);", "Test").IsSingleStatement);
        Assert.False(Compile("@Ground(T);\nT(1);\nT(2);\nTest(x + 1) :- T(x);", "Test").IsSingleStatement);
    }

    // T4 of the review (docs/deferred.md): flags end to end. A user flag overrides @DefineFlag's default and reaches
    // FlagValue, string literals, the table of a @Ground and the name of an external table; a value is data, it
    // cannot change the statement's structure (rung 6 D7).
    [Fact]
    public void FlagsReachTheStatements()
    {
        const string Program = "@DefineFlag(\"n\", \"1\");\n@DefineFlag(\"suffix\", \"a\");\n"
            + "@Ground(G, \"logica_home.g_${suffix}\");\nG(x) :- x in [1, 2];\n"
            + "Test(f: FlagValue(\"n\"), s: \"<${n}>\", x:) :- G(x);\nOutside(a:) :- `t_${suffix}`(a:);";
        Assert.Equal(["\"1\" | \"<1>\" | 1.0", "\"1\" | \"<1>\" | 2.0"], Run(Program, "Test").Rows.Order(StringComparer.Ordinal));

        var flags = new Dictionary<string, string>(StringComparer.Ordinal) { ["n"] = "it's'; DROP TABLE x; --", ["suffix"] = "b" };
        using var host = new DuckDbHost();
        ExecutionPlan plan = Compile(Program, "Test", flags);
        Assert.True(plan.Error is null, plan.Error?.Message);
        PlanRunner.Run(plan, host);
        var rows = host.Query(SqlPrinter.Print(plan.Result!)).Rows.Select(static r => string.Join(" | ", r.Select(static c => c.GetRawText())));
        Assert.Equal(["\"it's'; DROP TABLE x; --\" | \"<it's'; DROP TABLE x; -->\" | 1.0", "\"it's'; DROP TABLE x; --\" | \"<it's'; DROP TABLE x; -->\" | 2.0"], rows.Order(StringComparer.Ordinal));
        Assert.Equal(["logica_home.g_b"], host.Query("SELECT schema_name || '.' || table_name AS t FROM duckdb_tables()").Rows.Select(static r => r[0].GetString()));

        host.Execute("CREATE TABLE t_b AS SELECT 7 AS a");
        ExecutionPlan outside = Compile(Program, "Outside", flags);
        PlanRunner.Run(outside, host);
        Assert.Equal("7", host.Query(SqlPrinter.Print(outside.Result!)).Rows.Single()[0].GetRawText());
    }

    [Fact]
    public void AnUndeclaredUserFlagIsAnError()
    {
        var flags = new Dictionary<string, string>(StringComparer.Ordinal) { ["m"] = "1" };
        Assert.Throws<LogicaCompileException>(() => Compile("Test(1);", "Test", flags));
    }

    // F3 of the review (docs/deferred.md): ..r after other fields is the row without them (defect C3 of report 09,
    // fixed; the reference prints BigQuery's SELECT AS STRUCT ... EXCEPT). Read from a table, from an injected rule,
    // positionally, and as a value.
    [Theory]
    [InlineData("T(a: 1, b: 2, c: 3, d: \"a\");\nT(a: 4, b: 5, c: 6, d: \"b\");\nTest(a: 2 * a, ..r) :- T(a:, b:, ..r);",
        "a,c,d", "2 | 3 | \"a\"", "8 | 6 | \"b\"")]
    [InlineData("T(a:, b:, c:) :- a = 1, b = 2, c = \"x\";\nTest(..r) :- T(a:, ..r);", "b,c", "2 | \"x\"")]
    [InlineData("T(1, 2, \"x\");\nT(4, 5, \"y\");\nTest(..r) :- T(x, ..r), x > 1;", "col1,col2", "5 | \"y\"")]
    [InlineData("T(a: 1, b: 2, c: 3);\nTest(r:) :- T(a:, ..r);", "r", "{\"b\":2,\"c\":3}")]
    public void RestAfterOtherFieldsLeavesThemOut(string program, string header, params string[] rows)
    {
        var (actualHeader, actualRows) = Run(program, "Test");
        Assert.Equal(header, string.Join(',', actualHeader));
        Assert.Equal(rows, actualRows.Order(StringComparer.Ordinal));
    }

    // Found by binding every plan (T1 of the review, docs/deferred.md).
    // A function whose value aggregates is a macro with a subquery.
    [Fact]
    public void AMacroMayAggregate()
    {
        const string Program = "G(x, y) --> List{{a: x * y, b: i} :- i in Range(y + 1)};\nTest(Size(G(2, 3)));";
        Assert.Equal(["4"], Run(Program, "Test").Rows);
    }

    // An alias is never the name of a column it could be taken for: DuckDB compares names without case, and in a
    // correlated subquery took Sensor.sensor.radar for the field sensor of the column sensor.
    [Fact]
    public void AnAliasIsNotAColumnsName()
    {
        const string Program = "Sensor(name: \"r\", sensor: {radar: [{label: \"b\", d: 2}, {label: \"c\", d: 1}], level: 0});\n"
            + "Sensor(name: \"q\", sensor: {radar: [{label: \"e\", d: 5}], level: 1});\n"
            + "Closest(sensor) = ArgMin{l -> d :- {label: l, d:} in sensor.radar, Sensor(sensor: other), other.level == 0};\n"
            + "Test(name:, closest: Closest(sensor)) :- Sensor(name:, sensor:);";
        Assert.Equal(["\"q\" | \"e\"", "\"r\" | \"c\""], Run(Program, "Test").Rows.Order(StringComparer.Ordinal));
    }

    // `("file")` names what DuckDB reads, `((SELECT …))` a subquery: the reference's UnquoteParenthesised strips the
    // backticks and the parentheses.
    [Fact]
    public void ATableWrittenAsSqlIsUnwrapped()
    {
        Assert.Equal(["7"], Run("Test(a) :- `((SELECT 7 AS a))`(a:);", "Test").Rows);
        string file = Path.Combine(Path.GetTempPath(), $"logicanet-{Guid.NewGuid():N}.csv");
        File.WriteAllText(file, "a\n8\n");
        try
        {
            Assert.Equal(["8"], Run($"Test(a) :- `(\"{file.Replace('\\', '/')}\")`(a:);", "Test").Rows);
        }
        finally
        {
            File.Delete(file);
        }
    }

    // A dataset with a catalog (`memory.logica`) gets its schema.
    [Fact]
    public void ADottedDatasetGetsItsSchema()
    {
        const string Program = "@Dataset(\"memory.logica\");\n@Ground(G);\nG(x) :- x in [1, 2];\nTest(x) :- G(x);";
        Assert.Equal(2, Run(Program, "Test").Rows.Count);
    }

    [Theory]
    [InlineData("from", "\"from\"")]
    [InlineData("Edge", "Edge")]
    [InlineData("my col", "\"my col\"")]
    [InlineData("a\"b", "\"a\"\"b\"")]
    public void NamesAreQuotedWhenTheyMustBe(string name, string printed)
    {
        Assert.Equal(printed, SqlPrinter.Name(name));
    }

    [Fact]
    public void TableNamesAreQuotedPartByPart()
    {
        Assert.Equal("logica_home.\"order\"", SqlPrinter.TableName("`logica_home.order`"));
    }

    // F9: an extension the host offers is not loaded; any other is, as in the reference.
    [Fact]
    public void AnExtensionOfTheHostIsNotLoaded()
    {
        const string Program = "@Extension(\"tkp\");\n@Extension(\"other\");\nTest(1);";
        ProgramModel model = ProgramModel.Build(CoreLowering.Lower(LogicaParser.ParseFile("@Engine(\"duckdb\");\n" + Program).Rules));
        ProgramTypes types = ProgramTypes.Infer(model);
        string Setup(IReadOnlySet<string> host) =>
            string.Join("\n", new SqlCompiler(model, types, new ProgramAlgebra(model, types)) { HostExtensions = host }.Compile("Test").Setup.Select(SqlPrinter.Print));
        Assert.Contains("LOAD 'tkp.duckdb_extension'", Setup(new HashSet<string>()), StringComparison.Ordinal);
        string offered = Setup(new HashSet<string> { "tkp" });
        Assert.DoesNotContain("tkp", offered, StringComparison.Ordinal);
        Assert.Contains("LOAD 'other.duckdb_extension'", offered, StringComparison.Ordinal);
    }

    [Fact]
    public void ACumulativeSumWithoutAPartition()
    {
        // F6: the reference prints PARTITION BY for the empty list, a syntax error.
        const string Program = "D(1, 10);\nD(2, 20);\nD(3, 5);\n@OrderBy(Test, \"col0\");\nTest(x, y) Aggr= CumulativeSum(y, [], [x]) :- D(x, y);";
        var (header, rows) = Run(Program, "Test");
        Assert.Equal(["col0", "col1", "logica_value"], header);
        Assert.Equal(["1 | 10 | 10", "2 | 20 | 30", "3 | 5 | 35"], rows);
    }

    [Fact]
    public void AWindowOrdersByColumnsOfDifferentTypes()
    {
        // F6: the order list holds a string and a number, which the reference's typing unifies (a type error); the
        // maximum of strings is a string. Aggr= groups by the head's columns, so s is one of them.
        const string Program = "E(\"a\", 1, \"p\");\nE(\"a\", 2, \"q\");\nE(\"a\", 3, \"b\");\nE(\"b\", 1, \"z\");\n"
            + "@OrderBy(Test, \"col0\", \"col1\");\nTest(n, x, s) Aggr= WindowMax(s, [n], [n, x], 1) :- E(n, x, s);";
        var (_, rows) = Run(Program, "Test");
        Assert.Equal(["\"a\" | 1 | \"p\" | \"p\"", "\"a\" | 2 | \"q\" | \"q\"", "\"a\" | 3 | \"b\" | \"q\"", "\"b\" | 1 | \"z\" | \"z\""], rows);
    }

    [Fact]
    public void APredicateLiteralIsARecordOfItsName()
    {
        // F6: the reference prints the string 'predicate_name:A' on DuckDB, so p.predicate_name fails to bind.
        const string Program = "A(1);\nB(2);\nP(A);\nP(B);\n@OrderBy(Test, \"name\");\nTest(name: p.predicate_name) :- P(p);";
        var (_, rows) = Run(Program, "Test");
        Assert.Equal(["\"A\"", "\"B\""], rows);
    }

    private static ExecutionPlan Compile(string program, string goal, IReadOnlyDictionary<string, string>? flags = null, Materialization materialization = Materialization.Persistent)
    {
        ProgramModel model = ProgramModel.Build(CoreLowering.Lower(LogicaParser.ParseFile("@Engine(\"duckdb\");\n" + program).Rules), flags);
        ProgramTypes types = ProgramTypes.Infer(model);
        return new SqlCompiler(model, types, new ProgramAlgebra(model, types), materialization).Compile(goal);
    }

    private static (string[] Header, List<string> Rows) Run(string program, string goal)
    {
        ExecutionPlan plan = Compile(program, goal);
        Assert.True(plan.Error is null, plan.Error?.Message);
        using var host = new DuckDbHost();
        PlanRunner.Run(plan, host);
        var (header, _, rows) = host.Query(SqlPrinter.Print(plan.Result!));
        return (header, [.. rows.Select(static r => string.Join(" | ", r.Select(static c => c.ValueKind == JsonValueKind.Undefined ? "null" : c.GetRawText())))]);
    }
}
