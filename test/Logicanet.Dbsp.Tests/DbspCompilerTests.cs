using System.Reflection;
using Logicanet.Compiler.Dbsp;
using Logicanet.Compiler.Sql;

namespace Logicanet.Dbsp.Tests;

/// <summary>
/// DbspNet's spelling of DuckDB's meaning, one construct each (<c>docs/dbsp.md</c>): a small program's goal on DbspNet
/// against rung 7's rows on DuckDB, and the printed program free of what DbspNet reads otherwise.
/// </summary>
public sealed class DbspCompilerTests
{
    [Theory]
    // UNION ALL BY NAME: the facts' fields in another order in each branch.
    [InlineData("P(a: 1, b: \"x\"); P(b: \"y\", a: 2);", "P")]
    // GROUP BY a position would be one group on DbspNet; and DuckDB's / is a DOUBLE (0.5, 1, 1.5, 2).
    [InlineData("T(1); T(2); T(3); T(4); Q(k, s? += x) distinct :- T(x), k == x / 2;", "Q")]
    // Strings with a quote; columns that are keywords of DbspNet.
    [InlineData("D(date: \"it's\", key: 1, next: 2, text: \"t\");", "D")]
    // 1 / 4 is 0.25; ToInt64; ^.
    [InlineData("R(x, y, z) :- x == 1 / 4, y == ToInt64(2.7), z == 2 ^ 10;", "R")]
    // @OrderBy DESC with @Limit: DuckDB's order, NULLs last.
    [InlineData("@OrderBy(O, \"col0 desc\"); @Limit(O, 2); O(x) :- x in [1, 3, 2];", "O")]
    // A record and a list.
    [InlineData("L(r: {a: 1, b: [\"x\", \"y\"]}, n: Size([1, 2, 3]));", "L")]
    // ++= of strings and of lists, without DuckDB's lambda (the values in an order where SQL leaves it open).
    [InlineData("S(\"a\") ++= \"x\"; S(\"b\") ++= \"y\"; S(\"b\") ++= \"zz\"; T(k, Length(s)) :- S(k) = s;", "T")]
    [InlineData("M(\"a\") ++= [1]; M(\"b\") ++= [2]; M(\"b\") ++= [3]; N(k, Size(l)) :- M(k) = l;", "N")]
    // ++= of a group with a NULL is NULL, as DuckDB's fold.
    [InlineData("D(\"g\", \"a\"); D(\"g\", null); D(\"g\", \"b\"); D(\"h\", \"c\"); S(k) ++= v :- D(k, v);", "S")]
    // A number and a boolean as text, as DuckDB writes them (SqlDialect.DuckDb).
    [InlineData("X(ToString(0.00001), ToString(1 / 3), ToString(1 > 0));", "X")]
    // Loops as WITH MUTUALLY RECURSIVE (5c). Three rounds and the final pass cut a chain of six edges at paths of four.
    [InlineData(Chain + "@Recursive(P, 3); P(x, y) distinct :- E(x, y); P(x, z) distinct :- P(x, y), E(y, z);", "P")]
    // Until nothing changes (-1), over a cycle.
    [InlineData(Chain + "E(7, 1); @Recursive(P, -1); P(x, y) distinct :- E(x, y); P(x, z) distinct :- P(x, y), E(y, z);", "P")]
    // A round in order: B reads A's new value of the same round, A reads B's of the round before.
    [InlineData("@Recursive(A, 3); A(0); A(x + 1) :- B(x), x < 10; B(x) :- A(x); R(a, b) :- a = Max{x :- A(x)}, b = Max{x :- B(x)};", "R")]
    // An aggregate in the loop: the distances of a chain within five rounds.
    [InlineData(Chain + "@Recursive(D, 5); D(1) Min= 0; D(y) Min= D(x) + 1 :- E(x, y);", "D")]
    // Three members, each the maximum of the one before (duckdb_diamond_abc_test's).
    [InlineData("@Recursive(A, 4); A() Max= 0; A() Max= C() + 1; B() Max= A() + 1; C() Max= B() + 1; R(A(), B(), C());", "R")]
    // A member's columns named as DbspNet's keywords (quoted in the block's header and views too).
    [InlineData("@Recursive(P, 3); P(first: 1, last: 1); P(first: x, last: y + 1) :- P(first: x, last: y), y < 4;", "P")]
    // A DECIMAL that keeps its scale (a sum's) is DbspNet's as DuckDB's.
    [InlineData("@Recursive(S, 5); S(0.5); S(x + 0.5) :- S(x), x < 2;", "S")]
    public void TheGoal_AsOnDuckDb(string program, string goal)
    {
        Built built = Harness.BuildText(program);
        DbspProgram dbsp = new DbspCompiler(built.Model, built.Types, built.Algebra) { ViewColumns = Harness.ViewColumns }.Compile(goal);
        ExecutionPlan plan = new SqlCompiler(built.Model, built.Types, built.Algebra, Materialization.Temporary).Compile(goal);
        Assert.True(plan.Error is null, plan.Error?.Message);
        Assert.Equal("ok", Harness.Outcome(plan, dbsp, built.ImportRoot));

        string text = string.Join("\n", dbsp.Statements);
        Assert.DoesNotContain("BY NAME", text, StringComparison.Ordinal);
        Assert.DoesNotContain("E'", text, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"GROUP BY \d", text);
        Assert.DoesNotContain("lambda", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("E(1, 2); @Recursive(P, 10, stop: S); P(x, y) distinct :- E(x, y); P(x, z) distinct :- P(x, y), E(y, z); S() :- P(1, 2);", "P", "which has a stop condition")]
    [InlineData("@Recursive(N, 10, mode: \"iterative\"); N() = 0 :- ~N(); N() = N() + 1;", "N", "of the iterative style")]
    [InlineData("Q(x) :- T(x);", "Q", "reads the table T of the database")]
    [InlineData("Q(Fingerprint(\"a\"));", "Q", "Fingerprint and the functions built on it")]
    [InlineData("Q(ReadFile(\"a.txt\"));", "Q", "ReadFile reads a file with DuckDB's read_text")]
    [InlineData("Q(Rand());", "Q", "Rand is volatile")]
    [InlineData("Q(CurrentTimestamp());", "Q", "CurrentTimestamp is volatile")]
    [InlineData("Q(UniqueNumber());", "Q", "UniqueNumber draws from a DuckDB sequence")]
    // DuckDB's functions by name (U2): DbspNet's NOW() is a logical clock, another value.
    [InlineData("Q(now());", "Q", "DuckDB's now reads the clock")]
    [InlineData("Q(random());", "Q", "DuckDB's random is volatile")]
    [InlineData("Q(hash(\"a\"));", "Q", "DuckDB's hash gives DuckDB's values")]
    public void Refusals(string program, string goal, string message)
    {
        Built built = Harness.BuildText(program);
        DbspProgram dbsp = new DbspCompiler(built.Model, built.Types, built.Algebra) { ViewColumns = Harness.ViewColumns }.Compile(goal);
        Assert.Contains(message, dbsp.Error?.Message ?? "(compiles)", StringComparison.Ordinal);
    }

    private const string Chain = "E(1, 2); E(2, 3); E(3, 4); E(4, 5); E(5, 6); E(6, 7); ";

    [Theory]
    [InlineData("@Recursive(P, 3);", "WITH MUTUALLY RECURSIVE (RETURN AT RECURSION LIMIT 3)")]
    [InlineData("@Recursive(P, -1);", "WITH MUTUALLY RECURSIVE (RETURN AT RECURSION LIMIT 1000000000)")]
    public void ALoop_IsOneMutuallyRecursiveBlock_ItsDepthItsLimit(string annotation, string block)
    {
        Built built = Harness.BuildText(Chain + annotation + " P(x, y) distinct :- E(x, y); P(x, z) distinct :- P(x, y), E(y, z);");
        DbspProgram program = new DbspCompiler(built.Model, built.Types, built.Algebra) { ViewColumns = Harness.ViewColumns }.Compile("P");
        Assert.Null(program.Error);
        string loop = Assert.Single(program.Statements, s => s.StartsWith("CREATE VIEW logicanet_loop_P AS ", StringComparison.Ordinal));
        Assert.Contains(block, loop, StringComparison.Ordinal);
        Assert.Contains(program.Statements, s => s.StartsWith("CREATE VIEW logicanet_state_P AS SELECT", StringComparison.Ordinal));
    }

    [Theory]
    // DuckDB's scale grows with each product (DECIMAL(12,1), (14,2), …); DbspNet caps it and would round silently.
    [InlineData("@Recursive(S, 12); S(1.5); S(x * 1.5) :- S(x), x < 1000;", "S", "a DECIMAL whose scale grows")]
    // One table on DuckDB, one name twice in the block.
    [InlineData("@Recursive(Ab, 3); Ab(1); Ab(x + 1) :- AB(x), x < 10; AB(x) :- Ab(x); Q(x) :- Ab(x);", "Q", "differ only in the case")]
    // An error of a relation the loop reads is that relation's.
    [InlineData("@Ground(D); D(DateAddDay(\"2020-01-01\", 1)); E(1, 2); E(2, 3); @Recursive(P, 3); P(x, y) distinct :- E(x, y); P(x, z) distinct :- P(x, y), E(y, z); Q(x, y, d) :- P(x, y), D(d);", "Q", "a relation DbspNet does not compile")]
    public void ALoop_Refused(string program, string goal, string message)
    {
        Built built = Harness.BuildText(program);
        DbspProgram dbsp = new DbspCompiler(built.Model, built.Types, built.Algebra) { ViewColumns = Harness.ViewColumns }.Compile(goal);
        Assert.Contains(message, dbsp.Error?.Message ?? "(compiles)", StringComparison.Ordinal);
    }

    [Fact]
    public void ALoop_WithoutViewColumns_IsAnError()
    {
        Built built = Harness.BuildText(Chain + "@Recursive(P, 3); P(x, y) distinct :- E(x, y); P(x, z) distinct :- P(x, y), E(y, z);");
        DbspProgram program = new DbspCompiler(built.Model, built.Types, built.Algebra).Compile("P");
        Assert.Contains("DbspCompiler.ViewColumns", program.Error?.Message ?? "(compiles)", StringComparison.Ordinal);
    }

    [Fact]
    public void ATableOfTheDatabase_WithItsColumns_IsAnInput()
    {
        Built built = Harness.BuildText("Q(x + 1) :- T(x);");
        var compiler = new DbspCompiler(built.Model, built.Types, built.Algebra)
        {
            ViewColumns = Harness.ViewColumns,
            Tables = new Dictionary<string, string>(StringComparer.Ordinal) { ["T"] = "col0 INTEGER" },
        };
        DbspProgram program = compiler.Compile("Q");
        Assert.Null(program.Error);
        Assert.Equal(["T"], program.Inputs);
        Assert.Equal("CREATE TABLE T (col0 INTEGER)", program.Statements[0]);

        var compiled = Harness.Compile(program);
        compiled.Table(compiled.Inputs.Keys.Single()).Insert(41);
        compiled.Step();
        Assert.Equal(42, Convert.ToInt32(compiled.Outputs[program.Output!].CurrentView.Single().Key[0], System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void TheKeywordsQuoted_AreDbspNetsLexers()
    {
        var keywords = (System.Collections.IDictionary)typeof(DbspNet.Sql.Parser.Parser).Assembly
            .GetType("DbspNet.Sql.Parser.Lexer")!
            .GetField("Keywords", BindingFlags.NonPublic | BindingFlags.Static)!
            .GetValue(null)!;
        Assert.Equal(
            keywords.Keys.Cast<string>().Order(StringComparer.Ordinal),
            SqlPrinter.DbspNetKeywordSet.Order(StringComparer.Ordinal));
    }
}
