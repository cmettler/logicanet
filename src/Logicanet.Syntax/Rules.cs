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

/// <summary>
/// A parsed file: the reference's <c>ParseFile</c> result. For the main file <see cref="Rules"/> holds its own rules
/// followed by the rules of every imported file, in the order the imports were first met.
/// </summary>
/// <param name="Rules">The rules after all of the parser's rewrites (DNF, multi-body aggregation, imports).</param>
/// <param name="ImportedPredicates">This file's import statements.</param>
/// <param name="PredicatesPrefix">"" for the main file; for an imported file the prefix of its predicates, e.g. <c>Canada_</c>.</param>
/// <param name="FileName"><c>main</c>, or the dotted import path.</param>
public sealed record ParsedFile(
    ImmutableArray<Rule> Rules,
    ImmutableArray<ImportedPredicate> ImportedPredicates,
    string PredicatesPrefix,
    string FileName);

/// <summary>One <c>import path.to.file.Predicate [as Synonym]</c> statement.</summary>
public sealed record ImportedPredicate(string File, string PredicateName, string? Synonym);

/// <summary>The denotation flags of a rule head (and of a combine, which is always distinct).</summary>
[Flags]
public enum RuleDenotations
{
    /// <summary>No denotation.</summary>
    None = 0,

    /// <summary><c>distinct</c>, written or implied by an aggregating head value (<c>distinct_denoted</c>).</summary>
    Distinct = 1,

    /// <summary><c>couldbe</c>.</summary>
    CouldBe = 2,

    /// <summary><c>cantbe</c>.</summary>
    CantBe = 4,

    /// <summary><c>shouldbe</c>.</summary>
    ShouldBe = 8,
}

/// <summary>
/// A rule; also the shape of a <c>combine</c> expression, which the compiler treats as a rule.
/// </summary>
/// <param name="Head">The head call. A functional value is its field <c>logica_value</c>.</param>
/// <param name="Body">The body; after the DNF rewrite always a <see cref="ConjunctionProposition"/>. Null for a fact.</param>
/// <param name="FullText">The statement text without comments (<c>full_text</c>).</param>
/// <param name="Denotations">The head's denotation flags.</param>
/// <param name="OrderBy">The <c>order_by(...)</c> arguments, already shifted by one (<c>orderby_denoted</c>).</param>
/// <param name="Limit">The <c>limit(...)</c> arguments, already shifted by one (<c>limit_denoted</c>).</param>
public sealed record Rule(
    Call Head,
    Proposition? Body,
    SourceSpan FullText,
    RuleDenotations Denotations = RuleDenotations.None,
    Record? OrderBy = null,
    Record? Limit = null)
{
    /// <summary>True when the rule is distinct.</summary>
    public bool IsDistinct => (Denotations & RuleDenotations.Distinct) != 0;
}
