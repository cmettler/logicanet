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
// annotations, UnfoldRecursion, RunMakes) and compiler/rule_translate.py (NamesAllocator.FunctionExists); changed
// from the original.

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
    private readonly ImmutableDictionary<string, string> originOf;

    private ProgramModel(
        CoreProgram program,
        CoreProgram expanded,
        ImmutableDictionary<string, string> originOf,
        CoreProgram library,
        Annotations annotations,
        ImmutableDictionary<string, Predicate> predicates,
        ImmutableArray<string> predicateOrder,
        DependencyGraph dependencies,
        ImmutableArray<RecursiveComponent> recursion,
        DuckDbCatalog catalog)
    {
        Program = program;
        Catalog = catalog;
        Expanded = expanded;
        this.originOf = originOf;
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

    /// <summary>The core program, as written.</summary>
    public CoreProgram Program { get; }

    /// <summary>The program after functor expansion (<see cref="Functors"/>): its clauses, with predicates proven empty
    /// renamed, then the copies each <c>@Make</c> made, then the constant predicates of constant arguments.</summary>
    public CoreProgram Expanded { get; }

    /// <summary>The predicate of the program as written that <paramref name="predicate"/> is a copy of, following
    /// copies of copies; the predicate itself if it is not a copy.</summary>
    public string OriginOf(string predicate)
    {
        string origin = predicate;
        while (originOf.TryGetValue(origin, out string? from))
        {
            origin = from;
        }

        return origin;
    }

    /// <summary>The dialect's library, appended to the program: <see cref="DuckDbLibrary"/> on DuckDB, empty for the
    /// other engines (Logicanet compiles only for DuckDB).</summary>
    public CoreProgram Library { get; }

    /// <summary>The annotations of the expanded program and the library, evaluated; copies carry the annotations they
    /// inherit.</summary>
    public Annotations Annotations { get; }

    /// <summary>The defined predicates (annotation clauses excluded), the library's included. A program that defines a
    /// library predicate adds its clauses to the library's, as in the reference.</summary>
    public ImmutableDictionary<string, Predicate> Predicates { get; }

    /// <summary>The defined predicates in order of first appearance.</summary>
    public ImmutableArray<string> PredicateOrder { get; }

    /// <summary>What each predicate of the expanded program mentions (the orbits of <c>@Recursive</c> included), and
    /// its components. The library is not in it: the reference appends the library after its recursion and functor
    /// passes.</summary>
    public DependencyGraph Dependencies { get; }

    /// <summary>The recursive components and how the reference evaluates each, by least member: those of the program
    /// as written, and the copies functors made of them, which are evaluated as their origin is.</summary>
    public ImmutableArray<RecursiveComponent> Recursion { get; }

    /// <summary>The functions DuckDB has (U2): the calling database's, or DuckDB 2.0.1's own without a host.</summary>
    public DuckDbCatalog Catalog { get; }

    /// <summary>The recursive component <paramref name="predicate"/> belongs to, or null.</summary>
    public RecursiveComponent? RecursionOf(string predicate) => recursionOf.GetValueOrDefault(predicate);

    /// <summary>
    /// Builds the model, in the reference's order: evaluates the annotations; builds the dependency graph with the
    /// orbits of <c>@Recursive</c> and decides how each recursive component is evaluated; expands the functors;
    /// appends the dialect's library; indexes the predicates and checks that each predicate's clauses agree on
    /// <c>distinct</c>; evaluates the annotations of the result.
    /// </summary>
    /// <param name="program">The core program.</param>
    /// <param name="userFlags">The user's flag values (<c>--name=value</c>), each declared by <c>@DefineFlag</c>.</param>
    /// <param name="catalog">The functions DuckDB has; <see cref="DuckDbCatalog.BuiltIn"/> when null.</param>
    /// <exception cref="LogicaCompileException">An annotation or a predicate's clauses are inconsistent.</exception>
    public static ProgramModel Build(CoreProgram program, IReadOnlyDictionary<string, string>? userFlags = null, DuckDbCatalog? catalog = null)
    {
        ArgumentNullException.ThrowIfNull(program);
        Annotations written = Annotations.Collect(program.Clauses, userFlags);
        ImmutableArray<RecursionSpec> specs = written.Recursive;
        Dictionary<string, ImmutableArray<string>> orbits = RecursionAnalysis.Orbits(specs);
        DependencyGraph writtenGraph = DependencyGraph.Build(program.Clauses, orbits);
        ImmutableArray<RecursiveComponent> writtenRecursion = RecursionAnalysis.Analyse(writtenGraph, specs, written.Engine);

        FunctorExpansion expansion = Functors.Expand(program.Clauses, written.All("@Make"), orbits);
        CoreProgram library = written.Engine == "duckdb" ? DuckDbLibrary.Program : new CoreProgram([]);
        var clausesOf = new Dictionary<string, ImmutableArray<Clause>.Builder>(StringComparer.Ordinal);
        var order = ImmutableArray.CreateBuilder<string>();
        foreach (Clause clause in expansion.Clauses.Concat(library.Clauses))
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

        Annotations annotations = Annotations.Collect([.. expansion.Clauses, .. library.Clauses], userFlags);
        DependencyGraph dependencies = DependencyGraph.Build(expansion.Clauses, expansion.Orbits);
        string Origin(string predicate)
        {
            while (expansion.OriginOf.TryGetValue(predicate, out string? from))
            {
                predicate = from;
            }

            return predicate;
        }

        ImmutableArray<RecursiveComponent> recursion = RecursionAnalysis.Carry(dependencies, writtenRecursion, Origin);
        ImmutableDictionary<string, Predicate> indexed = predicates.ToImmutable();
        foreach (RecursiveComponent component in recursion.Where(static c => c.Style == RecursionStyle.Fixpoint))
        {
            FixpointCheck.Check(component, indexed);
        }

        return new ProgramModel(
            program, new CoreProgram(expansion.Clauses), expansion.OriginOf, library, annotations, indexed,
            order.ToImmutable(), dependencies, recursion, catalog ?? DuckDbCatalog.BuiltIn);
    }

    /// <summary>
    /// True when a call of <paramref name="name"/> in an expression is a function: one of the reference's built-in
    /// functions and operators, a predicate compiled as a user-defined function, or, where the program does not define
    /// the name, a scalar function, aggregate or macro of DuckDB (<see cref="DuckDbFunction(string)"/>). Any other call
    /// is the value of a predicate: <c>F(x)</c> stands for <c>F(x, logica_value: v)</c> in the body and <c>v</c> in its
    /// place.
    /// </summary>
    public bool IsFunction(string name) => IsLogicaFunction(name) || DuckDbFunction(name) is not null;

    /// <summary>True for a function of Logica's own: a built-in function or operator, or a predicate compiled as a
    /// user-defined function. These come before DuckDB's (U2).</summary>
    public bool IsLogicaFunction(string name) => BasisFunctions.Names.Contains(name) || userFunctions.Contains(name);

    /// <summary>The DuckDB function a call of <paramref name="name"/> is (U2, decision of 2026-12-14): a scalar function,
    /// aggregate or macro of <see cref="Catalog"/> by its exact name or in CamelCase, where the name is neither one of
    /// Logica's functions nor a predicate of the program; else null.</summary>
    public DuckDbFunction? DuckDbFunction(string name) =>
        IsLogicaFunction(name) || Predicates.ContainsKey(name) ? null : Catalog.Function(name);

    /// <summary>The DuckDB table function or table macro an atom of <paramref name="name"/> reads (U2): one of
    /// <see cref="Catalog"/>, where the program does not define the name; else null (an external table).</summary>
    public DuckDbFunction? DuckDbTable(string name) =>
        Predicates.ContainsKey(name) || BasisFunctions.Names.Contains(name) ? null : Catalog.Table(name);

    /// <summary>True for a call of a lowercase name that is neither a function of Logica's or DuckDB's nor a predicate
    /// of the program: an error (U2), where a capitalized name is the value of an external table.</summary>
    public bool IsUnknownFunction(string name) =>
        name.Length > 0 && char.IsAsciiLetterLower(name[0]) && !IsFunction(name) && !Predicates.ContainsKey(name);
}
