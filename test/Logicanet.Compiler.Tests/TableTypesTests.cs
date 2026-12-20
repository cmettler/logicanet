using System.Collections.Immutable;
using Logicanet.Compiler.Algebra;
using Logicanet.Compiler.Core;
using Logicanet.Compiler.Model;
using Logicanet.Compiler.Sql;
using Logicanet.Compiler.Types;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Tests;

/// <summary>
/// Rung 4 given the column types of tables (<see cref="ProgramTypes.Infer"/>): a predicate without rules is a table of
/// the database whose columns the reference leaves unknown; given their types, the program is typed as if it had facts
/// of them. Without them nothing changes (the correspondence tests).
/// </summary>
public sealed class TableTypesTests
{
    private static readonly PredicateSignature Numbers = Table("T", (FieldKey.Of(0), AtomType.Num), (FieldKey.Of(1), AtomType.Num));

    public static TheoryData<string> Programs() => Corpus.Names();

    [Fact]
    public void ARuleThatNeedsATablesTypesCompilesWithThem()
    {
        const string Program = "Q(l: [a, b]) :- T(a, b);";

        // Without them, the reference's error: a list literal's element type is printed, so it must be known.
        Assert.Equal("type Q(l: [Singular]);", Types(Program).Signatures["Q"].Render());
        Assert.Equal(
            "Type is needed, but not determined for [a, b]. Please give hints with ~ operator!",
            Compile(Program, "Q").Error?.Message);

        ProgramTypes types = Types(Program, Numbers);
        Assert.Equal("type Q(l: [Num]);", types.Signatures["Q"].Render());
        Assert.Equal("type T(Num, Num);", types.Signatures["T"].Render());
        Assert.Equal(["[{\"l\":[1.0,2.0]}]"], Run(Program, "Q", "CREATE TABLE T AS SELECT 1.0::DOUBLE AS col0, 2.0::DOUBLE AS col1", Numbers));
    }

    [Fact]
    public void ARecordAndAListColumn()
    {
        PredicateSignature table = Table(
            "T",
            (FieldKey.Of("r"), new RecordType([new(FieldKey.Of("z"), AtomType.Num), new(FieldKey.Of("w"), AtomType.Str)], isClosed: true)),
            (FieldKey.Of("l"), new ListType(AtomType.Str)));
        const string Program = "Q(z:, s:, rs: [r]) :- T(r:, l:), z == r.z, s in l;";
        Assert.Equal("type Q(z: Any, s: Singular, rs: [{z: Any}]);", Types(Program).Signatures["Q"].Render());
        Assert.Equal("type Q(z: Num, s: Str, rs: [{w: Str, z: Num}]);", Types(Program, table).Signatures["Q"].Render());
        Assert.Equal(
            ["[{\"z\":1.0,\"s\":\"p\",\"rs\":[{\"w\":\"a\",\"z\":1.0}]},{\"z\":1.0,\"s\":\"q\",\"rs\":[{\"w\":\"a\",\"z\":1.0}]}]"],
            Run(Program + "\n@OrderBy(Q, \"s\");", "Q", "CREATE TABLE T AS SELECT {'z': 1.0::DOUBLE, 'w': 'a'} AS r, ['p', 'q'] AS l", table));

        // The record is closed, as a record literal of its facts would be: a field it lacks is an error.
        const string Lacking = "P(v) :- T(r:), v == r.y;";
        Assert.Equal("type P(Any);", Types(Lacking).Signatures["P"].Render());
        Assert.Contains("does not have field y", Error(Lacking, table), StringComparison.Ordinal);
    }

    [Fact]
    public void APredicateWithRulesKeepsTheTypesOfItsRules()
    {
        ProgramTypes types = Types("T(1, 2);\nQ(x) :- T(x, y);", Table("T", (FieldKey.Of(0), AtomType.Str), (FieldKey.Of(1), AtomType.Str)));
        Assert.Equal("type T(Num, Num);", types.Signatures["T"].Render());
        Assert.Equal("type Q(Num);", types.Signatures["Q"].Render());
    }

    [Fact]
    public void AHintAgainstATablesTypeIsTheErrorItsFactsWouldGive()
    {
        string facts = Error("T(\"a\");\nQ(x) :- T(x), x ~ Num;");
        Assert.Contains("simultaneously", facts, StringComparison.Ordinal);
        Assert.Equal(facts, Error("Q(x) :- T(x), x ~ Num;", Table("T", (FieldKey.Of(0), AtomType.Str))));
    }

    // A table counts in the order of typing as a predicate of facts: A reads it, so A is typed with B, after C, and B's
    // inconsistent rules are found first, as with T's facts (as a table without types T counts nothing, A comes first).
    [Fact]
    public void ATableCountsInTheOrderOfTypingAsItsFactsWould()
    {
        const string Program = "B(x) :- C(x);\nB(z: 1);\nC(1);\nA(x) :- T(x);\nA(y: 1);";
        string facts = Error("T(2);\n" + Program);
        Assert.Contains("Predicate B has inconcistent rules", facts, StringComparison.Ordinal);
        Assert.Equal(facts, Error(Program, Table("T", (FieldKey.Of(0), AtomType.Num))));
        Assert.Contains("Predicate A has inconcistent rules", Error(Program), StringComparison.Ordinal);
    }

    [Fact]
    public void AFunctionalTableIsCalled()
    {
        PredicateSignature table = Table("Limit", (FieldKey.LogicaValue, AtomType.Num));
        Assert.Equal("type Q(Any);", Types("Q(x) :- x == Limit();").Signatures["Q"].Render());
        Assert.Equal("type Q(Num);", Types("Q(x) :- x == Limit();", table).Signatures["Q"].Render());
    }

    [Fact]
    public void AConflictIsNotAColumnsType()
    {
        Assert.Throws<ArgumentException>(() => Types("Q(x) :- T(x);", Table("T", (FieldKey.Of(0), new BadType(AtomType.Num, AtomType.Str)))));
        Assert.Throws<ArgumentException>(() => Types("Q(x) :- T(x);", Numbers, Numbers));
    }

    // Symmetry: every predicate made only of facts made a table, given the signature its facts have, leaves every
    // other signature, and the types of every other clause in every phase, as the facts gave them.
    [Theory]
    [MemberData(nameof(Programs))]
    public void TablesTypedAsTheirFactsTypeTheProgramAsTheFactsDo(string name)
    {
        IReadOnlyList<Rule> rules = Corpus.Parse(name).Rules;
        ProgramModel model;
        ProgramTypes original;
        try
        {
            model = TypesCorrespondenceTests.DuckDbModel(rules);
            original = ProgramTypes.Infer(model);
        }
        catch (LogicaCompileException)
        {
            // The program fails before or in typing.
            return;
        }

        ImmutableHashSet<string> facts = Facts(model);
        if (!original.IsTyped || facts.IsEmpty)
        {
            return;
        }

        ProgramModel changed;
        try
        {
            changed = TypesCorrespondenceTests.DuckDbModel(rules, core => new CoreProgram([.. core.Clauses.Where(c => !facts.Contains(c.Predicate))]));
        }
        catch (LogicaCompileException)
        {
            // Facts that make a functor (@Make) cannot leave the program.
            return;
        }

        ProgramTypes types = ProgramTypes.Infer(changed, facts.Select(f => original.Signatures[f]));
        Assert.Equal(Signatures(original), Signatures(types));
        Assert.Equal(Typings(original, facts), Typings(types, facts));
    }

    private static PredicateSignature Table(string name, params (FieldKey Key, LogicaType Type)[] columns) =>
        new PredicateSignature(name, [.. columns.Select(static c => new KeyValuePair<FieldKey, LogicaType>(c.Key, c.Type))]);

    private static ProgramModel Model(string program) =>
        ProgramModel.Build(CoreLowering.Lower(LogicaParser.ParseFile("@Engine(\"duckdb\");\n" + program).Rules));

    private static ProgramTypes Types(string program, params PredicateSignature[] tables) => ProgramTypes.Infer(Model(program), tables);

    private static string Error(string program, params PredicateSignature[] tables) =>
        Assert.Throws<LogicaCompileException>(() => Types(program, tables)).Message;

    private static ExecutionPlan Compile(string program, string goal, params PredicateSignature[] tables)
    {
        ProgramModel model = Model(program);
        ProgramTypes types = ProgramTypes.Infer(model, tables);
        return new SqlCompiler(model, types, new ProgramAlgebra(model, types), Materialization.Temporary).Compile(goal);
    }

    // The goal's rows as DuckDB's JSON of the result, over the table that setup makes.
    private static List<string?> Run(string program, string goal, string setup, params PredicateSignature[] tables)
    {
        ExecutionPlan plan = Compile(program, goal, tables);
        Assert.True(plan.Error is null, plan.Error?.Message);
        using var host = new DuckDbHost();
        host.Execute(setup);
        PlanRunner.Run(plan, host);
        return host.Lines($"SELECT CAST(to_json(list(t)) AS VARCHAR) FROM ({SqlPrinter.Print(plan.Result!)}) AS t");
    }

    // The predicates made only of facts (no body, not distinct, mentioning no predicate the program defines), that no
    // annotation names, as IncrementalTests of Logicanet.Dbsp.Tests chooses them; and of those the ones that are rows:
    // no variable and no aggregation (ArgMax2(x) = ArgMaxK(x, 2) is a function, which IncrementalTests leaves in the
    // program because it does not run).
    private static ImmutableHashSet<string> Facts(ProgramModel model)
    {
        var annotated = model.Program.Clauses.Where(static c => c.IsAnnotation).Select(static c => c.Predicate).Distinct()
            .SelectMany(model.Annotations.All).Select(static a => a.Subject)
            .ToHashSet(StringComparer.Ordinal);
        var direct = model.Dependencies.Direct;
        return [.. model.Program.Clauses.Where(static c => !c.IsAnnotation).GroupBy(static c => c.Predicate)
            .Where(g => g.All(static c => c.Body is null && !c.IsDistinct) && !annotated.Contains(g.Key)
                && !(direct.TryGetValue(g.Key, out var mentions) && mentions.Any(direct.ContainsKey))
                && g.All(static c => c.Head.Items.All(static a => a.Aggregate is null) && !CoreNodes.Descendants(c).OfType<VariableTerm>().Any()))
            .Select(static g => g.Key)];
    }

    private static List<string> Signatures(ProgramTypes types) =>
        [.. types.Signatures.Values.Select(static s => s.Render()).Order(StringComparer.Ordinal)];

    // Every typing of a clause that is not a fact, as its predicate, phase, level and reader and its typed JSON.
    private static List<string> Typings(ProgramTypes types, ImmutableHashSet<string> facts) =>
        [.. types.Typings.Where(t => !facts.Contains(t.Clause.Predicate))
            .Select(static t => $"{t.Clause.Predicate} {t.Phase} {t.Level} {t.Reader}: {TypedRuleJson.Write(t)}")
            .Order(StringComparer.Ordinal)];
}
