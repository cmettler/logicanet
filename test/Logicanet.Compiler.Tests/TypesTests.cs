using Logicanet.Compiler.Core;
using Logicanet.Compiler.Model;
using Logicanet.Compiler.Types;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Tests;

/// <summary>Rung 4 on small programs: the reference's behaviour as report 08 verified it, and the defects fixed.</summary>
public sealed class TypesTests
{
    [Theory]
    [InlineData("TC(x, y) :- E(x, y); TC(x, y) :- TC(x, z), E(z, y); E(1, 2);", "TC", "type TC(Num, Num);")]
    [InlineData("N() = 0; N() = N() + 1 :- N() < 10;", "N", "type N() = Num;")]
    [InlineData("D(x) Min= 0 :- x == \"a\"; D(y) Min= D(x) + w :- E(x, y, w);", "D", "type D(Str) = Num;")]
    [InlineData("Even(0); Even(n + 1) :- Odd(n), n < 9; Odd(n + 1) :- Even(n), n < 9;", "Odd", "type Odd(Num);")]
    [InlineData("P(null, \"s\"); P(y, x) :- P(x, y);", "P", "type P(Str, Str);")]
    public void RecursionIsTyped(string program, string predicate, string signature) =>
        Assert.Equal(signature, Types(program).Signatures[predicate].Render());

    // The reference types a recursive predicate by two applications of its rules to unknown columns, not to a
    // fixpoint: which member of a ring keeps an unknown column depends on the order of a round (report 08 §7.3).
    [Fact]
    public void RecursionLeavesColumnsTheReferenceLeavesUnknown()
    {
        ProgramTypes ring = Types("A(x) :- B(x); B(x) :- C(x); C(x) :- A(x); C(1);");
        Assert.Equal("type A(Any);", ring.Signatures["A"].Render());
        Assert.Equal("type B(Num);", ring.Signatures["B"].Render());
        Assert.Equal("type C(Num);", ring.Signatures["C"].Render());
        Assert.Equal("type P(Str, Any, Str);", Types("P(null, null, \"s\"); P(c, a, b) :- P(a, b, c);").Signatures["P"].Render());
    }

    [Fact]
    public void EachRecursiveRuleIsTypedPerPhase()
    {
        ProgramTypes types = Types("P(1); P(b) :- P(a), Size([a]) > 0, b == 2;");
        Clause recursive = types.Typings.First(t => t.Clause.Body is not null).Clause;
        Assert.Equal(
            [TypingPhase.Template, TypingPhase.Step, TypingPhase.Final],
            types.TypingsOf(recursive).Select(static t => t.Phase));
        ListTerm list = CoreNodes.Descendants(recursive).OfType<ListTerm>().Single();
        Assert.Equal(["[Singular]", "[Singular]", "[Num]"], types.TypingsOf(recursive).Select(t => t.TypeOf(list).Render()));
    }

    [Fact]
    public void CallsCopySignatures()
    {
        ProgramTypes types = Types(
            "P(x) :- Ext(x);\nQ() :- P(a), P(b), a + 1 == 2, b ++ \"s\" == \"t\";\nSame(x, x) :- Ext(x);\nR(a, b) :- Same(a, b), a == 1;");
        Assert.Equal("type R(Num, Num);", types.Signatures["R"].Render());
        Assert.Equal("type P(Any);", types.Signatures["P"].Render());
    }

    [Fact]
    public void CallersSeeASnapshot()
    {
        ProgramTypes types = Types("L([]); M(x) :- L(x), x == [1];");
        Assert.Equal("type L([Singular]);", types.Signatures["L"].Render());
        Assert.Equal("type M([Num]);", types.Signatures["M"].Render());
    }

    [Fact]
    public void RestArgumentsAndColumnNames()
    {
        ProgramTypes rest = Types("Q(1, \"s\", c: true) = 5;\nA(r) :- Q(x, ..r);\nP(..r) :- Q(..r);\nB(x, y) :- P(x, c: y);");
        // C3 fixed: r leaves out the field written before it (the reference types it as the whole row).
        Assert.Equal("type A({1: Str, c: Bool, logica_value: Num});", rest.Signatures["A"].Render());
        Assert.Equal("type P(*: {0: Num, 1: Str, c: Bool, logica_value: Num});", rest.Signatures["P"].Render());
        Assert.Equal("type B(Num, Bool);", rest.Signatures["B"].Render());
        Assert.Equal("type Q(Num, Str);", Types("P(col0: 1, col1: \"s\");\nQ(x, y) :- P(x, y);").Signatures["Q"].Render());
    }

    [Theory]
    [InlineData("T(1); T(\"a\");", "T(\"a\")", "Expression \"a\" is implied to be Str and simultaneously Num, which is impossible.")]
    [InlineData("T(x, y) :- x == \"a\" + 1, y == 1, y == \"s\";", "T(x, y) :- x == \"a\" + 1, y == 1, y == \"s\"",
        "Variable y is implied to be Num and simultaneously Str, which is impossible.")]
    [InlineData("T() :- 1 == \"a\", true == Length(5);", "T() :- 1 == \"a\", true == Length(5)",
        "Expression Length(5) is implied to be Num and simultaneously Bool, which is impossible.")]
    [InlineData("C3(x, y) :- y == x ++ x, x in [1, 2];", "C3(x, y) :- y == x ++ x, x in [1, 2]",
        "Variable x is implied to be Str and simultaneously Num, which is impossible.")]
    [InlineData("T(x) :- x == [1], x == [\"a\"];", "T(x) :- x == [1], x == [\"a\"]",
        "Variable x is implied to be [(Num != Str)] and simultaneously [(Str != Num)], which is impossible.")]
    [InlineData("P({a: 1});\nS(r) :- x == r.bb, y == r.cc, z == r.dd;\nT() :- P(r), S(r);", "T() :- P(r), S(r)",
        "Variable r is a record {a: Num} and it does not have field bb, which is addressed.")]
    [InlineData("P(1);\nP(x) :- P(y), x == 2, Length(y) > 0;", "P(x) :- P(y), x == 2, Length(y) > 0",
        "Variable y is implied to be Num and simultaneously Str, which is impossible.")]
    [InlineData("T(x) :- x == [[1]];", "T(x) :- x == [[1]]",
        "Expression [1] belongs to a list, but is implied to be [Num]. Logica has to follow existing DB practice (Posgres, "
        + "BigQuery) and disallow lists to be elements of lists. This includes ArgMaxK and ArgMinK aggregations, as they "
        + "build lists. Kindly wrap your inner list into a single field record.")]
    public void TypeErrors(string program, string context, string error) =>
        Assert.Equal($"Type analysis:\n{context}\n\n[ Error ] {error}", Error(program));

    [Theory]
    [InlineData("P(1);\nQ(x) :- x == P(1) + 1;", "Q(x) :- x == P(1) + 1", "Predicate P is not a function, but was called as such.")]
    [InlineData("P(a: 1);\nQ(x) :- P(a: x, b: 2);", "Q(x) :- P(a: x, b: 2)", "Predicate P does not have argument b, but it was addressed.")]
    [InlineData("P(x) :- T(x);\nP(a: 1);", "P(a: 1)", "Predicate P has inconcistent rules, some include field a while others do not.")]
    public void ErrorsOfCalls(string program, string context, string error) =>
        Assert.Equal($"Type analysis:\n{context}\n\n[ Error ] {error}", Error(program));

    [Theory]
    [InlineData("{}", "logicarecord893574736")]
    [InlineData("{a: Num, b: Str}", "logicarecord897399178")]
    [InlineData("{é: Num}", "logicarecord993913275")]
    public void RecordTypeNames(string rendered, string name) => Assert.Equal(name, TypeNames.RecordTypeName(rendered));

    [Fact]
    public void ThePreambleOfAProgramWithoutRecordsHasTheLibrarysFourTypes()
    {
        const string Expected =
            "-- Logica type: logicarecord481217614\n"
            + "drop type if exists logicarecord481217614 cascade; create type logicarecord481217614 as struct(r logicarecord893574736);\n"
            + "\n-- Logica type: logicarecord383307722\n"
            + "drop type if exists logicarecord383307722 cascade; create type logicarecord383307722 as struct(a timestamp);\n"
            + "\n-- Logica type: logicarecord519939597\n"
            + "drop type if exists logicarecord519939597 cascade; create type logicarecord519939597 as struct(args text[], predicate text);\n"
            + "\n-- Logica type: logicarecord943788025\n"
            + "drop type if exists logicarecord943788025 cascade; create type logicarecord943788025 as struct(model logicarecord519939597[], model_id double);\n";
        Assert.Equal(Expected, Types("Q(1);").Preamble);
    }

    [Fact]
    public void ARecordTypeIsDefinedAfterTheTypesItContains()
    {
        ProgramTypes types = Types("Q({a: 1, b: [{c: \"x\"}]});");
        string[] own = [.. types.Definitions.Select(static d => d.Key).Where(static k => k.Contains('c', StringComparison.Ordinal) && !k.Contains("args", StringComparison.Ordinal))];
        Assert.Equal(["{c: Str}", "{a: Num, b: [{c: Str}]}"], own);
    }

    [Fact]
    public void OtherEnginesAreNotTyped()
    {
        Assert.False(Types("@Engine(\"sqlite\"); Q(1);").IsTyped);
        Assert.False(Types("@Engine(\"duckdb\", type_checking: false); Q(1);").IsTyped);
        Assert.True(Types("@Engine(\"duckdb\"); Q(1);").IsTyped);
    }

    // Defects of the reference (report 08 §14), fixed.
    [Fact]
    public void SiblingAggregationsHaveScopesOfTheirOwn() =>
        Assert.Equal(
            "type T([Num], [Str], [Bool]);",
            Types("T(a, b, c) :- a = List{x :- x in [1]}, b = List{x :- x in [\"s\"]}, c = List{x :- x in [true]};").Signatures["T"].Render());

    [Fact]
    public void AConflictBetweenRecordFieldsIsAnError() =>
        Assert.StartsWith(
            "Type analysis:\nR() :- P(r), Q(r)\n\n[ Error ] Variable r is implied to be {a: ",
            Error("P({a: 1});\nQ({a: \"s\"});\nR() :- P(r), Q(r);"));

    [Fact]
    public void APredicateNamedLikeABuiltInKeepsItsTypesToItself()
    {
        ProgramTypes types = Types("Greatest(a, b) = a + b;\nT() :- U(\"a\" == \"b\");\nU(x) :- x == true;");
        Assert.Equal("type Greatest(Num, Num, Num, Num, Num, Num, Num, Num) = Num;", types.Signatures["Greatest"].Render());
        Assert.Equal("type U(Bool);", types.Signatures["U"].Render());
    }

    [Fact]
    public void AnAggregatingPredicateNamedLikeABuiltInIsTyped() =>
        Assert.Equal("type Count(Num) = Num;", Types("T(1); T(2);\nCount(x) += 1 :- T(x);").Signatures["Count"].Render());

    [Fact]
    public void ATypeThatContainsItselfIsAnError() =>
        Assert.Equal(
            "Type analysis:\nT(x) :- x == {a: x}\n\n[ Error ] Variable x is implied to contain itself, which is impossible.",
            Error("T(x) :- x == {a: x};"));

    [Fact]
    public void ARuleWithFewerFieldsIsInconsistent() =>
        Assert.Equal(
            "Type analysis:\nP(a: 2)\n\n[ Error ] Predicate P has inconcistent rules, some include field b while others do not.",
            Error("P(a: 1, b: 3);\nP(a: 2);"));

    [Fact]
    public void AConflictWithoutTextIsReported() =>
        Assert.StartsWith(
            "Type analysis:\nQ(a[0], a[0, 1], b[i]) :- T(a, b, i)\n\n[ Error ] Expression Q(a[0], a[0, 1], b[i]) :- T(a, b, i) belongs to a list",
            Error("Q(a[0], a[0, 1], b[i]) :- T(a, b, i);"));

    private static ProgramTypes Types(string program) =>
        ProgramTypes.Infer(ProgramModel.Build(CoreLowering.Lower(LogicaParser.ParseFile(program).Rules)));

    private static string Error(string program) => Assert.Throws<LogicaCompileException>(() => Types(program)).Message;
}
