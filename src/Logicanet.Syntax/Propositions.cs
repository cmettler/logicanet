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
// Ported to C# for Logicanet from parser_py/parse.py (the shape of its syntax dicts); changed from the original.

using System.Collections.Immutable;

namespace Logicanet.Syntax;

/// <summary>A proposition in a rule or combine body.</summary>
public abstract record Proposition;

/// <summary>A predicate call, including infix comparisons and negation (<c>IsNull(combine Min= 1 :- ...)</c>).</summary>
public sealed record PredicateProposition(Call Call) : Proposition;

/// <summary><c>left == right</c>, and the concise combine <c>x Op= e :- body</c>.</summary>
public sealed record UnificationProposition(Expression Left, Expression Right) : Proposition;

/// <summary><c>element in list</c>.</summary>
public sealed record InclusionProposition(Expression Element, Expression List) : Proposition;

/// <summary><c>a, b, c</c>. Nested conjunctions survive only inside combine and negation bodies.</summary>
public sealed record ConjunctionProposition(ImmutableArray<Proposition> Conjuncts) : Proposition;

/// <summary><c>a | b</c>. Survives only inside combine and negation bodies; rule bodies are expanded to DNF.</summary>
public sealed record DisjunctionProposition(ImmutableArray<Proposition> Disjuncts) : Proposition;
