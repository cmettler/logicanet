using System.Collections.Immutable;
using Logicanet.Compiler.Model;
using Logicanet.Compiler.Queries;

namespace Logicanet.Compiler.Algebra;

/// <summary>What a fixpoint computes: the reference's bounded iteration (the default), or the least fixpoint (the
/// opt-in of 2026-12-13, report 10 §6.6; not built yet).</summary>
public enum FixpointSemantics
{
    /// <summary>The reference's loop: the bound, the stop and its overshoot, the order of a round.</summary>
    Reference,

    /// <summary>Until nothing changes, with set semantics.</summary>
    LeastFixpoint,
}

/// <summary>What a step of a loop computes.</summary>
public enum StepKind
{
    /// <summary>A diamond member's step: its rules over the states as they are at that moment.</summary>
    Step,

    /// <summary>A level of flat recursion: its rules over the level below.</summary>
    Level,

    /// <summary>A copy of a member's state, for fixpoint detection.</summary>
    Snapshot,

    /// <summary>A row when every member equals its snapshot: the stop relation of fixpoint detection.</summary>
    Compare,
}

/// <summary>When a loop stops before its bound.</summary>
public abstract record StopCondition;

/// <summary>Only at the bound.</summary>
public sealed record NoStop : StopCondition
{
    /// <summary>The one instance.</summary>
    public static NoStop Instance { get; } = new NoStop();

    private NoStop()
    {
    }
}

/// <summary><c>stop: Member</c>: when the steps that write the member leave it not empty.</summary>
public sealed record StopWhenNotEmpty(string Member) : StopCondition;

/// <summary>Fixpoint detection: when no member changed in a round (every member compared, empty equal to empty:
/// report 10, R3 and R4 fixed, decision of 2026-12-14).</summary>
public sealed record StopWhenConverged(ImmutableArray<string> Members) : StopCondition;

/// <summary>A step of a loop: it evaluates a body and replaces a table with the result.</summary>
public sealed class LoopStep
{
    internal LoopStep(StepKind kind, string member, int level, RelationRef relation, RelationRef writes, bool writesStop)
    {
        Kind = kind;
        Member = member;
        Level = level;
        Relation = relation;
        Writes = writes;
        WritesStop = writesStop;
    }

    /// <summary>What the step computes.</summary>
    public StepKind Kind { get; }

    /// <summary>The member.</summary>
    public string Member { get; }

    /// <summary>The level of a <see cref="StepKind.Level"/> step.</summary>
    public int Level { get; }

    /// <summary>The relation the step computes: <c>State(m)</c>, <c>Level(m, i)</c>, <c>Before(m)</c>,
    /// <c>Converged(main)</c>.</summary>
    public RelationRef Relation { get; }

    /// <summary>The table it replaces: in flat recursion level <c>g − 2</c> writes the table of level <c>g − 4</c>, so a
    /// round takes turns between two tables per member.</summary>
    public RelationRef Writes { get; }

    /// <summary>True when what it writes is the stop relation.</summary>
    public bool WritesStop { get; }

    /// <summary>The step as a plan names it: <c>Step(m)</c>, <c>Level(m,i)</c>, <c>Before(m)</c>,
    /// <c>Converged(m)</c>.</summary>
    public string Key => Kind == StepKind.Step ? $"Step({Member})" : Relation.Key;

    /// <inheritdoc/>
    public override string ToString() => Key;
}

/// <summary>
/// A recursive component as one node (report 10 §6.5): the reference's unfolding, <c>@Iteration</c> and Concertina's
/// loop. The <see cref="Prelude"/> runs once in order; then the steps of <see cref="Round"/> run in a queue: after its
/// n-th run a step leaves if n ≥ <see cref="Repetitions"/>, or if n is a multiple of <see cref="StopCadence"/> and the
/// stop is latched or the stop relation, as its last writer left it, is not empty (which latches it); else it runs
/// again after the steps still in the queue. Then each member's final is its rules over the tables as they are.
/// </summary>
public sealed class Fixpoint
{
    internal Fixpoint(
        RecursiveComponent component,
        ImmutableArray<string> members,
        ImmutableArray<LoopStep> prelude,
        ImmutableArray<LoopStep> round,
        long repetitions,
        StopCondition stop,
        int stopCadence)
    {
        Component = component;
        Members = members;
        Prelude = prelude;
        Round = round;
        Repetitions = repetitions;
        Stop = stop;
        StopCadence = stopCadence;
    }

    /// <summary>Rung 3's decisions.</summary>
    public RecursiveComponent Component { get; }

    /// <summary>The predicate the loop is named after.</summary>
    public string Main => Component.Main;

    /// <summary>The visible members: the order of a round for a diamond, sorted otherwise.</summary>
    public ImmutableArray<string> Members { get; }

    /// <summary>Steps run once before the loop: the levels of flat recursion below the two that take turns; every level
    /// of an unrolled component.</summary>
    public ImmutableArray<LoopStep> Prelude { get; }

    /// <summary>One round, in order; empty for an unrolled component.</summary>
    public ImmutableArray<LoopStep> Round { get; }

    /// <summary>A step leaves the loop after this many runs.</summary>
    public long Repetitions { get; }

    /// <summary>When the loop stops before its bound.</summary>
    public StopCondition Stop { get; }

    /// <summary>The stop is looked at after every so many runs of a step.</summary>
    public int StopCadence { get; }

    /// <summary>The semantics.</summary>
    public FixpointSemantics Semantics => FixpointSemantics.Reference;

    /// <summary>The steps, prelude first.</summary>
    public IEnumerable<LoopStep> Steps => Prelude.Concat(Round);

    /// <summary>
    /// Runs the loop as the reference's runtime runs it (report 10 §4.3; Concertina's
    /// <c>UpdateStateForIterativeAction</c>): the prelude once in order, then the round's steps from a queue. After its
    /// n-th run a step leaves if n ≥ <see cref="Repetitions"/> (at least one run), or if n is a multiple of
    /// <see cref="StopCadence"/> and the stop is latched or the stop relation, as its last writer left it, has a row
    /// (which latches it); else it runs again after the steps still in the queue. This one rule gives the overshoot of
    /// the steps before the stop's writer, the extra round of fixpoint detection and the overshoot of a cadence.
    /// </summary>
    /// <param name="execute">Evaluates a step, replacing its table, and tells whether the table has a row (looked at for
    /// the steps that write the stop relation).</param>
    /// <returns>How often each step of the round ran.</returns>
    public IReadOnlyDictionary<LoopStep, long> Run(Func<LoopStep, bool> execute)
    {
        ArgumentNullException.ThrowIfNull(execute);
        foreach (LoopStep step in Prelude)
        {
            execute(step);
        }

        var counts = Round.ToDictionary(static s => s, static _ => 0L);
        var queue = new Queue<LoopStep>(Round);
        bool latched = false;
        bool stopHasRows = false;
        while (queue.TryDequeue(out LoopStep? step))
        {
            bool rows = execute(step);
            long count = ++counts[step];
            if (step.WritesStop)
            {
                stopHasRows = rows;
            }

            if (count >= Math.Max(Repetitions, 1))
            {
                continue;
            }

            if (Stop is not NoStop && count % StopCadence == 0 && (latched || stopHasRows))
            {
                latched = true;
                continue;
            }

            queue.Enqueue(step);
        }

        return counts;
    }

    /// <summary>The loop as a plan names it: after the main predicate for a diamond, after the least member for flat
    /// recursion (the reference's <c>@Iteration</c> names).</summary>
    public string Key => Component.Style == RecursionStyle.Diamond
        ? $"Loop({Main})"
        : $"Loop({Component.Members.Min(StringComparer.Ordinal)})";

    /// <inheritdoc/>
    public override string ToString() => Key;
}
