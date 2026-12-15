// Probes of DbspNet's recursion (clone at ../dbsp-net, HEAD 600edee) for Logicanet's incremental backend.
// Each case compiles a program through the public API, pushes inserts and deletes over several steps,
// and compares the integrated output after every step with an oracle computed from the mirrored
// table contents in plain C#. See README.md.
using System.Diagnostics;
using System.Reflection;
using DbspNet.Core.Algebra;
using DbspNet.Core.Circuit;
using DbspNet.Core.Collections;
using DbspNet.Core.Operators.Linear;
using DbspNet.Core.Operators.Nested;
using DbspNet.Sql.Compiler;
using DbspNet.Sql.Parser.Ast;
using DbspNet.Sql.Plan;
using DbspNet.Sql.TypeSystem;
using Probes;

var only = args.Length > 0 ? args[0] : null;
var results = new List<Result>();
var cases = new (string Name, Func<Result> Body)[]
{
    ("a  linear TC", CaseA),
    ("a2 linear TC, two recursive branches", CaseA2),
    ("b  non-linear TC (tc JOIN tc)", CaseB),
    ("c  recursive branch joins two tables, one changes", CaseC),
    ("c2 base branch joins two tables, one changes", CaseC2),
    ("c3 base branch joins a table with itself", CaseC3),
    ("c4 case c with the import join hoisted into a view", () => CaseC4(output: true)),
    ("c5 case c4, the hoisted view not an output (used once)", () => CaseC4(output: false)),
    ("d1 body reads a view used once (inlined)", () => CaseD("d1 body reads a view used once (inlined)", outputs: ["tc"], bothBranches: false)),
    ("d2 body reads a view that is also an output", () => CaseD("d2 body reads a view that is also an output", outputs: ["tc", "ev"], bothBranches: false)),
    ("d3 body reads a view used twice", () => CaseD("d3 body reads a view used twice", outputs: ["tc"], bothBranches: true)),
    ("d4 non-recursive CTE in the same WITH RECURSIVE", CaseD4),
    ("d5 derived table (subquery) in the recursive branch", CaseD5),
    ("d6 body reads a UNION (distinct) view", CaseD6),
    ("d7 recursive CTE reads an earlier recursive CTE", CaseD7),
    ("e1 hand-built RecursiveCtePlan as the view's query", CaseE1),
    ("e2 hand-built, read through CteScanPlan (Plan not settable)", CaseE2),
    ("e3 hand-built, CteRef.Plan set by reflection", CaseE3),
    ("f1 MIN aggregate inside the recursive branch", CaseF1),
    ("f1b MIN outside the recursion (path enumeration)", CaseF1b),
    ("f2 NOT EXISTS against a base table in the recursive branch", CaseF2),
    ("f3 NOT EXISTS against the recursive relation", CaseF3),
    ("f4 UNION instead of UNION ALL", CaseF4),
    ("f5 two mutually recursive CTEs", CaseF5),
    ("f5b two mutually recursive views", CaseF5b),
    ("f5c mutual recursion as one tagged recursive CTE in SQL", CaseF5c),
    ("f6 SELECT DISTINCT in the recursive branch", CaseF6),
    ("f7 LEFT JOIN in the recursive branch", CaseF7),
    ("g1 input delta with weight 2 (recompute fallback)", CaseG1),
    ("g1b non-linear TC, tick with a weight-2 delta", CaseG1b),
    ("g2 recursion that does not terminate", CaseG2),
    ("g3 long chain: cost per iteration and the 10,000 cap", CaseG3),
    ("h1 Core SemiNaiveFixpoint, tagged union of two linear mutually recursive relations", CaseH1),
    ("h2 Core SemiNaiveFixpoint, non-linear TC", () => CaseH23(naive: false)),
    ("h3 Core Fixpoint (naive), non-linear TC", () => CaseH23(naive: true)),
    ("h4 NestedScopeBuilder's public operators", CaseH4),
};

foreach (var (name, body) in cases)
{
    if (only is not null && !name.StartsWith(only, StringComparison.Ordinal))
    {
        continue;
    }

    var sw = Stopwatch.StartNew();
    Result r;
    try
    {
        r = body();
    }
    catch (Exception ex)
    {
        r = new Result(name, "?", "?", "harness exception: " + Msg(ex));
    }

    results.Add(r);
    Console.WriteLine($"[{sw.Elapsed.TotalSeconds,7:F2}s] {r.Case} | accepted: {r.Accepted} | correct: {r.Correct} | {r.Note}");
}

Console.WriteLine();
Console.WriteLine($"Runtime: {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}, dynamic code: {System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported}");
Console.WriteLine();
Console.WriteLine("| case | accepted | correct | note |");
Console.WriteLine("|---|---|---|---|");
foreach (var r in results)
{
    Console.WriteLine($"| {r.Case} | {r.Accepted} | {r.Correct} | {r.Note.Replace("|", "\\|")} |");
}

return;

// ---------------------------------------------------------------- helpers

static string Msg(Exception ex)
{
    var m = $"{ex.GetType().Name}: {ex.Message}";
    if (ex.InnerException is { } inner)
    {
        m += $" [inner {inner.GetType().Name}: {inner.Message}]";
    }

    m = m.Replace("\r", " ").Replace("\n", " ");
    return m.Length > 400 ? m[..400] + "…" : m;
}

static CompiledProgram Compile(string[] statements, params string[] outputs) =>
    SqlProgram.Compile(statements, new HashSet<string>(outputs, StringComparer.Ordinal));

// Compile, or report the rejection.
static (Run? Run, Result? Rejected) TryCompile(string name, string[] statements, string view, params string[] outputs)
{
    try
    {
        var program = Compile(statements, outputs.Length == 0 ? [view] : outputs);
        return (new Run(program, view), null);
    }
    catch (Exception ex)
    {
        return (null, new Result(name, "no", "-", Msg(ex)));
    }
}

static Result Verdict(string name, Run run, string? extra = null)
{
    var correct = run.Mismatches == 0 ? "yes" : "**no**";
    var note = run.Mismatches == 0
        ? $"{run.Ticks} steps equal the oracle"
        : $"{run.Mismatches}/{run.Ticks} steps differ; first: {run.FirstMismatch}";
    return new Result(name, "yes", correct, extra is null ? note : note + "; " + extra);
}

// Scripted inserts and deletes on an edge table, then random toggles; the oracle is checked after every step.
static void EdgeScript(Run run, string table, Func<Mirror, IEnumerable<string>> oracle, int randomTicks, int seed, int nodes = 6)
{
    void Check(string label) => run.StepAndCheck(oracle(run.Mirror), label);
    run.Insert(table, 1, 2);
    run.Insert(table, 2, 3);
    run.Insert(table, 3, 4);
    Check("insert chain 1-2-3-4");
    run.Insert(table, 4, 1);
    Check("insert 4-1 (cycle)");
    run.Delete(table, 2, 3);
    Check("delete 2-3");
    run.Insert(table, 2, 3);
    run.Insert(table, 3, 5);
    Check("insert 2-3, 3-5");
    run.Delete(table, 4, 1);
    run.Delete(table, 1, 2);
    Check("delete 4-1, 1-2");
    var rnd = new Random(seed);
    for (var i = 0; i < randomTicks; i++)
    {
        var ops = rnd.Next(1, 5);
        for (var k = 0; k < ops; k++)
        {
            run.Toggle(table, rnd.Next(0, nodes), rnd.Next(0, nodes));
        }

        Check($"random tick {i}");
    }
}

static IEnumerable<string> ClosureOf(Mirror m, string table) => Oracle.Text(Oracle.Closure(m.Pairs(table)));

const string EdgeTable = "CREATE TABLE e (x BIGINT NOT NULL, y BIGINT NOT NULL)";

// ---------------------------------------------------------------- a, b

static Result CaseA()
{
    const string name = "a  linear TC";
    var (run, rejected) = TryCompile(name,
    [
        EdgeTable,
        "CREATE VIEW tc AS WITH RECURSIVE r AS (SELECT x, y FROM e UNION ALL SELECT r.x, e.y FROM r JOIN e ON r.y = e.x) SELECT x, y FROM r",
    ], "tc");
    if (run is null)
    {
        return rejected!;
    }

    EdgeScript(run, "e", m => ClosureOf(m, "e"), randomTicks: 400, seed: 1);
    return Verdict(name, run);
}

static Result CaseA2()
{
    const string name = "a2 linear TC, two recursive branches";
    // Undirected reachability: two recursive branches, each linear in r.
    var (run, rejected) = TryCompile(name,
    [
        EdgeTable,
        "CREATE VIEW tc AS WITH RECURSIVE r AS (SELECT x, y FROM e UNION ALL SELECT y, x FROM e "
        + "UNION ALL SELECT r.x, e.y FROM r JOIN e ON r.y = e.x UNION ALL SELECT r.x, e.x FROM r JOIN e ON r.y = e.y) SELECT x, y FROM r",
    ], "tc");
    if (run is null)
    {
        return rejected!;
    }

    EdgeScript(run, "e", m =>
    {
        var sym = m.Pairs("e");
        foreach (var (a, b) in sym.ToList())
        {
            sym.Add((b, a));
        }

        return Oracle.Text(Oracle.Closure(sym));
    }, randomTicks: 300, seed: 2);
    return Verdict(name, run);
}

static Result CaseB()
{
    const string name = "b  non-linear TC (tc JOIN tc)";
    var (run, rejected) = TryCompile(name,
    [
        EdgeTable,
        "CREATE VIEW tc AS WITH RECURSIVE r AS (SELECT x, y FROM e UNION ALL SELECT a.x, b.y FROM r a JOIN r b ON a.y = b.x) SELECT x, y FROM r",
    ], "tc");
    if (run is null)
    {
        return rejected!;
    }

    EdgeScript(run, "e", m => ClosureOf(m, "e"), randomTicks: 300, seed: 3);
    return Verdict(name, run);
}

// ---------------------------------------------------------------- c

static Result CaseC()
{
    const string name = "c  recursive branch joins two tables, one changes";
    var (run, rejected) = TryCompile(name,
    [
        "CREATE TABLE s (x BIGINT NOT NULL, y BIGINT NOT NULL)",
        "CREATE TABLE e1 (a BIGINT NOT NULL, b BIGINT NOT NULL)",
        "CREATE TABLE e2 (a BIGINT NOT NULL, z BIGINT NOT NULL)",
        "CREATE VIEW tc AS WITH RECURSIVE r AS (SELECT x, y FROM s UNION ALL "
        + "SELECT t.x, e2.z FROM r t JOIN e1 ON t.y = e1.a JOIN e2 ON e1.b = e2.a) SELECT x, y FROM r",
    ], "tc");
    if (run is null)
    {
        return rejected!;
    }

    static IEnumerable<string> Expected(Mirror m)
    {
        var r = m.Pairs("s");
        var e1 = m.Pairs("e1");
        var e2 = m.Pairs("e2");
        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var (x, y) in r.ToList())
            {
                foreach (var (a, b) in e1)
                {
                    if (a != y)
                    {
                        continue;
                    }

                    foreach (var (a2, z) in e2)
                    {
                        if (a2 == b)
                        {
                            changed |= r.Add((x, z));
                        }
                    }
                }
            }
        }

        return Oracle.Text(r);
    }

    run.Insert("s", 1, 1);
    run.Insert("e1", 1, 2);
    run.Insert("e2", 2, 3);
    run.Insert("e2", 4, 5);
    run.StepAndCheck(Expected(run.Mirror), "s(1,1) e1(1,2) e2(2,3) e2(4,5)");
    run.Insert("e1", 3, 4);
    run.StepAndCheck(Expected(run.Mirror), "insert e1(3,4) only: (1,5) via (1,3)");
    run.Delete("e2", 2, 3);
    run.StepAndCheck(Expected(run.Mirror), "delete e2(2,3) only");
    var rnd = new Random(4);
    string[] tables = ["s", "e1", "e2"];
    for (var i = 0; i < 300; i++)
    {
        var ops = rnd.Next(1, 4);
        for (var k = 0; k < ops; k++)
        {
            run.Toggle(tables[rnd.Next(0, 3)], rnd.Next(0, 5), rnd.Next(0, 5));
        }

        run.StepAndCheck(Expected(run.Mirror), $"random tick {i}");
    }

    return Verdict(name, run);
}

static Result CaseC2()
{
    const string name = "c2 base branch joins two tables, one changes";
    var (run, rejected) = TryCompile(name,
    [
        "CREATE TABLE s (x BIGINT NOT NULL, y BIGINT NOT NULL)",
        "CREATE TABLE e2 (a BIGINT NOT NULL, z BIGINT NOT NULL)",
        EdgeTable,
        "CREATE VIEW tc AS WITH RECURSIVE r AS (SELECT s.x, e2.z AS y FROM s JOIN e2 ON s.y = e2.a UNION ALL "
        + "SELECT r.x, e.y FROM r JOIN e ON r.y = e.x) SELECT x, y FROM r",
    ], "tc");
    if (run is null)
    {
        return rejected!;
    }

    static IEnumerable<string> Expected(Mirror m)
    {
        var seed = (from s in m.Pairs("s") from t in m.Pairs("e2") where s.Item2 == t.Item1 select (s.Item1, t.Item2)).ToHashSet();
        var e = m.Pairs("e");
        var r = new HashSet<(long, long)>(seed);
        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var (x, y) in r.ToList())
            {
                foreach (var (a, b) in e)
                {
                    if (a == y)
                    {
                        changed |= r.Add((x, b));
                    }
                }
            }
        }

        return Oracle.Text(r);
    }

    run.Insert("s", 1, 1);
    run.Insert("e", 5, 6);
    run.StepAndCheck(Expected(run.Mirror), "s(1,1) e(5,6)");
    run.Insert("e2", 1, 5);
    run.StepAndCheck(Expected(run.Mirror), "insert e2(1,5) only");
    run.Delete("s", 1, 1);
    run.StepAndCheck(Expected(run.Mirror), "delete s(1,1) only");
    var rnd = new Random(5);
    string[] tables = ["s", "e2", "e"];
    for (var i = 0; i < 300; i++)
    {
        var ops = rnd.Next(1, 4);
        for (var k = 0; k < ops; k++)
        {
            run.Toggle(tables[rnd.Next(0, 3)], rnd.Next(0, 5), rnd.Next(0, 5));
        }

        run.StepAndCheck(Expected(run.Mirror), $"random tick {i}");
    }

    return Verdict(name, run);
}

static Result CaseC3()
{
    const string name = "c3 base branch joins a table with itself";
    // Paths of length >= 2: the base reads e twice (one import, used twice), the step is linear.
    var (run, rejected) = TryCompile(name,
    [
        EdgeTable,
        "CREATE VIEW tc AS WITH RECURSIVE r AS (SELECT a.x, b.y FROM e a JOIN e b ON a.y = b.x UNION ALL "
        + "SELECT r.x, e.y FROM r JOIN e ON r.y = e.x) SELECT x, y FROM r",
    ], "tc");
    if (run is null)
    {
        return rejected!;
    }

    static IEnumerable<string> Expected(Mirror m)
    {
        var e = m.Pairs("e");
        var two = (from a in e from b in e where a.Item2 == b.Item1 select (a.Item1, b.Item2)).ToHashSet();
        var r = new HashSet<(long, long)>(two);
        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var (x, y) in r.ToList())
            {
                foreach (var (a, b) in e)
                {
                    if (a == y)
                    {
                        changed |= r.Add((x, b));
                    }
                }
            }
        }

        return Oracle.Text(r);
    }

    EdgeScript(run, "e", Expected, randomTicks: 200, seed: 16);
    return Verdict(name, run);
}

static Result CaseC4(bool output)
{
    var name = output ? "c4 case c with the import join hoisted into a view" : "c5 case c4, the hoisted view not an output (used once)";
    // The loop-invariant join e1 JOIN e2 is computed outside the recursion; each branch then reads one import.
    var (run, rejected) = TryCompile(name,
    [
        "CREATE TABLE s (x BIGINT NOT NULL, y BIGINT NOT NULL)",
        "CREATE TABLE e1 (a BIGINT NOT NULL, b BIGINT NOT NULL)",
        "CREATE TABLE e2 (a BIGINT NOT NULL, z BIGINT NOT NULL)",
        "CREATE VIEW hop AS SELECT e1.a, e2.z FROM e1 JOIN e2 ON e1.b = e2.a",
        "CREATE VIEW tc AS WITH RECURSIVE r AS (SELECT x, y FROM s UNION ALL "
        + "SELECT t.x, hop.z FROM r t JOIN hop ON t.y = hop.a) SELECT x, y FROM r",
    ], "tc", output ? ["tc", "hop"] : ["tc"]);
    if (run is null)
    {
        return rejected!;
    }

    static IEnumerable<string> Expected(Mirror m)
    {
        var r = m.Pairs("s");
        var hop = (from p in m.Pairs("e1") from q in m.Pairs("e2") where p.Item2 == q.Item1 select (p.Item1, q.Item2)).ToHashSet();
        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var (x, y) in r.ToList())
            {
                foreach (var (a, z) in hop)
                {
                    if (a == y)
                    {
                        changed |= r.Add((x, z));
                    }
                }
            }
        }

        return Oracle.Text(r);
    }

    run.Insert("s", 1, 1);
    run.Insert("e1", 1, 2);
    run.Insert("e2", 2, 3);
    run.Insert("e2", 4, 5);
    run.StepAndCheck(Expected(run.Mirror), "s(1,1) e1(1,2) e2(2,3) e2(4,5)");
    run.Insert("e1", 3, 4);
    run.StepAndCheck(Expected(run.Mirror), "insert e1(3,4) only");
    run.Delete("e2", 2, 3);
    run.StepAndCheck(Expected(run.Mirror), "delete e2(2,3) only");
    var rnd = new Random(4);
    string[] tables = ["s", "e1", "e2"];
    for (var i = 0; i < 300; i++)
    {
        var ops = rnd.Next(1, 4);
        for (var k = 0; k < ops; k++)
        {
            run.Toggle(tables[rnd.Next(0, 3)], rnd.Next(0, 5), rnd.Next(0, 5));
        }

        run.StepAndCheck(Expected(run.Mirror), $"random tick {i}");
    }

    return Verdict(name, run);
}

// ---------------------------------------------------------------- d

static Result CaseD(string name, string[] outputs, bool bothBranches)
{
    var baseSource = bothBranches ? "ev" : "e";
    var (run, rejected) = TryCompile(name,
    [
        EdgeTable,
        "CREATE VIEW ev AS SELECT x, y FROM e WHERE x <> 99",
        $"CREATE VIEW tc AS WITH RECURSIVE r AS (SELECT x, y FROM {baseSource} UNION ALL SELECT r.x, ev.y FROM r JOIN ev ON r.y = ev.x) SELECT x, y FROM r",
    ], "tc", outputs);
    if (run is null)
    {
        return rejected!;
    }

    EdgeScript(run, "e", m => ClosureOf(m, "e"), randomTicks: 200, seed: 6);
    return Verdict(name, run);
}

static Result CaseD4()
{
    const string name = "d4 non-recursive CTE in the same WITH RECURSIVE";
    var (run, rejected) = TryCompile(name,
    [
        EdgeTable,
        "CREATE VIEW tc AS WITH RECURSIVE ev AS (SELECT x, y FROM e WHERE x <> 99), "
        + "r AS (SELECT x, y FROM ev UNION ALL SELECT r.x, ev.y FROM r JOIN ev ON r.y = ev.x) SELECT x, y FROM r",
    ], "tc");
    if (run is null)
    {
        return rejected!;
    }

    EdgeScript(run, "e", m => ClosureOf(m, "e"), randomTicks: 100, seed: 7);
    return Verdict(name, run);
}

static Result CaseD5()
{
    const string name = "d5 derived table (subquery) in the recursive branch";
    var (run, rejected) = TryCompile(name,
    [
        EdgeTable,
        "CREATE VIEW tc AS WITH RECURSIVE r AS (SELECT x, y FROM e UNION ALL "
        + "SELECT r.x, q.y FROM r JOIN (SELECT x, y FROM e WHERE x <> 99) q ON r.y = q.x) SELECT x, y FROM r",
    ], "tc");
    if (run is null)
    {
        return rejected!;
    }

    EdgeScript(run, "e", m => ClosureOf(m, "e"), randomTicks: 200, seed: 8);
    return Verdict(name, run);
}

static Result CaseD6()
{
    const string name = "d6 body reads a UNION (distinct) view";
    var (run, rejected) = TryCompile(name,
    [
        EdgeTable,
        "CREATE VIEW hop AS SELECT x, y FROM e UNION SELECT y AS x, x AS y FROM e",
        "CREATE VIEW tc AS WITH RECURSIVE r AS (SELECT x, y FROM hop UNION ALL SELECT r.x, hop.y FROM r JOIN hop ON r.y = hop.x) SELECT x, y FROM r",
    ], "tc");
    if (run is null)
    {
        return rejected!;
    }

    EdgeScript(run, "e", m =>
    {
        var sym = m.Pairs("e");
        foreach (var (a, b) in sym.ToList())
        {
            sym.Add((b, a));
        }

        return Oracle.Text(Oracle.Closure(sym));
    }, randomTicks: 200, seed: 9);
    return Verdict(name, run);
}

static Result CaseD7()
{
    const string name = "d7 recursive CTE reads an earlier recursive CTE";
    var (run, rejected) = TryCompile(name,
    [
        EdgeTable,
        "CREATE VIEW tc AS WITH RECURSIVE a AS (SELECT x, y FROM e UNION ALL SELECT a.x, e.y FROM a JOIN e ON a.y = e.x), "
        + "b AS (SELECT x, y FROM a UNION ALL SELECT b.x, e.y FROM b JOIN e ON b.y = e.x) SELECT x, y FROM b",
    ], "tc");
    if (run is null)
    {
        return rejected!;
    }

    EdgeScript(run, "e", m => ClosureOf(m, "e"), randomTicks: 100, seed: 10);
    return Verdict(name, run);
}

// ---------------------------------------------------------------- e: LogicalPlan built by hand

static (List<CreateTablePlan> Tables, RecursiveCtePlan Rcp, CteRef SelfRef, Schema RSchema) HandBuiltTc()
{
    SqlType big = new SqlBigintType(false);
    var tableSchema = new Schema([new SchemaColumn("x", big), new SchemaColumn("y", big)]);
    var tables = new List<CreateTablePlan> { new("e", tableSchema) };

    var eSchema = new Schema([new SchemaColumn("x", big, "e"), new SchemaColumn("y", big, "e")]);
    var rSchema = new Schema([new SchemaColumn("x", big), new SchemaColumn("y", big)]);
    var scanE = new ScanPlan("e", eSchema);

    // base: SELECT x, y FROM e
    var basePlan = new ProjectPlan(scanE,
        [new ProjectionItem(new ResolvedColumn(0, big), "x"), new ProjectionItem(new ResolvedColumn(1, big), "y")], rSchema);

    // The self-reference: CteRef's Plan setter is internal, so it can only hold the base plan.
    var selfRef = new CteRef("r", basePlan);
    var scanR = new CteScanPlan(selfRef, new Schema([new SchemaColumn("x", big, "r"), new SchemaColumn("y", big, "r")]));

    // step: SELECT r.x, e.y FROM r JOIN e ON r.y = e.x
    var join = new JoinPlan(scanR, scanE, JoinType.Inner, [new JoinEquality(1, 0, big)], null, scanR.Schema.Concat(eSchema));
    var recPlan = new ProjectPlan(join,
        [new ProjectionItem(new ResolvedColumn(0, big), "x"), new ProjectionItem(new ResolvedColumn(3, big), "y")], rSchema);

    var rcp = new RecursiveCtePlan(basePlan, recPlan, selfRef, rSchema);
    return (tables, rcp, selfRef, rSchema);
}

static Result RunHandBuilt(string name, List<CreateTablePlan> tables, LogicalPlan query, string? extra = null)
{
    CompiledProgram program;
    try
    {
        program = PlanToCircuit.CompileProgram(tables, [new ProgramView("tc", query, true)]);
    }
    catch (Exception ex)
    {
        return new Result(name, "no", "-", Msg(ex));
    }

    var run = new Run(program, "tc");
    EdgeScript(run, "e", m => ClosureOf(m, "e"), randomTicks: 200, seed: 11);
    return Verdict(name, run, extra);
}

static Result CaseE1()
{
    const string name = "e1 hand-built RecursiveCtePlan as the view's query";
    var (tables, rcp, _, _) = HandBuiltTc();
    return RunHandBuilt(name, tables, rcp, "CteRef.Plan left at the base plan; the view's query is the RecursiveCtePlan itself");
}

static Result CaseE2()
{
    const string name = "e2 hand-built, read through CteScanPlan (Plan not settable)";
    var (tables, _, selfRef, rSchema) = HandBuiltTc();
    var query = new CteScanPlan(selfRef, rSchema);
    return RunHandBuilt(name, tables, query, "a CteScanPlan of the self-ref compiles CteRef.Plan, which is only the base");
}

static Result CaseE3()
{
    const string name = "e3 hand-built, CteRef.Plan set by reflection";
    var (tables, rcp, selfRef, rSchema) = HandBuiltTc();
    typeof(CteRef).GetProperty(nameof(CteRef.Plan))!.GetSetMethod(nonPublic: true)!.Invoke(selfRef, [rcp]);
    var query = new CteScanPlan(selfRef, rSchema);
    return RunHandBuilt(name, tables, query, "the resolver's shape, cycle closed through the internal setter");
}

// ---------------------------------------------------------------- f

const string WeightedTable = "CREATE TABLE w (x BIGINT NOT NULL, y BIGINT NOT NULL, d BIGINT NOT NULL)";

static Result CompileOnly(string name, string[] statements, string view = "tc")
{
    var (run, rejected) = TryCompile(name, statements, view);
    return run is null ? rejected! : new Result(name, "yes", "(see note)", "compiled");
}

static Result CaseF1() => CompileOnly("f1 MIN aggregate inside the recursive branch",
[
    WeightedTable,
    "CREATE VIEW tc AS WITH RECURSIVE r AS (SELECT x, y, d FROM w UNION ALL "
    + "SELECT r.x, w.y, MIN(r.d + w.d) AS d FROM r JOIN w ON r.y = w.x GROUP BY r.x, w.y) SELECT x, y, MIN(d) AS d FROM r GROUP BY x, y",
]);

static Result CaseF1b()
{
    const string name = "f1b MIN outside the recursion (path enumeration)";
    var (run, rejected) = TryCompile(name,
    [
        WeightedTable,
        "CREATE VIEW tc AS WITH RECURSIVE r AS (SELECT x, y, d FROM w UNION ALL "
        + "SELECT r.x, w.y, r.d + w.d AS d FROM r JOIN w ON r.y = w.x) SELECT x, y, MIN(d) AS d FROM r GROUP BY x, y",
    ], "tc");
    if (run is null)
    {
        return rejected!;
    }

    // Shortest distances over paths of length >= 1 (Floyd–Warshall over the current weighted edges).
    static IEnumerable<string> Expected(Mirror m)
    {
        var dist = new Dictionary<(long, long), long>();
        foreach (var row in m.Set("w"))
        {
            var k = (row[0], row[1]);
            dist[k] = dist.TryGetValue(k, out var d) ? Math.Min(d, row[2]) : row[2];
        }

        var nodes = dist.Keys.SelectMany(k => new[] { k.Item1, k.Item2 }).Distinct().ToList();
        foreach (var k in nodes)
        {
            foreach (var i in nodes)
            {
                foreach (var j in nodes)
                {
                    if (dist.TryGetValue((i, k), out var a) && dist.TryGetValue((k, j), out var b)
                        && (!dist.TryGetValue((i, j), out var c) || a + b < c))
                    {
                        dist[(i, j)] = a + b;
                    }
                }
            }
        }

        return dist.Select(kv => $"{kv.Key.Item1},{kv.Key.Item2},{kv.Value}");
    }

    run.Insert("w", 1, 2, 5);
    run.Insert("w", 2, 3, 1);
    run.Insert("w", 1, 3, 10);
    run.StepAndCheck(Expected(run.Mirror), "DAG 1-2-3, 1-3");
    run.Insert("w", 3, 4, 2);
    run.StepAndCheck(Expected(run.Mirror), "insert 3-4");
    run.Delete("w", 2, 3, 1);
    run.StepAndCheck(Expected(run.Mirror), "delete 2-3");
    run.Insert("w", 2, 3, 1);
    run.Insert("w", 2, 4, 1);
    run.StepAndCheck(Expected(run.Mirror), "insert 2-3, 2-4");
    var acyclic = Verdict(name, run);
    string cycle;
    try
    {
        run.Insert("w", 4, 1, 1);
        var sw = Stopwatch.StartNew();
        run.Program.Step();
        cycle = $"a cycle stepped without error in {sw.Elapsed.TotalSeconds:F1}s";
    }
    catch (Exception ex)
    {
        cycle = "insert of a cycle: " + Msg(ex);
    }

    return acyclic with { Note = acyclic.Note + " (acyclic); " + cycle };
}

static Result CaseF2() => CompileOnly("f2 NOT EXISTS against a base table in the recursive branch",
[
    EdgeTable,
    "CREATE TABLE blocked (n BIGINT NOT NULL)",
    "CREATE VIEW tc AS WITH RECURSIVE r AS (SELECT x, y FROM e UNION ALL "
    + "SELECT r.x, e.y FROM r JOIN e ON r.y = e.x WHERE NOT EXISTS (SELECT 1 FROM blocked b WHERE b.n = e.y)) SELECT x, y FROM r",
]);

static Result CaseF3() => CompileOnly("f3 NOT EXISTS against the recursive relation",
[
    EdgeTable,
    "CREATE VIEW tc AS WITH RECURSIVE r AS (SELECT x, y FROM e UNION ALL "
    + "SELECT r.x, e.y FROM r JOIN e ON r.y = e.x WHERE NOT EXISTS (SELECT 1 FROM r r2 WHERE r2.x = e.y)) SELECT x, y FROM r",
]);

static Result CaseF4() => CompileOnly("f4 UNION instead of UNION ALL",
[
    EdgeTable,
    "CREATE VIEW tc AS WITH RECURSIVE r AS (SELECT x, y FROM e UNION SELECT r.x, e.y FROM r JOIN e ON r.y = e.x) SELECT x, y FROM r",
]);

static Result CaseF5() => CompileOnly("f5 two mutually recursive CTEs",
[
    EdgeTable,
    "CREATE VIEW tc AS WITH RECURSIVE odd AS (SELECT x, y FROM e UNION ALL SELECT ev.x, e.y FROM ev JOIN e ON ev.y = e.x), "
    + "ev AS (SELECT o.x, e.y FROM odd o JOIN e ON o.y = e.x) SELECT x, y FROM ev",
]);

static Result CaseF5b() => CompileOnly("f5b two mutually recursive views",
[
    EdgeTable,
    "CREATE VIEW odd AS SELECT x, y FROM e UNION ALL SELECT ev.x, e.y FROM ev JOIN e ON ev.y = e.x",
    "CREATE VIEW ev AS SELECT o.x, e.y FROM odd o JOIN e ON o.y = e.x",
], "ev");

static Result CaseF5c()
{
    const string name = "f5c mutual recursion as one tagged recursive CTE in SQL";
    // Odd(x,y) :- E(x,y). Even(x,z) :- Odd(x,y), E(y,z). Odd(x,z) :- Even(x,y), E(y,z). Tag 1 = Odd, 0 = Even.
    var (run, rejected) = TryCompile(name,
    [
        EdgeTable,
        "CREATE VIEW tc AS WITH RECURSIVE r AS (SELECT 1 AS tag, x, y FROM e UNION ALL "
        + "SELECT 1 - r.tag AS tag, r.x, e.y FROM r JOIN e ON r.y = e.x) SELECT tag, x, y FROM r",
    ], "tc");
    if (run is null)
    {
        return rejected!;
    }

    static IEnumerable<string> Expected(Mirror m)
    {
        var e = m.Pairs("e");
        var r = e.Select(p => (1L, p.Item1, p.Item2)).ToHashSet();
        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var (tag, x, y) in r.ToList())
            {
                foreach (var (a, b) in e)
                {
                    if (a == y)
                    {
                        changed |= r.Add((1 - tag, x, b));
                    }
                }
            }
        }

        return r.Select(t => $"{t.Item1},{t.Item2},{t.Item3}");
    }

    EdgeScript(run, "e", Expected, randomTicks: 300, seed: 17);
    return Verdict(name, run);
}

static Result CaseF6()
{
    const string name = "f6 SELECT DISTINCT in the recursive branch";
    var (run, rejected) = TryCompile(name,
    [
        EdgeTable,
        "CREATE VIEW tc AS WITH RECURSIVE r AS (SELECT DISTINCT x, y FROM e UNION ALL SELECT DISTINCT r.x, e.y FROM r JOIN e ON r.y = e.x) SELECT x, y FROM r",
    ], "tc");
    if (run is null)
    {
        return rejected!;
    }

    EdgeScript(run, "e", m => ClosureOf(m, "e"), randomTicks: 100, seed: 12);
    return Verdict(name, run);
}

static Result CaseF7() => CompileOnly("f7 LEFT JOIN in the recursive branch",
[
    EdgeTable,
    "CREATE VIEW tc AS WITH RECURSIVE r AS (SELECT x, y FROM e UNION ALL SELECT r.x, e.y FROM r LEFT JOIN e ON r.y = e.x) SELECT x, y FROM r",
]);

// ---------------------------------------------------------------- g

static Result CaseG1()
{
    const string name = "g1 input delta with weight 2 (recompute fallback)";
    var (run, rejected) = TryCompile(name,
    [
        EdgeTable,
        "CREATE VIEW tc AS WITH RECURSIVE r AS (SELECT x, y FROM e UNION ALL SELECT r.x, e.y FROM r JOIN e ON r.y = e.x) SELECT x, y FROM r",
    ], "tc");
    if (run is null)
    {
        return rejected!;
    }

    run.Push("e", [1, 2], 2);
    run.Insert("e", 2, 3);
    run.StepAndCheck(ClosureOf(run.Mirror, "e"), "e(1,2) at weight 2, e(2,3)");
    run.Delete("e", 1, 2);
    run.StepAndCheck(ClosureOf(run.Mirror, "e"), "delete one copy of e(1,2)");
    run.Insert("e", 3, 4);
    run.StepAndCheck(ClosureOf(run.Mirror, "e"), "insert e(3,4)");
    run.Delete("e", 1, 2);
    run.StepAndCheck(ClosureOf(run.Mirror, "e"), "delete the last copy of e(1,2)");
    run.Push("e", [5, 6], 3);
    run.Push("e", [2, 3], -1);
    run.StepAndCheck(ClosureOf(run.Mirror, "e"), "e(5,6) at weight 3 and delete e(2,3)");
    var rnd = new Random(13);
    for (var i = 0; i < 200; i++)
    {
        // Random multiset changes: weights -2..+3, never taking a row below zero.
        for (var k = 0; k < rnd.Next(1, 4); k++)
        {
            long[] row = [rnd.Next(0, 5), rnd.Next(0, 5)];
            var w = (long)rnd.Next(1, 4);
            if (run.Mirror.Contains("e", row) && rnd.Next(2) == 0)
            {
                w = -1;
            }

            run.Push("e", row, w);
        }

        run.StepAndCheck(ClosureOf(run.Mirror, "e"), $"random multiset tick {i}");
    }

    return Verdict(name, run, "output is a set (weight 1) whatever the input multiplicity");
}

static Result CaseG1b()
{
    const string name = "g1b non-linear TC, tick with a weight-2 delta";
    var (run, rejected) = TryCompile(name,
    [
        EdgeTable,
        "CREATE VIEW tc AS WITH RECURSIVE r AS (SELECT x, y FROM e UNION ALL SELECT a.x, b.y FROM r a JOIN r b ON a.y = b.x) SELECT x, y FROM r",
    ], "tc");
    if (run is null)
    {
        return rejected!;
    }

    run.Insert("e", 1, 2);
    run.Insert("e", 2, 3);
    run.Insert("e", 3, 4);
    run.Push("e", [9, 9], 2); // one weight-2 row anywhere in the tick switches to the full recompute
    var first = run.StepAndCheck(ClosureOf(run.Mirror, "e"), "chain + a weight-2 row");
    run.Insert("e", 4, 5);
    var second = run.StepAndCheck(ClosureOf(run.Mirror, "e"), "insert e(4,5) at weight 1");
    return new Result(name, "yes", first && !second ? "tick 1 yes, tick 2 **no**" : $"tick 1 {first}, tick 2 {second}",
        "the |w|>1 tick recomputes naively and is right; the next weight-1 tick is semi-naive again: " + (run.FirstMismatch ?? "no mismatch"));
}

static Result CaseG2()
{
    const string name = "g2 recursion that does not terminate";
    var (run, rejected) = TryCompile(name,
    [
        "CREATE TABLE t (x BIGINT NOT NULL)",
        "CREATE VIEW tc AS WITH RECURSIVE r AS (SELECT x FROM t UNION ALL SELECT x + 1 AS x FROM r) SELECT x FROM r",
    ], "tc");
    if (run is null)
    {
        return rejected!;
    }

    var notes = new List<string>();
    run.Insert("t", 0);
    var sw = Stopwatch.StartNew();
    try
    {
        run.Program.Step();
        notes.Add($"step returned after {sw.Elapsed.TotalSeconds:F1}s");
    }
    catch (Exception ex)
    {
        notes.Add($"step threw after {sw.Elapsed.TotalSeconds:F1}s: {Msg(ex)}");
    }

    try
    {
        notes.Add($"output then has {run.Output().Count} rows");
    }
    catch (Exception ex)
    {
        notes.Add("reading the output: " + Msg(ex));
    }

    try
    {
        run.Delete("t", 0);
        run.Program.Step();
        notes.Add($"next step (delete the seed) ran; output {run.Output().Count} rows");
    }
    catch (Exception ex)
    {
        notes.Add("next step: " + Msg(ex));
    }

    return new Result(name, "yes", "n/a", string.Join("; ", notes));
}

static Result CaseG3()
{
    const string name = "g3 long chain: cost per iteration and the 10,000 cap";
    const string reach = "CREATE VIEW tc AS WITH RECURSIVE r AS (SELECT y FROM e WHERE x = 0 UNION ALL SELECT e.y FROM r JOIN e ON r.y = e.x) SELECT y FROM r";
    var notes = new List<string>();
    foreach (var n in new[] { 1000, 2000, 4000, 10_001 })
    {
        var run = new Run(Compile([EdgeTable, reach], "tc"), "tc");
        run.Program.Table("e").Push(Enumerable.Range(0, n).Select(i => (new object?[] { (long)i, (long)(i + 1) }, 1L)));
        var sw = Stopwatch.StartNew();
        try
        {
            run.Program.Step();
            var first = sw.Elapsed.TotalSeconds;
            var rows = run.Output().Count;
            run.Program.Table("e").Insert((long)n, (long)(n + 1));
            sw.Restart();
            run.Program.Step();
            var append = sw.Elapsed.TotalMilliseconds;
            run.Program.Table("e").Delete((long)(n / 2), (long)(n / 2 + 1));
            sw.Restart();
            run.Program.Step();
            var cut = sw.Elapsed.TotalSeconds;
            var after = run.Output().Count;
            notes.Add($"n={n}: first step {first:F2}s ({rows} rows), append one edge {append:F1}ms, delete middle edge {cut:F2}s ({after} rows)");
        }
        catch (Exception ex)
        {
            notes.Add($"n={n}: threw after {sw.Elapsed.TotalSeconds:F2}s: {Msg(ex)}");
        }
    }

    return new Result(name, "yes", "n/a", string.Join("; ", notes));
}

// ---------------------------------------------------------------- h: Core

static Result CaseH1()
{
    const string name = "h1 Core SemiNaiveFixpoint, tagged union of two linear mutually recursive relations";
    // Odd(x,y) :- E(x,y).  Even(x,z) :- Odd(x,y), E(y,z).  Odd(x,z) :- Even(x,y), E(y,z).
    // Row (tag, x, y): tag 1 = Odd, 0 = Even, 2 = an edge (the import must share the row type).
    InputHandle<ZSet<(int, int, int), Z64>>? input = null;
    OutputHandle<ZSet<(int, int, int), Z64>>? output = null;
    var circuit = RootCircuit.Build(b =>
    {
        var (handle, edges) = b.ZSetInput<(int, int, int), Z64>();
        input = handle;
        var fix = b.SemiNaiveFixpoint<(int, int, int)>((scope, rec) =>
        {
            var e = scope.Import(edges);
            var odd1 = scope.Map(e, r => (1, r.Item2, r.Item3));
            var step = scope.Join(rec, e, l => l.Item3, r => r.Item2, (l, r) => (1 - l.Item1, l.Item2, r.Item3));
            return (odd1, step);
        });
        output = b.Output(fix);
    });

    var current = new HashSet<(int, int)>();
    var acc = new Dictionary<(int, int, int), long>();
    int ticks = 0, bad = 0;
    string? firstBad = null;

    void Step(IEnumerable<((int, int) Edge, long W)> changes)
    {
        var builder = new ZSetBuilder<(int, int, int), Z64>();
        foreach (var (edge, w) in changes)
        {
            builder.Add((2, edge.Item1, edge.Item2), new Z64(w));
            if (w > 0)
            {
                current.Add(edge);
            }
            else
            {
                current.Remove(edge);
            }
        }

        input!.Push(builder.Build());
        circuit.Step();
        ticks++;
        foreach (var (row, w) in output!.Current)
        {
            acc[row] = acc.GetValueOrDefault(row) + w.Value;
        }

        // Oracle: (node, parity) reachability.
        var expected = new HashSet<(int, int, int)>();
        foreach (var start in current.Select(e => e.Item1).Distinct())
        {
            var seen = new HashSet<(int, int)>();
            var queue = new Queue<(int, int)>();
            foreach (var (a, b2) in current.Where(e => e.Item1 == start))
            {
                if (seen.Add((b2, 1)))
                {
                    queue.Enqueue((b2, 1));
                }
            }

            while (queue.Count > 0)
            {
                var (node, parity) = queue.Dequeue();
                expected.Add((parity, start, node));
                foreach (var (_, next) in current.Where(e => e.Item1 == node))
                {
                    if (seen.Add((next, 1 - parity)))
                    {
                        queue.Enqueue((next, 1 - parity));
                    }
                }
            }
        }

        var actual = acc.Where(kv => kv.Value != 0).ToDictionary(kv => kv.Key, kv => kv.Value);
        if (!actual.Keys.ToHashSet().SetEquals(expected) || actual.Values.Any(v => v != 1))
        {
            bad++;
            firstBad ??= $"tick {ticks}: missing {expected.Except(actual.Keys).Count()}, extra {actual.Keys.Except(expected).Count()}";
        }
    }

    Step([((1, 2), 1), ((2, 3), 1), ((3, 4), 1)]);
    Step([((4, 1), 1)]);
    Step([((2, 3), -1)]);
    var rnd = new Random(14);
    for (var i = 0; i < 400; i++)
    {
        var changes = new List<((int, int), long)>();
        var touched = new HashSet<(int, int)>();
        for (var k = 0; k < rnd.Next(1, 4); k++)
        {
            var edge = (rnd.Next(0, 6), rnd.Next(0, 6));
            if (touched.Add(edge))
            {
                changes.Add((edge, current.Contains(edge) ? -1 : 1));
            }
        }

        Step(changes);
    }

    return new Result(name, "yes", bad == 0 ? "yes" : "**no**",
        bad == 0 ? $"{ticks} steps equal the oracle; base relations must be lifted to the tagged row type outside the loop" : $"{bad}/{ticks} differ; first: {firstBad}");
}

static Result CaseH23(bool naive)
{
    var name = naive ? "h3 Core Fixpoint (naive), non-linear TC" : "h2 Core SemiNaiveFixpoint, non-linear TC";
    InputHandle<ZSet<(int, int), Z64>>? input = null;
    OutputHandle<ZSet<(int, int), Z64>>? output = null;
    var circuit = RootCircuit.Build(b =>
    {
        var (handle, edges) = b.ZSetInput<(int, int), Z64>();
        input = handle;
        Stream<ZSet<(int, int), Z64>> fix;
        if (naive)
        {
            fix = b.Fixpoint<(int, int)>((scope, rec) =>
            {
                var e = scope.Import(edges);
                var step = scope.Join(rec, rec, l => l.Item2, r => r.Item1, (l, r) => (l.Item1, r.Item2));
                return scope.Distinct(scope.Union(e, step));
            });
        }
        else
        {
            fix = b.SemiNaiveFixpoint<(int, int)>((scope, rec) =>
            {
                var e = scope.Import(edges);
                var step = scope.Join(rec, rec, l => l.Item2, r => r.Item1, (l, r) => (l.Item1, r.Item2));
                return (e, step);
            });
        }

        output = b.Output(fix);
    });

    var current = new HashSet<(long, long)>();
    var acc = new Dictionary<(int, int), long>();
    int ticks = 0, bad = 0;
    string? firstBad = null;

    void Step(IEnumerable<((int, int) Edge, long W)> changes)
    {
        var builder = new ZSetBuilder<(int, int), Z64>();
        foreach (var (edge, w) in changes)
        {
            builder.Add(edge, new Z64(w));
            if (w > 0)
            {
                current.Add(edge);
            }
            else
            {
                current.Remove(edge);
            }
        }

        input!.Push(builder.Build());
        circuit.Step();
        ticks++;
        foreach (var (row, w) in output!.Current)
        {
            acc[row] = acc.GetValueOrDefault(row) + w.Value;
        }

        var expected = Oracle.Closure(current).Select(p => ((int)p.Item1, (int)p.Item2)).ToHashSet();
        var actual = acc.Where(kv => kv.Value != 0).ToDictionary(kv => kv.Key, kv => kv.Value);
        if (!actual.Keys.ToHashSet().SetEquals(expected) || actual.Values.Any(v => v != 1))
        {
            bad++;
            firstBad ??= $"tick {ticks}: missing [{string.Join(" ", expected.Except(actual.Keys).Take(6))}], extra [{string.Join(" ", actual.Keys.Except(expected).Take(6))}]";
        }
    }

    Step([((1, 2), 1), ((2, 3), 1), ((3, 4), 1)]);
    Step([((4, 1), 1)]);
    Step([((2, 3), -1)]);
    var rnd = new Random(15);
    for (var i = 0; i < 300; i++)
    {
        var changes = new List<((int, int), long)>();
        var touched = new HashSet<(int, int)>();
        for (var k = 0; k < rnd.Next(1, 4); k++)
        {
            var edge = (rnd.Next(0, 6), rnd.Next(0, 6));
            if (touched.Add(edge))
            {
                changes.Add((edge, current.Contains(edge) ? -1 : 1));
            }
        }

        Step(changes);
    }

    return new Result(name, "yes", bad == 0 ? "yes" : "**no**", bad == 0 ? $"{ticks} steps equal the oracle" : $"{bad}/{ticks} differ; first: {firstBad}");
}

static Result CaseH4()
{
    var methods = typeof(NestedScopeBuilder<int>)
        .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
        .Select(m => m.Name).Distinct().OrderBy(n => n);
    var ctor = typeof(NestedScopeBuilder<int>).GetConstructors(BindingFlags.Public | BindingFlags.Instance).Length;
    var ops = typeof(NestedOperators).GetMethods(BindingFlags.Public | BindingFlags.Static).Select(m => m.Name).Distinct().OrderBy(n => n);
    return new Result("h4 NestedScopeBuilder's public operators", "n/a", "n/a",
        $"NestedScopeBuilder: {string.Join(", ", methods)}; public constructors: {ctor}; NestedOperators: {string.Join(", ", ops)}");
}
