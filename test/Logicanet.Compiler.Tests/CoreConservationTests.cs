using Logicanet.Compiler.Core;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Tests;

/// <summary>
/// Conservation: the core program holds everything the syntax tree holds. For every program of both corpora,
/// raising its lowering gives the parser's tree again, compared as the reference's JSON, byte for byte.
/// </summary>
public sealed class CoreConservationTests
{
    public static TheoryData<string> Programs() => Corpus.Names();

    [Theory]
    [MemberData(nameof(Programs))]
    public void LoweringThenRaisingGivesTheParsersTree(string name)
    {
        ParsedFile parsed = Corpus.Parse(name);
        CoreProgram core = CoreLowering.Lower(parsed.Rules);

        Assert.Equal(AstJsonWriter.Write(parsed.Rules), AstJsonWriter.Write(CoreRaising.Raise(core)));
    }

    [Theory]
    [MemberData(nameof(Programs))]
    public void EveryNegationIsRecovered(string name)
    {
        // The parser writes ~P as IsNull over a combine without source text, and no other combine lacks it: after
        // lowering, no aggregate may be left without text, and no user-visible IsNull may wrap one.
        CoreProgram core = CoreLowering.Lower(Corpus.Parse(name).Rules);
        foreach (Clause clause in core.Clauses)
        {
            foreach (object node in CoreNodes.Descendants(clause))
            {
                Assert.False(node is AggregateTerm { Heritage: null }, $"{name}: a negation was not recovered in {clause.FullText}");
            }
        }
    }

    [Fact]
    public void TheCorporaAreThere() => Assert.True(Corpus.Count > 340, Corpus.Instructions);

    [Fact]
    public void TheCorporaExerciseEveryKindOfGoalAndTerm()
    {
        var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (string name in Corpus.Names())
        {
            foreach (Clause clause in CoreLowering.Lower(Corpus.Parse(name).Rules).Clauses)
            {
                foreach (object node in CoreNodes.Descendants(clause))
                {
                    string kind = node.GetType().Name;
                    counts[kind] = counts.GetValueOrDefault(kind) + 1;
                }
            }
        }

        TestContext.Current.TestOutputHelper?.WriteLine(string.Join(", ", counts.Select(static c => $"{c.Key} {c.Value}")));
        foreach (string kind in (ReadOnlySpan<string>)[
            nameof(AtomGoal), nameof(ConstraintGoal), nameof(NotGoal), nameof(UnifyGoal), nameof(InGoal), nameof(OrGoal),
            nameof(VariableTerm), nameof(NumberTerm), nameof(StringTerm), nameof(BoolTerm), nameof(NullTerm), nameof(ListTerm),
            nameof(PredicateTerm), nameof(CallTerm), nameof(RecordTerm), nameof(SubscriptTerm), nameof(IfTerm),
            nameof(AggregateTerm), nameof(NotTerm)])
        {
            Assert.True(counts.GetValueOrDefault(kind) > 0, $"no {kind} in the corpora");
        }
    }
}
