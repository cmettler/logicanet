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

    // The plan of a goal without stored tables or loops is one SELECT (what a table function returns).
    [Fact]
    public void APlanWithoutTablesIsOneStatement()
    {
        Assert.True(Compile("T(1);\nT(2);\nTest(x + 1) :- T(x);", "Test").IsSingleStatement);
        Assert.False(Compile("@Ground(T);\nT(1);\nT(2);\nTest(x + 1) :- T(x);", "Test").IsSingleStatement);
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

    private static ExecutionPlan Compile(string program, string goal)
    {
        ProgramModel model = ProgramModel.Build(CoreLowering.Lower(LogicaParser.ParseFile("@Engine(\"duckdb\");\n" + program).Rules));
        ProgramTypes types = ProgramTypes.Infer(model);
        return new SqlCompiler(model, types, new ProgramAlgebra(model, types)).Compile(goal);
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
