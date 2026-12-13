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
// Ported to C# for Logicanet from compiler/functors.py (Functors.MakeAll, ParseMakeInstruction, CallFunctor,
// AllRulesOf, CollectAnnotations, CallKey, GetConstantFunction, RemoveRulesProvenToBeNil); changed from the
// original: a functor may copy a recursive predicate (the reference has unfolded recursion before), copies come in
// program order, and the dependency graph is rebuilt instead of patched.

using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;
using Logicanet.Compiler.Core;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Model;

/// <summary>The program after functor expansion.</summary>
/// <param name="Clauses">The program's clauses (with predicates proven empty renamed), then the copies each
/// <c>@Make</c> made (the made predicate's clauses, then its copied dependencies', then their inherited annotations,
/// each in program order), then the constant predicates of constant arguments.</param>
/// <param name="OriginOf">For each predicate a functor call made, the predicate it was copied from: the functor for the
/// made predicate, the original for a copied dependency (<c>X_fN</c> from <c>X</c>).</param>
/// <param name="Orbits">The orbits of <c>@Recursive</c>, with the copies' renamed.</param>
internal sealed record FunctorExpansion(
    ImmutableArray<Clause> Clauses,
    ImmutableDictionary<string, string> OriginOf,
    ImmutableDictionary<string, ImmutableArray<string>> Orbits);

/// <summary>
/// Runs the <c>@Make</c> instructions (<c>R := F(A: V)</c>): each makes <c>R</c> a copy of <c>F</c> with the
/// predicate <c>A</c> replaced by <c>V</c>, copying every predicate between <c>F</c> and <c>A</c> too.
/// </summary>
/// <remarks>
/// <para>As in the reference: instructions run in name order, an instruction waits until the functor, what it
/// depends on and its arguments are built; a copied dependency is named <c>X_fN</c> after the N-th call and reused
/// by a later call with the same relevant arguments; copies inherit <c>@Limit</c>, <c>@OrderBy</c>,
/// <c>@Ground</c>, <c>@NoInject</c> and <c>@Iteration</c>; a number or string argument becomes a constant predicate
/// <c>LogicaCompilerConstantN() = value</c>. Then predicates all of whose clauses mention <c>nil</c> (or a predicate
/// proven empty) are proven empty: their heads are renamed <c>Nullified…</c> and mentions of them become
/// <c>nil</c>. The reference runs this pass on every program, with or without <c>@Make</c>.</para>
/// <para>Unlike the reference, which has unfolded recursion before, a functor may be recursive or depend on recursive
/// predicates: the copy of a component is a component of copies, evaluated as its origin is.</para>
/// </remarks>
internal sealed class Functors
{
    private static readonly string[] InheritedAnnotations = ["@Limit", "@OrderBy", "@Ground", "@NoInject", "@Iteration"];

    private readonly List<Clause> extended;
    private readonly Dictionary<string, HashSet<string>> orbits;
    private readonly Dictionary<string, string> originOf = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> cachedCalls = new(StringComparer.Ordinal);
    private readonly List<(Constant Value, string Name)> constants = [];
    private DependencyGraph graph;
    private int creationCount;

    private Functors(IReadOnlyList<Clause> clauses, IReadOnlyDictionary<string, ImmutableArray<string>> orbits)
    {
        extended = [.. clauses];
        this.orbits = orbits.ToDictionary(static o => o.Key, static o => new HashSet<string>(o.Value, StringComparer.Ordinal), StringComparer.Ordinal);
        graph = Graph();
    }

    /// <summary>Expands the functors of a program.</summary>
    /// <param name="clauses">The program's clauses.</param>
    /// <param name="makes">The <c>@Make</c> annotations, in program order.</param>
    /// <param name="orbits">The orbits of <c>@Recursive</c> (<see cref="RecursionAnalysis.Orbits"/>).</param>
    public static FunctorExpansion Expand(
        IReadOnlyList<Clause> clauses,
        IReadOnlyCollection<Annotation> makes,
        IReadOnlyDictionary<string, ImmutableArray<string>> orbits)
    {
        var functors = new Functors(clauses, orbits);
        functors.MakeAll(makes);
        return new FunctorExpansion(
            [.. functors.extended],
            functors.originOf.ToImmutableDictionary(StringComparer.Ordinal),
            functors.orbits.ToImmutableDictionary(static o => o.Key, static o => o.Value.Order(StringComparer.Ordinal).ToImmutableArray(), StringComparer.Ordinal));
    }

    private void MakeAll(IReadOnlyCollection<Annotation> makes)
    {
        // Parsing every instruction first numbers the constants in program order, as the reference does.
        var instructions = makes.Select(Parse).ToList();
        var needsBuilding = new HashSet<string>(instructions.Select(static i => i.Name), StringComparer.Ordinal);
        instructions.Sort(static (a, b) => string.CompareOrdinal(a.Name, b.Name));
        while (needsBuilding.Count > 0)
        {
            bool somethingBuilt = false;
            foreach (Instruction instruction in instructions)
            {
                if (!needsBuilding.Contains(instruction.Name) || needsBuilding.Contains(instruction.Applicant))
                {
                    continue;
                }

                if (ArgsOf(instruction.Applicant, instruction).Overlaps(needsBuilding)
                    || instruction.Arguments.Any(a => needsBuilding.Contains(a.Value)))
                {
                    continue;
                }

                Call(instruction);
                somethingBuilt = true;
                needsBuilding.Remove(instruction.Name);
            }

            if (needsBuilding.Count > 0 && !somethingBuilt)
            {
                Annotation stuck = makes.First(m => needsBuilding.Contains(m.Subject));
                throw new LogicaCompileException("Could not resolve Make order.", stuck.Text);
            }
        }

        RemoveClausesProvenToBeNil();
        foreach (var (value, name) in constants)
        {
            string text = value.Text is { } s ? $"{name}() = \"{s}\"" : $"{name}() = {value.Integer.ToString(CultureInfo.InvariantCulture)}";
            extended.Add(CoreLowering.Lower(LogicaParser.ParseRule(text)));
        }
    }

    // The reference's CallFunctor.
    private void Call(Instruction instruction)
    {
        (string name, string applicant, ImmutableArray<KeyValuePair<string, string>> arguments, _) = instruction;
        ImmutableSortedSet<string> applicantArgs = ArgsOf(applicant, instruction);
        string[] bad = [.. arguments.Select(static a => a.Key).Where(a => !applicantArgs.Contains(a))];
        if (bad.Length > 0)
        {
            throw new LogicaCompileException(
                $"Functor {applicant} is applied to arguments {string.Join(",", bad)}, which it does not have.", instruction.Text);
        }

        creationCount++;
        var argumentNames = new HashSet<string>(arguments.Select(static a => a.Key), StringComparer.Ordinal);

        // The functor's clauses and those of everything it depends on that depends on an argument, in program order.
        var copied = new List<Clause>();
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (argument, value) in arguments)
        {
            map[argument] = value;
        }

        // A recursive functor is copied with its whole component, fresh: a copy that shared part of a component, or
        // reused part of another copy, would be a different recursion. (The reference unfolds recursion first and
        // copies the unfolded predicates, which amounts to the same.)
        int? recursive = applicantArgs.Contains(applicant) ? graph.ComponentOf(applicant) : null;
        var cacheUpdate = new Dictionary<string, string>(StringComparer.Ordinal);
        var annotate = new HashSet<string>(StringComparer.Ordinal);
        int applicantClauses = 0; // The made predicate's clauses come first, then its copied dependencies.
        foreach (Clause clause in extended)
        {
            string head = clause.Predicate;
            if (clause.IsAnnotation || (head != applicant && !applicantArgs.Contains(head)))
            {
                continue;
            }

            bool sameComponent = head != applicant && recursive is { } c && graph.ComponentOf(head) == c;
            if (head != applicant && !sameComponent && !graph.Closure(head).Overlaps(argumentNames))
            {
                continue; // It does not depend on an argument: the copy shares it.
            }

            if (head == applicant)
            {
                map[head] = name;
                copied.Insert(applicantClauses++, clause);
                annotate.Add(head);
                continue;
            }

            if (argumentNames.Contains(head))
            {
                continue;
            }

            string key = CallKey(head, arguments);
            if (!sameComponent && cachedCalls.TryGetValue(key, out string? cached))
            {
                map[head] = cached;
                continue;
            }

            string copy = head + "_f" + creationCount.ToString(CultureInfo.InvariantCulture);
            map[head] = copy;
            if (!sameComponent)
            {
                cacheUpdate[key] = copy;
            }

            copied.Add(clause);
            annotate.Add(head);
        }

        if (copied.Count == 0)
        {
            throw new LogicaCompileException($"Rules for {applicant} when making {name} are not found", instruction.Text);
        }

        foreach (var (key, copy) in cacheUpdate)
        {
            cachedCalls[key] = copy;
        }

        copied.AddRange(CollectAnnotations(annotate));
        foreach (Clause clause in copied)
        {
            Clause copy = Renaming.Rename(clause, map);
            extended.Add(copy);
            if (!clause.IsAnnotation)
            {
                originOf.TryAdd(copy.Predicate, clause.Predicate);
                if (orbits.TryGetValue(clause.Predicate, out HashSet<string>? orbit))
                {
                    if (!orbits.TryGetValue(copy.Predicate, out HashSet<string>? copyOrbit))
                    {
                        copyOrbit = new HashSet<string>(StringComparer.Ordinal);
                        orbits[copy.Predicate] = copyOrbit;
                    }

                    copyOrbit.UnionWith(orbit.Select(o => map.GetValueOrDefault(o, o)));
                }
            }
        }

        graph = Graph();
    }

    // The annotations the copies inherit, in the reference's order: by annotation, in order of first appearance.
    private IEnumerable<Clause> CollectAnnotations(HashSet<string> predicates)
    {
        var byKind = new OrderedDictionary<string, List<Clause>>(StringComparer.Ordinal);
        foreach (Clause clause in extended)
        {
            if (!byKind.TryGetValue(clause.Predicate, out List<Clause>? clauses))
            {
                clauses = [];
                byKind[clause.Predicate] = clauses;
            }

            clauses.Add(clause);
        }

        foreach (var (kind, clauses) in byKind)
        {
            if (Array.IndexOf(InheritedAnnotations, kind) < 0)
            {
                continue;
            }

            foreach (Clause clause in clauses)
            {
                if (clause.Head.Items is not [{ Value: PredicateTerm { Predicate: var subject } }, ..])
                {
                    throw new LogicaCompileException(
                        "This annotation requires predicate symbol as the first positional argument.", clause.FullText);
                }

                if (predicates.Contains(subject))
                {
                    yield return clause;
                }
            }
        }
    }

    // The reference's CallKey: the functor with the arguments it depends on, sorted.
    private string CallKey(string functor, ImmutableArray<KeyValuePair<string, string>> arguments)
    {
        ImmutableSortedSet<string> args = graph.Closure(functor);
        IEnumerable<string> relevant = arguments
            .Where(a => args.Contains(a.Key))
            .OrderBy(static a => a.Key, StringComparer.Ordinal)
            .Select(static a => $"{a.Key}: {a.Value}");
        return $"{functor}({string.Join(",", relevant)})";
    }

    private ImmutableSortedSet<string> ArgsOf(string functor, Instruction instruction) =>
        graph.Direct.ContainsKey(functor)
            ? graph.Closure(functor)
            : throw new LogicaCompileException($"Functor {functor} is not defined, so {instruction.Name} can not be made from it.", instruction.Text);

    // The reference's RemoveRulesProvenToBeNil.
    private void RemoveClausesProvenToBeNil()
    {
        var proven = new HashSet<string>(StringComparer.Ordinal) { "nil" };
        var defined = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (Clause clause in extended)
        {
            if (seen.Add(clause.Predicate))
            {
                defined.Add(clause.Predicate);
            }
        }

        while (true)
        {
            var clean = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (Clause clause in extended)
            {
                clean[clause.Predicate] = clean.GetValueOrDefault(clause.Predicate) + (Renaming.CountOutsideCombines(clause, proven) == 0 ? 1 : 0);
            }

            string[] empty = [.. defined.Where(p => clean[p] == 0)];
            if (empty.All(proven.Contains))
            {
                break;
            }

            proven.UnionWith(empty);
        }

        foreach (string predicate in defined.Where(p => p != "nil" && proven.Contains(p)))
        {
            var toNil = new Dictionary<string, string>(StringComparer.Ordinal) { [predicate] = "nil" };
            for (int i = 0; i < extended.Count; i++)
            {
                Clause clause = extended[i];
                if (clause.Predicate == predicate)
                {
                    extended[i] = clause with { Predicate = "Nullified" + predicate };
                }
                else if (!clause.IsAnnotation)
                {
                    extended[i] = Renaming.Rename(clause, toNil);
                }
            }

            if (!predicate.Contains('_', StringComparison.Ordinal))
            {
                throw new LogicaCompileException(
                    $"Predicate {predicate} was proven to be empty. Most likely initial base condition of recursion is missing, "
                    + "or flat recursion is not given enough steps.",
                    extended.First(c => c.Predicate == "Nullified" + predicate).FullText);
            }

            if (orbits.Remove(predicate, out HashSet<string>? orbit))
            {
                orbits["Nullified" + predicate] = orbit;
            }

            foreach (HashSet<string> names in orbits.Values)
            {
                if (names.Remove(predicate))
                {
                    names.Add("nil");
                }
            }
        }

        graph = Graph();
    }

    private DependencyGraph Graph() =>
        DependencyGraph.Build(extended, orbits.ToDictionary(static o => o.Key, static o => o.Value.ToImmutableArray(), StringComparer.Ordinal));

    // The reference's ParseMakeInstruction: @Make(R, F, {A: V, ...}); a number or string V becomes a constant.
    private Instruction Parse(Annotation make)
    {
        if (make.Arguments["1"] is not PredicateValue { Predicate: var applicant } || make.Arguments["2"] is not RecordValue arguments)
        {
            throw BadCall(make);
        }

        var map = ImmutableArray.CreateBuilder<KeyValuePair<string, string>>(arguments.Fields.Length);
        foreach (var (argument, value) in arguments.Fields)
        {
            string target = value switch
            {
                PredicateValue { Predicate: var predicate } => predicate,
                IntegerValue { Value: var n } => ConstantFunction(new Constant(n, null)),
                BoolValue { Value: var b } => ConstantFunction(new Constant(b ? BigInteger.One : BigInteger.Zero, null)),
                StringValue { Value: var s } => ConstantFunction(new Constant(BigInteger.Zero, s)),
                _ => throw BadCall(make),
            };
            map.Add(new KeyValuePair<string, string>(argument, target));
        }

        return new Instruction(make.Subject, applicant, map.MoveToImmutable(), make.Text);
    }

    private string ConstantFunction(Constant value)
    {
        foreach (var (known, name) in constants)
        {
            if (known == value)
            {
                return name;
            }
        }

        string function = "LogicaCompilerConstant" + constants.Count.ToString(CultureInfo.InvariantCulture);
        constants.Add((value, function));
        return function;
    }

    private static LogicaCompileException BadCall(Annotation make) =>
        new($"Bad functor call (aka @Make instruction):\n{make.Text}", make.Text);

    private sealed record Instruction(
        string Name, string Applicant, ImmutableArray<KeyValuePair<string, string>> Arguments, SourceSpan Text);

    // A constant argument: an integer (Python's True and False are 1 and 0), or a string.
    private sealed record Constant(BigInteger Integer, string? Text);
}
