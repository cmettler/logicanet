using Logicanet.Compiler.Core;
using Logicanet.Compiler.Model;
using Logicanet.Compiler.Queries;
using Logicanet.Compiler.Types;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Tests;

/// <summary>Rung 5 on small programs: injection, elimination, subqueries, recursion per phase, the second type pass, and
/// the defects of report 09 that are fixed.</summary>
public sealed class QueriesTests
{
    [Fact]
    public void AFunctionIsInjectedIntoItsCaller()
    {
        ConjunctiveQuery query = Query("T(1);\nT(2);\nF(x) = x + 1;\nP(y) :- T(x), y == F(x);", "P");
        Assert.Equal(["T"], query.Tables.Select(static t => t.Relation.Key));
        var plus = Assert.IsType<QueryCall>(query.Select[0].Term);
        Assert.Equal("+", plus.Function);
        Assert.Equal(new QueryColumn(0, 0, FieldKey.Of(0)), plus.Arguments[0].Value with { Type = null });
        Assert.Equal("Num", query.Select[0].Term.Type?.Render());
    }

    [Theory]
    [InlineData("F(x) = x + 1;", "F", "Found no way to assign variables: x.")]
    [InlineData("T(1, \"a\");\nFree(x, y) :- T(x, s), y == q + 1;", "Free", "Found no way to assign variables: q, y.")]
    [InlineData("T(1, \"a\");\nG(x, y) = x + y;\nP4(y) :- T(x, s), y == G(x);", "P4", "Found no way to assign variables: y.")]
    [InlineData("T(1);\nS(1);\nU(1);\nP(x) :- T(x), ~(S(x) | U(x));", "P", "Disjunction is disallowed inside of aggregation and negation, please refactor.")]
    public void Errors(string program, string predicate, string message)
    {
        RuleQuery query = Rule(program, predicate);
        Assert.Equal(message, query.Error?.Message);
    }

    // Defect C1 of report 09: the reference counts no destructuring as progress, so Bad fails and Good compiles.
    [Fact]
    public void ADestructuredRecordCountsAsProgress()
    {
        const string Program = "T(1, \"a\");\nF(v) = {a: v};\nBad(y) :- y == x + 1, T(q, s), {a: x} == F(q);\nGood(y) :- T(q, s), {a: x} == F(q), y == x + 1;";
        RuleQuery bad = Rule(Program, "Bad");
        RuleQuery good = Rule(Program, "Good");
        Assert.Null(bad.Error);
        Assert.Null(good.Error);
        Assert.Equal(Text(good.Query!.Select[0].Term), Text(bad.Query!.Select[0].Term));
    }

    // Defect C7 of report 09: a parenthesised conjunction inside a negation is an assertion in the reference.
    [Fact]
    public void AConjunctionInsideANegationIsFlattened()
    {
        RuleQuery query = Rule("T(1);\nT(2);\nS(1);\nS(2);\nP(x) :- T(x), ~(S(x), (T(x), S(x)));", "P");
        Assert.Null(query.Error);
        var negation = Assert.IsType<QuerySubquery>(Assert.IsType<QueryCall>(query.Query!.Constraints[0]).Arguments[0].Value);
        Assert.Equal(["S", "T", "S"], negation.Query!.Query!.Tables.Select(static t => t.Relation.Key));
    }

    [Fact]
    public void AnAggregationBoundToAVariableIsASubqueryAtEachUse()
    {
        ConjunctiveQuery query = Query("T(1, \"a\");\nDup(n, m) :- n == Sum{y :- T(y, s)}, n > 0, m == n + 1;", "Dup");
        static int Subqueries(QueryTerm term) =>
            term switch
            {
                QuerySubquery => 1,
                QueryCall call => call.Arguments.Sum(static a => Subqueries(a.Value)),
                _ => 0,
            };

        Assert.Equal(3, query.Select.Sum(static c => Subqueries(c.Term)) + query.Constraints.Sum(Subqueries));
    }

    // Report 09 §11.2: round order A, C, B; C's step reads A's state, C's final injects A's final, which reads B's state.
    [Fact]
    public void ADiamondsFinalInjectsTheFinalsOfEarlierMembers()
    {
        const string Program = "A(x) :- B(x);\nB(x) :- C(x);\nC(x) :- A(x), x < 5;\nC(1);\nTest(x) :- B(x);";
        (ProgramModel model, ConjunctiveQueries queries) = Queries(Program);
        Clause c = model.Predicates["C"].Clauses[0];
        Assert.Equal(["State(A)"], Tables(queries, c, TypingPhase.Step));
        Assert.Equal(["State(B)"], Tables(queries, c, TypingPhase.Final));
        Assert.Equal(["C"], Tables(queries, model.Predicates["Test"].Clauses[0], TypingPhase.Rule));
    }

    [Fact]
    public void LevelZeroOfFlatRecursionReadsNil()
    {
        const string Program = "@Recursive(N, 5, mode: \"iterative\");\nN() = 0;\nN() = N() + 1 :- N() < 3;";
        (ProgramModel model, ConjunctiveQueries queries) = Queries(Program);
        Clause step = model.Predicates["N"].Clauses[1];
        Assert.True(queries.Rule(new QueryContext(step, TypingPhase.Level, 0, null)).IsNil);
        Assert.Equal(["Level(N,0)", "Level(N,0)"], Tables(queries, step, TypingPhase.Level, 1));
    }

    // Report 08 §10.2: injection specialises, and the second pass gives the list its element type.
    [Fact]
    public void TheSecondPassTypesWhatInjectionSpecialised()
    {
        ConjunctiveQuery query = Query("Wrap(x) = [x];\nT(Wrap(1));", "T");
        Assert.Equal("[Num]", query.Select[0].Term.Type?.Render());
        Assert.IsType<QueryList>(query.Select[0].Term);
    }

    private static string Text(QueryTerm term) =>
        term switch
        {
            QueryColumn c => $"col({c.Up},{c.Table},{c.Field})",
            QueryLiteral l => l.Text,
            QueryCall c => $"{c.Function}({string.Join(", ", c.Arguments.Select(static a => Text(a.Value)))})",
            QueryField f => $"{Text(f.Record)}.{f.Field}",
            _ => term.GetType().Name,
        };

    private static IEnumerable<string> Tables(ConjunctiveQueries queries, Clause clause, TypingPhase phase, int level = 0) =>
        queries.Rule(new QueryContext(clause, phase, level, null)).Query!.Tables.Select(static t => t.Relation.Key);

    private static (ProgramModel Model, ConjunctiveQueries Queries) Queries(string program)
    {
        ProgramModel model = ProgramModel.Build(CoreLowering.Lower(LogicaParser.ParseFile(program).Rules));
        return (model, new ConjunctiveQueries(model, ProgramTypes.Infer(model)));
    }

    private static RuleQuery Rule(string program, string predicate)
    {
        (ProgramModel model, ConjunctiveQueries queries) = Queries(program);
        return queries.Rule(new QueryContext(model.Predicates[predicate].Clauses[^1], TypingPhase.Rule, 0, null));
    }

    private static ConjunctiveQuery Query(string program, string predicate)
    {
        RuleQuery rule = Rule(program, predicate);
        Assert.True(rule.Error is null, rule.Error?.Message);
        return rule.Query!;
    }
}
