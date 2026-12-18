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
    public void TheGoal_AsOnDuckDb(string program, string goal)
    {
        Built built = Harness.BuildText(program);
        DbspProgram dbsp = new DbspCompiler(built.Model, built.Types, built.Algebra).Compile(goal);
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
    [InlineData("E(1, 2); @Recursive(P, 3); P(x, y) distinct :- E(x, y); P(x, z) distinct :- P(x, y), E(y, z);", "P", "recursive component")]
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
        DbspProgram dbsp = new DbspCompiler(built.Model, built.Types, built.Algebra).Compile(goal);
        Assert.Contains(message, dbsp.Error?.Message ?? "(compiles)", StringComparison.Ordinal);
    }

    [Fact]
    public void ATableOfTheDatabase_WithItsColumns_IsAnInput()
    {
        Built built = Harness.BuildText("Q(x + 1) :- T(x);");
        var compiler = new DbspCompiler(built.Model, built.Types, built.Algebra)
        {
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
