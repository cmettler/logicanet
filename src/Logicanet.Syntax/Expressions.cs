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
/// An expression. <see cref="Heritage"/> is its source text (<c>expression_heritage</c>); it is null on nodes the
/// parser synthesised, exactly where the reference has no <c>expression_heritage</c> key.
/// </summary>
public abstract record Expression(SourceSpan? Heritage);

/// <summary>A literal: <c>{'literal': ...}</c>.</summary>
public sealed record LiteralExpression(Literal Literal, SourceSpan? Heritage) : Expression(Heritage);

/// <summary>A variable: <c>{'variable': {'var_name': ...}}</c>. Multi-body aggregation names some by position.</summary>
public sealed record VariableExpression(FieldKey Name, SourceSpan? Heritage) : Expression(Heritage);

/// <summary>A call: <c>{'call': ...}</c>. Infix and unary operators, negation, array subscripts and
/// propositional implication in expressions all arrive here as calls.</summary>
public sealed record CallExpression(Call Call, SourceSpan? Heritage) : Expression(Heritage);

/// <summary>A record literal <c>{a: 1, b: 2}</c>: <c>{'record': ...}</c>.</summary>
public sealed record RecordExpression(Record Record, SourceSpan? Heritage) : Expression(Heritage);

/// <summary>Field access <c>r.field</c>: <c>{'subscript': {'record': ..., 'subscript': {'literal': {'the_symbol': ...}}}}</c>.</summary>
public sealed record SubscriptExpression(Expression Record, string Symbol, SourceSpan? Heritage) : Expression(Heritage);

/// <summary>A <c>combine</c> (in any of its three spellings): <c>{'combine': rule}</c>.</summary>
/// <param name="Rule">The combine as a rule: head <c>Combine(logica_value: aggregation)</c>, distinct, optional body.</param>
/// <param name="Heritage">The source text, absent on the combine inside a negation.</param>
public sealed record CombineExpression(Rule Rule, SourceSpan? Heritage) : Expression(Heritage);

/// <summary><c>if c1 then e1 else if c2 then e2 else e3</c>: <c>{'implication': {'if_then': [...], 'otherwise': ...}}</c>.</summary>
public sealed record ImplicationExpression(ImmutableArray<IfThen> IfThens, Expression Otherwise, SourceSpan? Heritage)
    : Expression(Heritage);

/// <summary>One <c>if ... then ...</c> branch.</summary>
public sealed record IfThen(Expression Condition, Expression Consequence);
