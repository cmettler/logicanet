using System.Text.Json;
using Logicanet.Compiler.Algebra;
using Logicanet.Compiler.Core;
using Logicanet.Compiler.Model;
using Logicanet.Compiler.Sql;
using Logicanet.Compiler.Types;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Tests;

/// <summary>F1 (decisions of 2026-12-14): <c>@Recursive(P, mode: "fixpoint")</c>, the least fixpoint as DuckDB's
/// native recursion, on small programs.</summary>
public sealed class FixpointTests
{
    private const string Cycle = "E(1, 2); E(2, 3); E(3, 1); E(3, 4);\n";

    [Theory]
    [InlineData(Cycle + "@Recursive(T, mode: \"fixpoint\");\nT(x, y) distinct :- E(x, y);\nT(x, z) distinct :- T(x, y), E(y, z);\nTest(x, y) :- T(x, y);", 12)]
    [InlineData(Cycle + "@Recursive(T, mode: \"fixpoint\");\nT(x, y) distinct :- E(x, y);\nT(x, z) distinct :- T(x, y), T(y, z);\nTest(x, y) :- T(x, y);", 12)]
    [InlineData("E(x, x + 1) :- x in Range(100);\n@Recursive(T, mode: \"fixpoint\");\nT(x, y) distinct :- E(x, y);\nT(x, z) distinct :- T(x, y), E(y, z);\nTest(x, y) :- T(x, y);", 5050)]
    public void AClosureIsComplete(string program, int pairs)
    {
        Assert.Equal(pairs, Run(program, "Test").Count);
    }

    [Fact]
    public void MutualRecursionIsOneCte()
    {
        const string Program = "@Recursive(Even, mode: \"fixpoint\");\nEven(0) distinct;\nEven(x + 1) distinct :- Odd(x), x < 9;\n"
            + "Odd(x + 1) distinct :- Even(x), x < 9;\nTest(x) :- Even(x);";
        Assert.Equal(["0", "2", "4", "6", "8"], Run(Program, "Test"));
    }

    [Fact]
    public void MinIsAKeyedAggregate()
    {
        const string Program = "W(1, 2, 5); W(2, 3, 1); W(1, 3, 9); W(3, 1, 1); W(3, 4, 2);\n@Recursive(D, mode: \"fixpoint\");\n"
            + "D(1) Min= 0;\nD(y) Min= D(x) + c :- W(x, y, c);\nTest(x, d) :- D(x) = d;";
        Assert.Equal(["1 | 0", "2 | 5", "3 | 6", "4 | 8"], Run(Program, "Test"));
    }

    [Theory]
    [InlineData("@Recursive(T, mode: \"fixpoint\");\nT(1);\nT(x + 1) :- T(x), x < 3;", "every member must be distinct (a set); T is not")]
    [InlineData("@Recursive(T, mode: \"fixpoint\");\nT(1) distinct;\nT(x + 1) distinct :- T(x), ~T(x + 2), x < 3;", "a member may not be read under a negation")]
    [InlineData("@Recursive(T, mode: \"fixpoint\");\nT(1) += 1;\nT(x) += T(y) :- y in [1], x = 2;", "a member may aggregate only with Min= or Max=")]
    [InlineData("@Recursive(T, mode: \"fixpoint\", stop: S);\nT(1) distinct;\nT(x + 1) distinct :- T(x), x < 3;\nS() distinct :- T(3);", "has no rounds to stop: remove stop: S")]
    public void WhatIsNotMonotoneIsRefused(string program, string message)
    {
        var error = Assert.Throws<LogicaCompileException>(() => Model(program));
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }

    // The least fixpoint equals the faithful iteration run until nothing changes (-1), on random graphs: linear and
    // non-linear closures, a mutual recursion, a shortest path (Min=) and, on a graph without cycles, a longest one (Max=).
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public void TheLeastFixpointIsTheConvergedIteration(int seed)
    {
        var random = new Random(seed);
        var edges = new SortedSet<(int, int)>();
        while (edges.Count < 22)
        {
            edges.Add((random.Next(12), random.Next(12)));
        }

        string graph = string.Concat(edges.Select(e => $"E({e.Item1}, {e.Item2}, {1 + ((e.Item1 * 7 + e.Item2 * 3 + seed) % 9)});\n"));
        string forward = string.Concat(edges.Where(static e => e.Item1 < e.Item2).Select(e => $"F({e.Item1}, {e.Item2}, {1 + ((e.Item1 + e.Item2 + seed) % 5)});\n"));
        (string Program, string Goal)[] shapes =
        [
            ("T(x, y) distinct :- E(x, y, c);\nT(x, z) distinct :- T(x, y), E(y, z, c);", "T"),
            ("T(x, y) distinct :- E(x, y, c);\nT(x, z) distinct :- T(x, y), T(y, z);", "T"),
            ("T(x) distinct :- x in [0];\nT(y) distinct :- U(x), E(x, y, c);\nU(y) distinct :- T(x), E(x, y, c);", "T"),
            ("T(0) Min= 0;\nT(y) Min= T(x) + c :- E(x, y, c);", "T"),
            ("T(0) Max= 0;\nT(y) Max= T(x) + c :- F(x, y, c);", "T"),
        ];
        foreach (var (rules, goal) in shapes)
        {
            string program = graph + forward + "F(0, 0, 0);\n" + rules + "\n";
            List<string> least = Run(program + "@Recursive(T, mode: \"fixpoint\");", goal);
            List<string> converged = RunLoop(program + "@Recursive(T, -1);", goal);
            Assert.Equal(converged, least);
        }
    }

    private static List<string> RunLoop(string program, string goal)
    {
        ProgramModel model = Model(program);
        ProgramTypes types = ProgramTypes.Infer(model);
        using var host = new DuckDbHost();
        ExecutionPlan plan = new SqlCompiler(model, types, new ProgramAlgebra(model, types)).Compile(goal);
        Assert.True(plan.Error is null, plan.Error?.Message);
        PlanRunner.Run(plan, host);
        var (_, _, rows) = host.Query(SqlPrinter.Print(plan.Result!));
        return [.. rows.Select(static r => string.Join(" | ", r.Select(static c => c.ValueKind == JsonValueKind.Undefined ? "null" : c.GetRawText()))).Order(StringComparer.Ordinal)];
    }

    internal static ProgramModel Model(string program) =>
        ProgramModel.Build(CoreLowering.Lower(LogicaParser.ParseFile("@Engine(\"duckdb\");\n" + program).Rules));

    private static List<string> Run(string program, string goal)
    {
        ProgramModel model = Model(program);
        ProgramTypes types = ProgramTypes.Infer(model);
        using var host = new DuckDbHost();
        ExecutionPlan plan = new SqlCompiler(model, types, new ProgramAlgebra(model, types)).Compile(goal);
        Assert.True(plan.Error is null, plan.Error?.Message);
        Assert.True(plan.IsSingleStatement, "The least fixpoint is one statement.");
        var (_, _, rows) = host.Query(SqlPrinter.Print(plan.Result!));
        return [.. rows.Select(static r => string.Join(" | ", r.Select(static c => c.ValueKind == JsonValueKind.Undefined ? "null" : c.GetRawText()))).Order(StringComparer.Ordinal)];
    }
}
