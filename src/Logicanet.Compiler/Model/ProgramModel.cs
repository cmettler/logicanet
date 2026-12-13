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
// Ported to C# for Logicanet from compiler/universe.py (LogicaProgram: rule index, CheckDistinctConsistency,
// annotations, UnfoldRecursion) and compiler/rule_translate.py (NamesAllocator.FunctionExists); changed from the
// original.

using System.Collections.Immutable;
using Logicanet.Compiler.Core;

namespace Logicanet.Compiler.Model;

/// <summary>A defined predicate and its clauses, in program order.</summary>
public sealed record Predicate(string Name, ImmutableArray<Clause> Clauses)
{
    /// <summary>True when its clauses are distinct (they all agree; <see cref="ProgramModel.Build"/> checks).</summary>
    public bool IsDistinct => Clauses[0].IsDistinct;
}

/// <summary>
/// Rung 3, the program model: what the whole program says about each predicate. Built from a core program; read
/// by the rungs that compile single rules.
/// </summary>
public sealed class ProgramModel
{
    private readonly HashSet<string> userFunctions;
    private readonly Dictionary<string, RecursiveComponent> recursionOf;

    private ProgramModel(
        CoreProgram program,
        CoreProgram library,
        Annotations annotations,
        ImmutableDictionary<string, Predicate> predicates,
        ImmutableArray<string> predicateOrder,
        DependencyGraph dependencies,
        ImmutableArray<RecursiveComponent> recursion)
    {
        Program = program;
        Library = library;
        Annotations = annotations;
        Predicates = predicates;
        PredicateOrder = predicateOrder;
        Dependencies = dependencies;
        Recursion = recursion;
        userFunctions = new HashSet<string>(annotations.CompileAsUdf, StringComparer.Ordinal);
        recursionOf = new Dictionary<string, RecursiveComponent>(StringComparer.Ordinal);
        foreach (RecursiveComponent component in recursion)
        {
            foreach (string member in component.Members)
            {
                recursionOf[member] = component;
            }
        }
    }

    /// <summary>The core program.</summary>
    public CoreProgram Program { get; }

    /// <summary>The dialect's library, appended to the program: <see cref="DuckDbLibrary"/> on DuckDB, empty for the
    /// other engines (Logicanet compiles only for DuckDB).</summary>
    public CoreProgram Library { get; }

    /// <summary>The annotations, evaluated.</summary>
    public Annotations Annotations { get; }

    /// <summary>The defined predicates (annotation clauses excluded), the library's included. A program that defines a
    /// library predicate adds its clauses to the library's, as in the reference.</summary>
    public ImmutableDictionary<string, Predicate> Predicates { get; }

    /// <summary>The defined predicates in order of first appearance.</summary>
    public ImmutableArray<string> PredicateOrder { get; }

    /// <summary>What each predicate of the program mentions (the orbits of <c>@Recursive</c> included), and its
    /// components. The library is not in it: the reference appends the library after its recursion and functor
    /// passes.</summary>
    public DependencyGraph Dependencies { get; }

    /// <summary>The recursive components and how the reference evaluates each, in the reference's order.</summary>
    public ImmutableArray<RecursiveComponent> Recursion { get; }

    /// <summary>The recursive component <paramref name="predicate"/> belongs to, or null.</summary>
    public RecursiveComponent? RecursionOf(string predicate) => recursionOf.GetValueOrDefault(predicate);

    /// <summary>
    /// Builds the model: evaluates the annotations, builds the dependency graph with the orbits of <c>@Recursive</c>,
    /// decides how each recursive component is evaluated, appends the dialect's library, indexes the predicates and
    /// checks that each predicate's clauses agree on <c>distinct</c>.
    /// </summary>
    /// <param name="program">The core program.</param>
    /// <param name="userFlags">The user's flag values (<c>--name=value</c>), each declared by <c>@DefineFlag</c>.</param>
    /// <exception cref="LogicaCompileException">An annotation or a predicate's clauses are inconsistent.</exception>
    public static ProgramModel Build(CoreProgram program, IReadOnlyDictionary<string, string>? userFlags = null)
    {
        ArgumentNullException.ThrowIfNull(program);
        Annotations annotations = Annotations.Collect(program.Clauses, userFlags);

        // The reference analyses recursion before it checks the clauses of each predicate.
        ImmutableArray<RecursionSpec> specs = annotations.Recursive;
        DependencyGraph dependencies = DependencyGraph.Build(program.Clauses, RecursionAnalysis.Orbits(specs));
        ImmutableArray<RecursiveComponent> recursion = RecursionAnalysis.Analyse(dependencies, specs, annotations.Engine);

        CoreProgram library = annotations.Engine == "duckdb" ? DuckDbLibrary.Program : new CoreProgram([]);
        var clausesOf = new Dictionary<string, ImmutableArray<Clause>.Builder>(StringComparer.Ordinal);
        var order = ImmutableArray.CreateBuilder<string>();
        foreach (Clause clause in program.Clauses.Concat(library.Clauses))
        {
            if (!clausesOf.TryGetValue(clause.Predicate, out var clauses))
            {
                clauses = ImmutableArray.CreateBuilder<Clause>();
                clausesOf[clause.Predicate] = clauses;
            }
            else if (clauses[0].IsDistinct != clause.IsDistinct)
            {
                throw new LogicaCompileException(
                    $"Either all rules of a predicate must be distinct denoted or none. Predicate {clause.Predicate} violates it.",
                    clause.FullText);
            }

            clauses.Add(clause);
            if (!clause.IsAnnotation && clauses.Count == 1)
            {
                order.Add(clause.Predicate);
            }
        }

        var predicates = ImmutableDictionary.CreateBuilder<string, Predicate>(StringComparer.Ordinal);
        foreach (string name in order)
        {
            predicates[name] = new Predicate(name, clausesOf[name].ToImmutable());
        }

        return new ProgramModel(program, library, annotations, predicates.ToImmutable(), order.ToImmutable(), dependencies, recursion);
    }

    /// <summary>
    /// True when a call of <paramref name="name"/> in an expression is a function: one of the reference's built-in
    /// functions and operators, or a predicate compiled as a user-defined function. Any other call is the value of a
    /// predicate: <c>F(x)</c> stands for <c>F(x, logica_value: v)</c> in the body and <c>v</c> in its place.
    /// </summary>
    public bool IsFunction(string name) => BasisFunctions.Names.Contains(name) || userFunctions.Contains(name);
}
