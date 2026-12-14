// Copyright 2020 Google LLC
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//      http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.
//
// Ported to C# for Logicanet from compiler/universe.py (LogicaProgram.InscribeOrbits, UnfoldRecursion),
// compiler/functors.py (Functors.RecursiveAnalysis, IsCutOfCover, UnfoldRecursions and the unfolding methods) and
// compiler/dialect_libraries/recursion_library.py (DiamondOrder); changed from the original: the decisions are
// recorded, no unfolding text is generated.

using System.Collections.Immutable;
using System.Globalization;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Model;

/// <summary>The <c>mode</c> of <c>@Recursive</c>.</summary>
public enum RecursionMode
{
    /// <summary>No <c>mode</c> given: the engine's default (diamond on DuckDB).</summary>
    Default,

    /// <summary><c>mode: null</c>: no default; unrolled, or iterated when deep.</summary>
    None,

    /// <summary><c>mode: "diamond"</c>.</summary>
    Diamond,

    /// <summary><c>mode: "iterative"</c>.</summary>
    Iterative,

    /// <summary><c>mode: "neural"</c> (neural Logica; out of scope, recorded only).</summary>
    Neural,

    /// <summary><c>mode: "socratic"</c> (Socrates' engine; out of scope, recorded only).</summary>
    Socratic,

    /// <summary><c>mode: "fixpoint"</c>: Logicanet's opt-in least fixpoint (decision of 2026-12-14, F1).</summary>
    Fixpoint,
}

/// <summary>How the reference evaluates a recursive component (report 02 §3).</summary>
public enum RecursionStyle
{
    /// <summary>Iterated in place by the runtime, one table per member, members in <see cref="RecursiveComponent.Order"/>
    /// (Gauss–Seidel), then one final pass. DuckDB's default.</summary>
    Diamond,

    /// <summary>Iterated by the runtime over two tables per member that take turns, after
    /// <see cref="RecursiveComponent.Ignition"/> grounded levels (Jacobi).</summary>
    Iterative,

    /// <summary>Unrolled in one statement: <see cref="RecursiveComponent.Depth"/> + 1 applications of the
    /// representative's rules, which every cycle passes through.</summary>
    Vertical,

    /// <summary>Unrolled in one statement: <see cref="RecursiveComponent.Depth"/> + 1 levels, every member advancing
    /// one step per level (Jacobi).</summary>
    Horizontal,

    /// <summary>The least fixpoint, Logicanet's opt-in (<c>mode: "fixpoint"</c>, decision of 2026-12-14): every member a
    /// set, until nothing changes, no bound and no final pass; DuckDB's native recursion. Typed as a diamond that
    /// converges.</summary>
    Fixpoint,
}

/// <summary><c>@Recursive(P, depth, mode:, iterative:, stop:, satellites:, ignition:, stop_cadence:)</c>, typed.</summary>
/// <param name="Predicate">The annotated predicate.</param>
/// <param name="Depth">The depth (<c>-1</c> or <c>∞</c>: unbounded; <c>0</c>: do not unfold), or null for the default.</param>
/// <param name="Mode">The mode.</param>
/// <param name="Iterative">The legacy <c>iterative:</c> switch, or null.</param>
/// <param name="Stop">The stop predicate: the iteration ends when it is not empty.</param>
/// <param name="Satellites">Predicates pulled into the recursion (<c>satellites:</c>), or null when not given.</param>
/// <param name="Ignition">The number of grounded levels before an iterative loop, or null for the default.</param>
/// <param name="StopCadence">Check the stop predicate every so many rounds, or null.</param>
/// <param name="Text">The annotation's text.</param>
public sealed record RecursionSpec(
    string Predicate,
    long? Depth,
    RecursionMode Mode,
    bool? Iterative,
    string? Stop,
    ImmutableArray<string>? Satellites,
    long? Ignition,
    long? StopCadence,
    SourceSpan Text);

/// <summary>
/// A recursive component (the reference's "cover"): mutually recursive predicates and how the reference evaluates
/// them, decided as <c>Functors.RecursiveAnalysis</c> and <c>UnfoldRecursions</c> decide it.
/// </summary>
/// <param name="Members">The predicates of the component, sorted; <c>_MultBodyAggAux</c> helpers included.</param>
/// <param name="Representative">The predicate whose <c>@Recursive</c> governs the component: the least annotated
/// member, or the least member.</param>
/// <param name="Style">How the component is evaluated.</param>
/// <param name="Depth">The number of rounds: <see cref="Unbounded"/> for <c>-1</c>, <c>0</c> when the component is not
/// unfolded at all.</param>
/// <param name="Main">The predicate the diamond iteration is named after and whose fixpoint it detects: the
/// representative, or the least visible member when the representative is a helper.</param>
/// <param name="Order">The visible members (helpers left out): for a diamond the order of one round, else sorted.</param>
/// <param name="Reads">For each visible member, the visible members one application of its rules reads (through a
/// helper too).</param>
/// <param name="Stop">The stop predicate, or null.</param>
/// <param name="StopCadence">How often the stop predicate is checked, or null for every round.</param>
/// <param name="Fixpoint">True when a diamond without a stop and without a bound stops when the main predicate no
/// longer changes.</param>
/// <param name="Ignition">For <see cref="RecursionStyle.Iterative"/>: the number of grounded levels before the
/// loop.</param>
/// <param name="Repetitions">The rounds the runtime loops: the depth for a diamond; for an iterative component
/// <c>(depth + 1 - ignition) // 2 + 1</c>, each round two applications.</param>
/// <param name="Neural">A member has <c>mode: "neural"</c>.</param>
/// <param name="Socratic">A member has <c>mode: "socratic"</c>.</param>
public sealed record RecursiveComponent(
    ImmutableArray<string> Members,
    string Representative,
    RecursionStyle Style,
    long Depth,
    string Main,
    ImmutableArray<string> Order,
    ImmutableDictionary<string, ImmutableArray<string>> Reads,
    string? Stop,
    long? StopCadence,
    bool Fixpoint,
    long? Ignition,
    long? Repetitions,
    bool Neural,
    bool Socratic)
{
    /// <summary>The depth that stands for "unbounded" (<c>-1</c>, <c>∞</c>).</summary>
    public const long Unbounded = 1_000_000_000;

    /// <summary>False for depth 0: the reference leaves the recursion as it is (used for Clingo).</summary>
    public bool IsUnfolded => Depth != 0;
}

/// <summary>The reference's recursion analysis.</summary>
internal static class RecursionAnalysis
{
    private const string Helper = "_MultBodyAggAux";

    /// <summary>The typed <c>@Recursive</c> annotations, in program order. Modes are checked first, for all of them,
    /// as the reference does.</summary>
    public static ImmutableArray<RecursionSpec> Specs(Annotations annotations)
    {
        IReadOnlyCollection<Annotation> all = annotations.All("@Recursive");
        foreach (Annotation annotation in all)
        {
            _ = Mode(annotation);
        }

        return [.. all.Select(Spec)];
    }

    /// <summary>
    /// What <c>InscribeOrbits</c> adds to the dependency graph: an annotated predicate mentions its satellites and its
    /// stop predicate; a satellite mentions its master.
    /// </summary>
    public static Dictionary<string, ImmutableArray<string>> Orbits(IReadOnlyList<RecursionSpec> specs)
    {
        var master = new Dictionary<string, string>(StringComparer.Ordinal);
        var satellitesOf = new Dictionary<string, ImmutableArray<string>?>(StringComparer.Ordinal);
        foreach (RecursionSpec spec in specs)
        {
            ImmutableArray<string>? satellites = spec.Satellites;
            foreach (string satellite in satellites ?? [])
            {
                master[satellite] = spec.Predicate;
            }

            if (spec.Stop is { } stop && !(satellites ?? []).Contains(stop))
            {
                satellites = [.. satellites ?? [], stop];
            }

            satellitesOf[spec.Predicate] = satellites;
        }

        var orbits = new Dictionary<string, ImmutableArray<string>>(StringComparer.Ordinal);
        foreach (var (predicate, satellites) in satellitesOf)
        {
            if (satellites is null)
            {
                // The reference skips this predicate entirely, its own master included.
                continue;
            }

            orbits[predicate] = master.TryGetValue(predicate, out string? owner) ? [owner] : satellites.Value;
        }

        foreach (var (satellite, owner) in master)
        {
            if (!satellitesOf.ContainsKey(satellite))
            {
                orbits[satellite] = [owner];
            }
        }

        return orbits;
    }

    /// <summary>The recursive components and the reference's decisions about them, in the reference's order (by
    /// least member that is not a helper).</summary>
    public static ImmutableArray<RecursiveComponent> Analyse(
        DependencyGraph graph, IReadOnlyList<RecursionSpec> specs, string engine)
    {
        var specOf = new Dictionary<string, RecursionSpec>(StringComparer.Ordinal);
        foreach (RecursionSpec spec in specs)
        {
            specOf[spec.Predicate] = spec;
        }

        RecursionMode defaultMode = engine == "duckdb" ? RecursionMode.Diamond : RecursionMode.None;
        long defaultDepth = engine == "duckdb" ? 32 : 8;

        // A cover is a strongly connected component with a cycle, seeded by a member that is not a helper.
        var covers = new List<(string Seed, ImmutableArray<string> Members)>();
        foreach (ImmutableArray<string> component in graph.Components)
        {
            if (component.Length == 1 && !graph.Direct[component[0]].Contains(component[0]))
            {
                continue;
            }

            string? seed = component.Where(static m => !m.Contains(Helper, StringComparison.Ordinal)).Min(StringComparer.Ordinal);
            if (seed is not null)
            {
                covers.Add((seed, [.. component.Order(StringComparer.Ordinal)]));
            }
        }

        covers.Sort(static (a, b) => string.CompareOrdinal(a.Seed, b.Seed));
        var result = ImmutableArray.CreateBuilder<RecursiveComponent>(covers.Count);
        foreach (var (_, members) in covers)
        {
            result.Add(Decide(graph, members, specOf, defaultMode, defaultDepth));
        }

        return result.MoveToImmutable();
    }

    /// <summary>
    /// The recursive components of the expanded program: each is a component of the program as written, or a copy a
    /// functor made of one, which keeps its origin's decisions with its members renamed. The reference has unfolded
    /// recursion before it expands functors, so its copies copy the unfolded machinery: the same decisions.
    /// </summary>
    /// <exception cref="LogicaCompileException">A component is neither: only the expansion made it recursive.</exception>
    public static ImmutableArray<RecursiveComponent> Carry(
        DependencyGraph expanded, ImmutableArray<RecursiveComponent> written, Func<string, string> origin)
    {
        var byMembers = written.ToDictionary(static c => string.Join("\n", c.Members), StringComparer.Ordinal);
        var result = new List<(string Seed, RecursiveComponent Component)>();
        foreach (ImmutableArray<string> component in expanded.Components)
        {
            if (component.Length == 1 && !expanded.Direct[component[0]].Contains(component[0]))
            {
                continue;
            }

            string? seed = component.Where(static m => !m.Contains(Helper, StringComparison.Ordinal)).Min(StringComparer.Ordinal);
            if (seed is null)
            {
                continue;
            }

            var copyOf = component.ToDictionary(m => m, origin, StringComparer.Ordinal);
            string key = string.Join("\n", copyOf.Values.Order(StringComparer.Ordinal));
            if (copyOf.Values.Distinct(StringComparer.Ordinal).Count() != component.Length
                || !byMembers.TryGetValue(key, out RecursiveComponent? original))
            {
                string members = string.Join(", ", component.Order(StringComparer.Ordinal));
                throw new LogicaCompileException(
                    $"Predicates {members} are recursive only after functor expansion; Logicanet does not support that.",
                    new SourceSpan(members));
            }

            var rename = copyOf.ToDictionary(static c => c.Value, static c => c.Key, StringComparer.Ordinal);
            result.Add((seed, rename.All(static r => r.Key == r.Value) ? original : Renamed(original, rename)));
        }

        result.Sort(static (a, b) => string.CompareOrdinal(a.Seed, b.Seed));
        return [.. result.Select(static r => r.Component)];
    }

    private static RecursiveComponent Renamed(RecursiveComponent component, Dictionary<string, string> rename)
    {
        string Name(string name) => rename.GetValueOrDefault(name, name);
        return component with
        {
            Members = [.. component.Members.Select(Name).Order(StringComparer.Ordinal)],
            Representative = Name(component.Representative),
            Main = Name(component.Main),
            Order = [.. component.Order.Select(Name)],
            Reads = component.Reads.ToImmutableDictionary(
                r => Name(r.Key), r => r.Value.Select(Name).Order(StringComparer.Ordinal).ToImmutableArray(), StringComparer.Ordinal),
            Stop = component.Stop is null ? null : Name(component.Stop),
        };
    }

    private static RecursiveComponent Decide(
        DependencyGraph graph,
        ImmutableArray<string> members,
        Dictionary<string, RecursionSpec> specOf,
        RecursionMode defaultMode,
        long defaultDepth)
    {
        string representative = members.Where(specOf.ContainsKey).FirstOrDefault() ?? members[0];
        RecursionSpec? spec = specOf.GetValueOrDefault(representative);
        RecursionMode mode = spec?.Mode ?? RecursionMode.Default;
        long depth = spec?.Depth ?? (mode is RecursionMode.Neural or RecursionMode.Socratic ? -1 : defaultDepth);
        if (depth == -1)
        {
            depth = RecursiveComponent.Unbounded;
        }

        RecursionMode effective = mode == RecursionMode.Default ? defaultMode : mode;
        RecursionStyle style;
        if (effective == RecursionMode.Fixpoint)
        {
            style = RecursionStyle.Fixpoint;
            depth = RecursiveComponent.Unbounded;
            if (spec?.Stop is { } signal)
            {
                // Rung 6 D9: a stop speaks of rounds, which the least fixpoint does not have.
                throw new LogicaCompileException(
                    $"Recursive predicate {representative} is in mode \"fixpoint\", which has no rounds to stop: remove stop: {signal}.",
                    spec.Text);
            }
        }
        else if (effective is RecursionMode.Diamond or RecursionMode.Neural or RecursionMode.Socratic)
        {
            style = RecursionStyle.Diamond;
        }
        else if (mode == RecursionMode.Iterative
            || (spec?.Iterative ?? defaultMode == RecursionMode.Iterative)
            || ((spec?.Iterative ?? true) && depth > 20))
        {
            style = RecursionStyle.Iterative;
        }
        else
        {
            style = IsCutOfCover(graph, representative, members) ? RecursionStyle.Vertical : RecursionStyle.Horizontal;
        }

        var visible = members.Where(static m => !m.Contains(Helper, StringComparison.Ordinal)).ToImmutableArray();
        ImmutableDictionary<string, ImmutableArray<string>> reads = Reads(graph, members, visible);
        string main = visible.Contains(representative) ? representative : visible[0];
        string? stop = spec?.Stop;
        bool neural = members.Any(m => specOf.GetValueOrDefault(m)?.Mode == RecursionMode.Neural);
        bool socratic = members.Any(m => specOf.GetValueOrDefault(m)?.Mode == RecursionMode.Socratic);
        long ignition = members.Length + 3;
        if (FloorMod(ignition, 2) == FloorMod(depth, 2))
        {
            ignition++;
        }

        ignition = spec?.Ignition ?? ignition;
        if (depth != 0 && stop is not null && !members.Contains(stop))
        {
            throw new LogicaCompileException(
                style == RecursionStyle.Diamond
                    ? $"Recursive predicate {representative} uses stop signal {stop} that does not belong to its recursive component."
                    : $"Recursive predicate {representative} uses stop signal {stop} that does not exist or is outside of the "
                      + $"recurvisve component. This means that {stop} does not depend on {representative} which means it "
                      + "would not change over iteration. There is a bug in rules, or you need to specify satellites of "
                      + $"{representative} which should run in the iteration as well and which {stop} monitors.",
                spec?.Text ?? new SourceSpan(representative));
        }

        return style switch
        {
            RecursionStyle.Diamond => new RecursiveComponent(
                members, representative, style, depth, main, DiamondOrder(visible, reads, main, stop), reads, stop,
                spec?.StopCadence, Fixpoint: !neural && !socratic && stop is null && depth == RecursiveComponent.Unbounded,
                Ignition: null, Repetitions: depth, neural, socratic),
            RecursionStyle.Fixpoint => new RecursiveComponent(
                members, representative, style, depth, main, DiamondOrder(visible, reads, main, null), reads, null,
                StopCadence: null, Fixpoint: false, Ignition: null, Repetitions: null, neural, socratic),
            RecursionStyle.Iterative => new RecursiveComponent(
                members, representative, style, depth, representative, visible, reads, stop, StopCadence: null,
                Fixpoint: false, ignition, Repetitions: FloorDiv(depth + 1 - ignition, 2) + 1, neural, socratic),
            _ => new RecursiveComponent(
                members, representative, style, depth, representative, visible, reads, stop, StopCadence: null,
                Fixpoint: false, Ignition: null, Repetitions: null, neural, socratic),
        };
    }

    // Each visible member's in-component reads; a read of a helper counts as the helper's own reads (one level).
    private static ImmutableDictionary<string, ImmutableArray<string>> Reads(
        DependencyGraph graph, ImmutableArray<string> members, ImmutableArray<string> visible)
    {
        var reads = ImmutableDictionary.CreateBuilder<string, ImmutableArray<string>>(StringComparer.Ordinal);
        foreach (string member in visible)
        {
            var names = new SortedSet<string>(StringComparer.Ordinal);
            foreach (string read in graph.Direct[member])
            {
                if (!members.Contains(read))
                {
                    continue;
                }

                if (!read.Contains(Helper, StringComparison.Ordinal))
                {
                    names.Add(read);
                    continue;
                }

                foreach (string inner in graph.Direct[read])
                {
                    if (visible.Contains(inner))
                    {
                        names.Add(inner);
                    }
                }
            }

            reads[member] = [.. names];
        }

        return reads.ToImmutable();
    }

    // The reference's IsCutOfCover: true when every cycle of the component passes through the predicate, i.e. no
    // cycle is reachable from it once it is taken out.
    private static bool IsCutOfCover(DependencyGraph graph, string predicate, ImmutableArray<string> members)
    {
        var state = new Dictionary<string, bool>(StringComparer.Ordinal); // false: on the path, true: done
        var work = new Stack<(string Node, IEnumerator<string> Next)>();
        foreach (string start in Successors(predicate))
        {
            if (state.ContainsKey(start))
            {
                continue;
            }

            state[start] = false;
            work.Push((start, Successors(start).GetEnumerator()));
            while (work.Count > 0)
            {
                var (node, next) = work.Peek();
                if (!next.MoveNext())
                {
                    state[node] = true;
                    work.Pop();
                    continue;
                }

                string target = next.Current;
                if (!state.TryGetValue(target, out bool done))
                {
                    state[target] = false;
                    work.Push((target, Successors(target).GetEnumerator()));
                }
                else if (!done)
                {
                    return false;
                }
            }
        }

        return true;

        IEnumerable<string> Successors(string node) =>
            graph.Direct[node].Where(t => t != predicate && members.Contains(t));
    }

    // The reference's DiamondOrder: main, then the stop predicate, then greedily the member with the largest share of
    // its in-component reads already computed in this round; ties by name.
    private static ImmutableArray<string> DiamondOrder(
        ImmutableArray<string> visible, ImmutableDictionary<string, ImmutableArray<string>> reads, string main, string? stop)
    {
        var order = new List<string> { main };
        if (!string.IsNullOrEmpty(stop))
        {
            order.Add(stop);
        }

        var done = new HashSet<string>(order, StringComparer.Ordinal);
        var remaining = new SortedSet<string>(visible.Where(m => !done.Contains(m)), StringComparer.Ordinal);
        while (remaining.Count > 0)
        {
            string? chosen = null;
            double best = double.NegativeInfinity;
            foreach (string candidate in remaining)
            {
                // Remaining is sorted: a later candidate wins only with a strictly larger share.
                double share = Share(candidate);
                if (share > best)
                {
                    best = share;
                    chosen = candidate;
                }
            }

            order.Add(chosen!);
            done.Add(chosen!);
            remaining.Remove(chosen!);
        }

        return [.. order];

        double Share(string member)
        {
            ImmutableArray<string> deps = reads[member];
            return deps.IsEmpty ? 1.0 : (double)deps.Count(done.Contains) / deps.Length;
        }
    }

    private static RecursionSpec Spec(Annotation annotation)
    {
        RecordValue arguments = annotation.Arguments;
        return new RecursionSpec(
            annotation.Subject,
            Integer(annotation, "1", "depth"),
            Mode(annotation),
            arguments["iterative"] switch
            {
                null => null,
                BoolValue { Value: var flag } => flag,
                _ => throw Bad(annotation, "iterative", "true or false"),
            },
            arguments["stop"] switch
            {
                null => null,
                PredicateValue { Predicate: var stop } => stop,
                _ => throw Bad(annotation, "stop", "a predicate"),
            },
            arguments["satellites"] switch
            {
                null => null,
                ListValue list when list.Elements.All(static e => e is PredicateValue) =>
                    [.. list.Elements.Select(static e => ((PredicateValue)e).Predicate)],
                _ => throw Bad(annotation, "satellites", "a list of predicates"),
            },
            Integer(annotation, "ignition", "ignition"),
            Integer(annotation, "stop_cadence", "stop_cadence"),
            annotation.Text);
    }

    private static RecursionMode Mode(Annotation annotation) =>
        annotation.Arguments["mode"] switch
        {
            null => RecursionMode.Default,
            NullValue => RecursionMode.None,
            StringValue { Value: "diamond" } => RecursionMode.Diamond,
            StringValue { Value: "iterative" } => RecursionMode.Iterative,
            StringValue { Value: "neural" } => RecursionMode.Neural,
            StringValue { Value: "socratic" } => RecursionMode.Socratic,
            StringValue { Value: "fixpoint" } => RecursionMode.Fixpoint,
            var other => throw new LogicaCompileException(
                $"Recursive predicate {annotation.Subject} has unknown mode {PythonText(other)}. Valid modes: diamond, iterative.",
                annotation.Text),
        };

    private static long? Integer(Annotation annotation, string key, string what) =>
        annotation.Arguments[key] switch
        {
            null => null,
            IntegerValue { Value: var value } when value >= long.MinValue && value <= long.MaxValue => (long)value,
            _ => throw Bad(annotation, what, "an integer"),
        };

    private static LogicaCompileException Bad(Annotation annotation, string what, string expected) =>
        new($"The {what} of @Recursive({annotation.Subject}) must be {expected}.", annotation.Text);

    // How the reference prints a value into its message: Python's str().
    private static string PythonText(AnnotationValue value) =>
        value switch
        {
            StringValue s => s.Value,
            IntegerValue i => i.Value.ToString(CultureInfo.InvariantCulture),
            FloatValue f => f.Value.ToString("R", CultureInfo.InvariantCulture),
            BoolValue b => b.Value ? "True" : "False",
            _ => value.ToString(),
        };

    private static long FloorMod(long a, long b) => ((a % b) + b) % b;

    private static long FloorDiv(long a, long b) => (a - FloorMod(a, b)) / b;
}
