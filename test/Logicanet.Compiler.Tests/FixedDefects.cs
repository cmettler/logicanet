using System.Collections.Immutable;
using Logicanet.Compiler.Core;
using Logicanet.Compiler.Model;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Tests;

/// <summary>Where a fixed defect of the reference makes the correspondence tests expect a difference.</summary>
internal static class FixedDefects
{
    /// <summary>C3 (report 09), fixed by F3 of the review (docs/deferred.md): <c>..r</c> after other fields is the row
    /// without them, where the reference types it as the whole row and prints BigQuery's <c>SELECT AS STRUCT …
    /// EXCEPT</c>. The predicates with such a read, and those that depend on one, whose types, queries and plans
    /// therefore differ from the reference's.</summary>
    public static ImmutableHashSet<string> RestAfterFields(ProgramModel model)
    {
        var readers = model.Predicates.Values
            .Where(static p => p.Clauses.Any(static c => c.Body is { } body && Reads(body)))
            .Select(static p => p.Name)
            .ToHashSet(StringComparer.Ordinal);
        if (readers.Count == 0)
        {
            return [];
        }

        return model.Predicates.Keys
            .Where(p => readers.Contains(p) || model.Dependencies.Closure(p).Overlaps(readers))
            .ToImmutableHashSet(StringComparer.Ordinal);
    }

    /// <summary>F6 of the review (docs/deferred.md): the partition and order lists of an analytic function
    /// (<c>CumulativeSum</c>, <c>WindowMax</c>, ...) list columns, where the reference unifies their elements, so a
    /// string and a number in one list is a type error there ("is implied to be Str and simultaneously Num"). True for
    /// a corpus program that calls one.</summary>
    public static bool CallsAnalytic(string name)
    {
        string text = File.ReadAllText(Corpus.Location(name).Path);
        return new[] { "CumulativeSum", "CumulativeMax", "CumulativeMin", "WindowSum", "WindowMax", "WindowMin" }
            .Any(f => text.Contains(f + "(", StringComparison.Ordinal));
    }

    private static bool Reads(Body body) => body.Goals.Any(Reads);

    private static bool Reads(Goal goal) =>
        goal switch
        {
            AtomGoal atom => atom.Arguments.Items.Any(static a => a.Key == FieldKey.Rest && !a.Except.IsDefaultOrEmpty),
            NotGoal not => Reads(not.Body),
            AndGoal and => Reads(and.Body),
            OrGoal or => or.Disjuncts.Any(Reads),
            _ => false,
        };
}
