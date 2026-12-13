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

/// <summary>A literal value.</summary>
public abstract record Literal;

/// <summary>A number, kept as source text (<c>1e3</c>, <c>-5</c>, <c>inf</c>, <c>1_000</c>); one trailing <c>u</c>
/// is dropped and <c>∞</c> becomes <c>-1</c>.</summary>
public sealed record NumberLiteral(string Number) : Literal;

/// <summary>A string: the text between <c>"</c> or <c>"""</c> as written, or a <c>'...'</c> string with its
/// Python escapes applied.</summary>
public sealed record StringLiteral(string Value) : Literal;

/// <summary><c>true</c> or <c>false</c>.</summary>
public sealed record BoolLiteral(bool Value) : Literal;

/// <summary><c>null</c>.</summary>
public sealed record NullLiteral : Literal
{
    /// <summary>The one instance.</summary>
    public static NullLiteral Instance { get; } = new NullLiteral();
}

/// <summary>A list <c>[a, b, c]</c>.</summary>
public sealed record ListLiteral(ImmutableArray<Expression> Elements) : Literal;

/// <summary>A predicate used as a value: a capitalised name, <c>nil</c> or <c>++?</c>.</summary>
public sealed record PredicateLiteral(string PredicateName) : Literal;
