using Logicanet.Compiler.Algebra;
using Logicanet.Compiler.Core;
using Logicanet.Compiler.Model;
using Logicanet.Compiler.Queries;
using Logicanet.Compiler.Types;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Tests;

/// <summary>Rung 6 on small programs: operators, placement, plans, loops and their rule, and the defects of report 10
/// that are fixed (R7, R10, R12, R13, R14) with the decisions of 2026-12-14 (D1, D3, D7).</summary>
public sealed class AlgebraTests
{
    [Fact]
    public void ARuleIsItsReadsJoinedUnnestedFilteredAndProjected()
    {
        ProgramAlgebra algebra = Algebra("T(1, [1, 2]);\nT(2, [3]);\nS(1);\nS(2);\nP(x, e) :- T(x, l), S(x), e in l, x > 0;");
        Operator body = algebra.Node(new PredicateRelation("P"))!.Body!;
        var project = Assert.IsType<Project>(body);
        var filter = Assert.IsType<Filter>(project.Input);
        var unnest = Assert.IsType<Unnest>(filter.Input);
        var join = Assert.IsType<Join>(unnest.Input);
        Assert.Equal(["T", "S"], join.Inputs.Select(static r => r.Relation.Key));
        Assert.Equal(2, filter.Conjuncts.Length);
    }

    [Fact]
    public void ADistinctRuleIsGroupedByItsColumnsThatAreNotAggregated()
    {
        ProgramAlgebra algebra = Algebra("T(1, 2);\nT(1, 3);\nP(x, n? += 1) distinct :- T(x, y);");
        var group = Assert.IsType<GroupBy>(algebra.Node(new PredicateRelation("P"))!.Body);
        Assert.Equal([FieldKey.Of(0)], group.Keys);
    }

    // R12 and R13 fixed: a limit of 0 is a limit, a direction in capitals is a direction.
    [Fact]
    public void RulesAreUnitedThenOrderedAndLimited()
    {
        ProgramAlgebra algebra = Algebra("@OrderBy(P, \"col0\", \"DESC\");\n@Limit(P, 0);\nP(1);\nP(2);\nTest(x) :- P(x);");
        RelationNode node = algebra.Node(new PredicateRelation("P"))!;
        Assert.Null(node.Error);
        var order = Assert.IsType<OrderLimit>(node.Body);
        Assert.Equal(0, order.Limit);
        Assert.Equal([new OrderKey("col0", "DESC")], order.Order);
        Assert.Equal(2, Assert.IsType<UnionAll>(order.Input).Inputs.Length);
        Assert.Null(algebra.Plan("Test").Error);
    }

    // R11 fixed: the rules of a predicate are united by name; each keeps its own select order.
    [Fact]
    public void RulesAreUnitedByName()
    {
        ProgramAlgebra algebra = Algebra("P(a: 1, b: 20);\nP(b: 30, a: 4);");
        RelationNode node = algebra.Node(new PredicateRelation("P"))!;
        Assert.Equal([FieldKey.Of("a"), FieldKey.Of("b")], node.Columns);
        var union = Assert.IsType<UnionAll>(node.Body);
        Assert.Equal(["b", "a"], Assert.IsType<Project>(union.Inputs[1]).Columns.Select(static c => c.Field.Name));
    }

    [Fact]
    public void PlacementFollowsRulesAndAnnotations()
    {
        ProgramAlgebra algebra = Algebra(
            "B(1);\nB(2);\nOne(x) :- B(x);\nTwo(1);\nTwo(2);\n@Ground(G);\nG(x) :- B(x);\n@NoWith(NW);\nNW(1);\nNW(2);\n"
            + "Test(x) :- One(x), Two(x), G(x), NW(x), Ext(x);");
        Assert.True(algebra.Node(new PredicateRelation("One"))!.Injectable);
        Assert.Equal(Placement.Shared, algebra.Node(new PredicateRelation("Two"))!.Placement);
        Assert.Equal(Placement.Stored, algebra.Node(new PredicateRelation("G"))!.Placement);
        Assert.Equal("logica_home.G", algebra.Node(new PredicateRelation("G"))!.Table!.Name);
        Assert.Equal(Placement.Expanded, algebra.Node(new PredicateRelation("NW"))!.Placement);
        Assert.Equal(Placement.External, algebra.Node(new PredicateRelation("Ext"))!.Placement);

        Plan plan = algebra.Plan("Test");
        Assert.Null(plan.Error);
        Assert.Equal(["Ext", "G", "Test"], plan.Statements.Select(static s => s.Key).Order(StringComparer.Ordinal));
        Statement goal = plan.Statements.Single(static s => s.Kind == StatementKind.Goal);
        Assert.Equal(["Ext", "G"], goal.Requires);
        Assert.Equal(["B", "Two"], goal.Ctes.Select(static c => c.Ref.Key));
        Assert.Equal(["B"], plan.Statements.Single(static s => s.Key == "G").Ctes.Select(static c => c.Ref.Key));
        Assert.True(plan.Statements.ToList().FindIndex(static s => s.Key == "G") < plan.Statements.ToList().FindIndex(static s => s.Key == "Test"));
    }

    // D3: a goal with @Ground is stored, so its table and copy exist whether it is the goal or not.
    [Fact]
    public void AGroundedGoalIsStored()
    {
        ProgramAlgebra algebra = Algebra("B(1);\nB(2);\n@Ground(G, copy_to_file: \"g.csv\");\nG(x) :- B(x);");
        Statement goal = Assert.Single(algebra.Plan("G").Statements);
        Assert.Equal(StatementKind.Goal, goal.Kind);
        Assert.Equal(new StoredTable("logica_home.G", true, "g.csv"), goal.Table);
    }

    // duckdb_diamond_stop_order_test: the stop is seen in round 9; N, before the stop's writer, runs once more.
    [Fact]
    public void ADiamondStopsAfterTheRoundOfItsStopWithTheReferencesOvershoot()
    {
        ProgramAlgebra algebra = Algebra(
            "N(0) = 0;\nN(i + 1) = 0 :- N(i) = 0;\nN(i + 1) = n + 1 :- n = N(i), n < 7;\nPN() = N();\n"
            + "@Recursive(N, mode: \"diamond\", stop: Stop);\nStop() :- Max{N()} == Max{PN()};\nTest := N();");
        Fixpoint loop = algebra.FixpointOf("N")!;
        Assert.Equal(["Step(N)", "Step(Stop)", "Step(PN)"], loop.Round.Select(static s => s.Key));
        Assert.Equal(new StopWhenNotEmpty("Stop"), loop.Stop);
        Assert.Equal(32, loop.Repetitions);
        int stops = 0;
        var counts = loop.Run(step => step.Member == "Stop" && ++stops >= 9);
        Assert.Equal([10, 9, 9], loop.Round.Select(s => counts[s]));
    }

    // r3_cadence_5 of report 10: with a cadence of 3 the stop of round 6 ends the steps from the writer on; N, before
    // it, sees round 5's stop relation and runs to round 9.
    [Fact]
    public void ACadenceLooksAtTheStopEverySoManyRuns()
    {
        ProgramAlgebra algebra = Algebra(
            "@Recursive(N, 100, stop: Stop, stop_cadence: 3, satellites: [Later]);\nN() = 0 :- ~N();\nN() = N() + 1;\n"
            + "Stop() :- N() >= 5;\nLater() = N();\nTest(n: N(), later: Later());");
        Fixpoint loop = algebra.FixpointOf("N")!;
        Assert.Equal(3, loop.StopCadence);
        long n = 0;
        var counts = loop.Run(step =>
        {
            if (step.Member == "N")
            {
                n++;
            }

            return step.Member == "Stop" && n - 1 >= 5;
        });
        Assert.Equal(["Step(N)", "Step(Stop)", "Step(Later)"], loop.Round.Select(static s => s.Key));
        Assert.Equal([9, 6, 6], loop.Round.Select(s => counts[s]));
    }

    // D1: fixpoint detection compares every member (R3), empty equal to empty (R4).
    [Fact]
    public void FixpointDetectionComparesEveryMember()
    {
        ProgramAlgebra algebra = Algebra(
            "@Recursive(M, -1, satellites: [C]);\nC() = 0 :- ~C();\nC() = C() + 1 :- C() < 10;\nC() = 10 :- C() >= 10;\n"
            + "M(1) distinct;\nM(x) distinct :- M(x);\nM(2) distinct :- C() >= 5;\nTest(m: List{x :- M(x)}, c: C());");
        Fixpoint loop = algebra.FixpointOf("M")!;
        var stop = Assert.IsType<StopWhenConverged>(loop.Stop);
        Assert.Equal(["C", "M"], stop.Members.Order(StringComparer.Ordinal));
        Assert.Equal(2, loop.Round.Count(static s => s.Kind == StepKind.Snapshot));
        Assert.Equal(StepKind.Compare, loop.Round[^1].Kind);
        Assert.True(loop.Round[^1].WritesStop);
    }

    // duckdb_stop_test: two levels run once, then the halves take turns between two tables per member.
    [Fact]
    public void AnIterativeLoopTakesTurnsBetweenTwoTables()
    {
        ProgramAlgebra algebra = Algebra(
            "@Recursive(N, ∞, mode: \"iterative\", stop: S);\nN() = 0 :- ~N();\nN() = N() + 1;\nS(\"yes\") :- N() > 10;\n"
            + "Test(!~ (N() > 10), !~ (N() < 20), Array{n -> n :- n = N()});");
        Fixpoint loop = algebra.FixpointOf("N")!;
        Assert.Equal("Loop(N)", loop.Key);
        Assert.Equal(["Level(N,2)", "Level(S,2)", "Level(N,3)", "Level(S,3)"], loop.Round.Select(static s => s.Key));
        Assert.Equal(["Level(N,2)", "Level(S,2)", "Level(N,1)", "Level(S,1)"], loop.Round.Select(static s => s.Writes.Key));
        Assert.Equal(["Level(S,2)", "Level(S,3)"], loop.Round.Where(static s => s.WritesStop).Select(static s => s.Key));
        Assert.Equal(499_999_999, loop.Repetitions);

        Plan plan = algebra.Plan("Test");
        Assert.Null(plan.Error);
        Assert.Equal(["Level(N,0)", "Level(N,1)"], plan.Statements.Select(static s => s.Key).Where(static k => k is "Level(N,0)" or "Level(N,1)"));
        Assert.Equal(["Level(S,2)", "Level(S,3)"], plan.Closure);
        Assert.Equal(1, plan.Nil["Level(N,0)"]);
    }

    // R10 fixed: a loop reached only through another loop's stop predicate is whole.
    [Fact]
    public void EveryLoopThePlanReachesIsWhole()
    {
        ProgramAlgebra algebra = Algebra(
            "@Recursive(X, 3);\nX(0);\nX(v + 1) :- Y(v), v < 20;\nY(v) :- Z(v);\nZ(v) :- X(v);\n@Recursive(N, 10, stop: Stop);\n"
            + "N() = 0 :- ~N();\nN() = N() + 1;\nStop() :- N() >= 3, X(v), v >= 0;\nTest(n: N());");
        Plan plan = algebra.Plan("Test");
        Assert.Null(plan.Error);
        Assert.Equal(2, plan.Loops.Length);
        var keys = plan.Statements.Select(static s => s.Key).ToHashSet(StringComparer.Ordinal);
        Assert.All(plan.Loops.SelectMany(static l => l.Round), step => Assert.Contains(step.Key, keys));
    }

    // R7 fixed: a user's @Ground on a member of a diamond stores its final; the reference drops it.
    [Fact]
    public void AGroundedMemberOfADiamondIsStored()
    {
        const string Program = "@Recursive(N, 8);\n@Ground(N, \"logica_home.my_n\");\nN(0);\nN(x + 1) :- N(x), x < 100;\nTest(m? Max= x) distinct :- N(x);";
        RelationNode final = Algebra(Program).Node(new FinalRelation("N"))!;
        Assert.Equal(Placement.Stored, final.Placement);
        Assert.Equal("logica_home.my_n", final.Table!.Name);

        ProgramModel model = Model(Program);
        ProgramTypes types = ProgramTypes.Infer(model);
        var reference = new ProgramAlgebra(model, types, new ConjunctiveQueries(model, types), referenceGroundOfMembers: true);
        Assert.Equal(Placement.Shared, reference.Node(new FinalRelation("N"))!.Placement);
    }

    // D7: flags are substituted in string literals and table names, not in the statement's text.
    [Fact]
    public void FlagsAreSubstitutedInLiteralsAndTableNames()
    {
        ProgramAlgebra algebra = Algebra(
            "@DefineFlag(\"name\", \"it's\");\n@DefineFlag(\"tbl\", \"logica_home.t_${suffix}\");\n@DefineFlag(\"suffix\", \"a\");\n"
            + "B(1, \"x\");\nB(2, \"y\");\n@Ground(G, \"${tbl}\");\nG(x, s) :- B(x, s);\nTest(x) :- G(x, s), s == \"${name}\";");
        Assert.Equal("logica_home.t_a", algebra.Node(new PredicateRelation("G"))!.Table!.Name);
        var filter = Assert.IsType<Filter>(Assert.IsType<Project>(algebra.Node(new PredicateRelation("Test"))!.Body).Input);
        var equality = Assert.IsType<QueryCall>(filter.Conjuncts[0]);
        Assert.Contains(equality.Arguments, static a => a.Value is QueryLiteral { Kind: "str", Text: "it's" });
    }

    [Theory]
    [InlineData("@Recursive(P, 0);\nP(1);\nP(x) :- P(x);", "P",
        "Recursion in this rule is too deep. It is running over Python defualt recursion limit. If this is intentional use "
        + "sys.setrecursionlimit(10000) command in your notebook, or script.")]
    [InlineData("Test(x) :- x == SqlExpr(\"1\");", "Test", "SqlExpr must have 2 positional arguments, got: {0: \"E'1'\"}")]
    [InlineData("Test(x) :- x == SqlExpr(\"{a}\", 2);", "Test", "Sectond argument of SqlExpr must be record literal. Got: 2")]
    [InlineData("@OrderBy(P, \"col1\");\nP(1);\nP(2);", "P", "Predicate P is ordered by columns col1 which it lacks.")]
    public void PlanErrors(string program, string goal, string message)
    {
        Assert.Equal(message, Algebra(program).Plan(goal).Error?.Message);
    }

    // The lowering keeps the rule: raising its operators gives the conjunctive query back.
    [Fact]
    public void RaisingTheOperatorsGivesTheQueryBack()
    {
        ProgramModel model = Model("T(1, [1, 2]);\nT(2, [3]);\nS(1);\nS(2);\nP(x, n? += e) distinct :- T(x, l), e in l, ~S(e), x > 0;");
        var queries = new ConjunctiveQueries(model, ProgramTypes.Infer(model));
        Clause clause = model.Expanded.Clauses.Single(static c => c.Predicate == "P");
        ConjunctiveQuery query = queries.Rule(new QueryContext(clause, TypingPhase.Rule, 0, null)).Query!;
        Assert.Equal(
            AlgebraCorrespondenceTests.Text(query, withHints: false),
            AlgebraCorrespondenceTests.Text(Lowering.Raise(Lowering.Lower(query), query.Head), withHints: false));
    }

    private static ProgramModel Model(string program) =>
        ProgramModel.Build(CoreLowering.Lower(LogicaParser.ParseFile("@Engine(\"duckdb\");\n" + program).Rules));

    private static ProgramAlgebra Algebra(string program)
    {
        ProgramModel model = Model(program);
        return new ProgramAlgebra(model, ProgramTypes.Infer(model));
    }
}
