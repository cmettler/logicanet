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
// Ported to C# for Logicanet from compiler/universe.py (SingleRuleSql, RunInjections, PredicateSql) and
// compiler/rule_translate.py (SortUnnestings); changed from the original.

using System.Collections.Immutable;
using Logicanet.Compiler.Core;
using Logicanet.Compiler.Model;
using Logicanet.Compiler.Types;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Queries;

/// <summary>
/// Rung 5: the conjunctive query of each clause in each phase, as the reference's <c>SingleRuleSql</c> builds it up to
/// printing: extraction, injection of single-rule predicates, elimination of internal variables, the nil check, and the
/// aggregation and negation subqueries.
/// </summary>
/// <remarks>
/// <para>The structure of a rule does not depend on where it is compiled from (report 09, finding 1), so a query is a
/// function of (clause, phase), memoised. Recursion needs no special case beyond what a member's atom reads in each
/// phase (report 09 §11.5): the state of the loop in a step, the final of a member earlier in the round (injected by the
/// usual rule) or the state in a diamond's final, the level below in a level of flat recursion, nil below level 0 and
/// for a level proven empty.</para>
/// </remarks>
public sealed class ConjunctiveQueries
{
    private const int InjectionLimit = 1000;
    private const int CombineDepthLimit = 64;

    internal static LogicaCompileException TooDeep(SourceSpan text) =>
        new LogicaCompileException(
            "Recursion in this rule is too deep. It is running over Python defualt recursion limit. If this is "
            + "intentional use sys.setrecursionlimit(10000) command in your notebook, or script.",
            text);

    private readonly ProgramModel model;
    private readonly ProgramTypes types;
    private readonly Dictionary<string, List<Clause>> rulesOf = new(StringComparer.Ordinal);
    private readonly Dictionary<QueryContext, RuleQuery> cache = [];

    /// <summary>The queries of a program.</summary>
    public ConjunctiveQueries(ProgramModel model, ProgramTypes types)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(types);
        this.model = model;
        this.types = types;
        foreach (Clause clause in model.Expanded.Clauses.Concat(model.Library.Clauses))
        {
            if (!clause.IsAnnotation)
            {
                if (!rulesOf.TryGetValue(clause.Predicate, out List<Clause>? rules))
                {
                    rules = [];
                    rulesOf[clause.Predicate] = rules;
                }

                rules.Add(clause);
            }
        }
    }

    /// <summary>The phases a clause is compiled in: <see cref="TypingPhase.Rule"/> outside recursion, else the step,
    /// levels and final of rung 4's typings (the template is the reference's never-compiled copy).</summary>
    public IEnumerable<QueryContext> ContextsOf(Clause clause)
    {
        ArgumentNullException.ThrowIfNull(clause);
        RecursiveComponent? component = Unfolded(clause.Predicate);
        if (component is null)
        {
            yield return new QueryContext(clause, TypingPhase.Rule, 0, null);
            yield break;
        }

        var seen = new HashSet<QueryContext>();
        foreach (RuleTyping typing in types.TypingsOf(clause))
        {
            if (typing.Phase != TypingPhase.Template && seen.Add(new QueryContext(clause, typing.Phase, typing.Level, typing.Reader)))
            {
                yield return new QueryContext(clause, typing.Phase, typing.Level, typing.Reader);
            }
        }
    }

    /// <summary>The query of a clause in a phase, compiled by itself (no rule is nil-checked as a single rule).</summary>
    public RuleQuery Rule(QueryContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!cache.TryGetValue(context, out RuleQuery? query))
        {
            query = Compile(context, mustNotBeNil: false);
            cache[context] = query;
        }

        return query;
    }

    /// <summary>
    /// A predicate compiled as a whole (<c>PredicateSql</c> without printing): its rules in order, a single rule must not
    /// be nil, several rules must not be distinct, not all may be nil. Null when it compiles; else the first error.
    /// </summary>
    public LogicaCompileException? PredicateError(string predicate, TypingPhase phase = TypingPhase.Rule, int level = 0)
    {
        List<Clause> rules = rulesOf.GetValueOrDefault(predicate) ?? [];
        if (rules.Count == 0)
        {
            return new LogicaCompileException($"No rules are defining {predicate}, but compilation was requested.", default);
        }

        if (rules.Count == 1)
        {
            return Compile(new QueryContext(rules[0], phase, level, null), mustNotBeNil: true).Error;
        }

        bool any = false;
        foreach (Clause rule in rules)
        {
            if (rule.IsDistinct)
            {
                return new LogicaCompileException(
                    "For distinct denoted predicates multiple rules are not currently supported. Consider taking union of bodies "
                    + "manually, if that was what you intended.",
                    rule.FullText);
            }

            RuleQuery query = Rule(new QueryContext(rule, phase, level, null));
            if (query.Error is not null)
            {
                return query.Error;
            }

            any |= !query.IsNil;
        }

        return any ? null : new LogicaCompileException($"All disjuncts are nil for predicate {predicate}.", rules[^1].FullText);
    }

    /// <summary>
    /// A predicate compiled as a function (<c>FunctionSql</c>): one rule, every argument named and bound to the variable
    /// of its name, which the rule's other parts may use; after injection and elimination nothing but the value is
    /// left. Its value's variables are the parameters.
    /// </summary>
    public FunctionQuery Function(string predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        List<Clause> rules = rulesOf.GetValueOrDefault(predicate) ?? [];
        if (rules.Count == 0)
        {
            return new FunctionQuery([], [], null, new LogicaCompileException($"No rules are defining {predicate}, but compilation was requested.", default));
        }

        if (rules.Count > 1)
        {
            return new FunctionQuery([], [], null, new LogicaCompileException(
                $"Predicate {predicate} is defined by more than 1 rule and can not be compiled into a function.", rules[0].FullText));
        }

        Clause clause = rules[0];
        var context = new QueryContext(clause, TypingPhase.Rule, 0, null);
        try
        {
            Structure s = Extract(Extraction.Instantiate(clause, Typing(context), context), null, context);
            var parameters = new List<string>();
            var keys = new List<string>();
            var variables = new HashSet<DVar>(ReferenceEqualityComparer.Instance);
            foreach (var (field, term) in s.Select)
            {
                if (field == FieldKey.LogicaValue)
                {
                    continue;
                }

                // TurnPositionalIntoNamed: a position is named after the variable standing there.
                if (term is not DVarRef reference || (!field.IsIndex && reference.Variable.Name != field.Name))
                {
                    throw new LogicaCompileException(
                        field.IsIndex
                            ? $"Predicate {predicate} must have all aruments named for compilation as a function."
                            : $"Predicate {predicate} must not rename arguments for compilation as a function.",
                        clause.FullText);
                }

                parameters.Add(reference.Variable.Name);
                keys.Add(field.IsIndex ? "col" + field.Index.ToString(System.Globalization.CultureInfo.InvariantCulture) : field.Name);
                variables.Add(reference.Variable);
            }

            s.Parameters = variables;
            Inject(s);
            s.Eliminate(assertFull: true, unfoldRecords: true);
            s.UnificationsToConstraints();
            RuleQuery query = Close(s, null);
            if (query.Error is not null)
            {
                return new FunctionQuery([], [], null, query.Error);
            }

            if (s.Tables.Count > 0 || s.Unnestings.Count > 0 || s.Constraints.Count > 0)
            {
                throw new LogicaCompileException(
                    $"Predicate {predicate} is not a simple function, but compilation as function was requested.", clause.FullText);
            }

            SelectColumn? value = query.Query!.Select.FirstOrDefault(static c => c.Field == FieldKey.LogicaValue);
            return value is null
                ? throw new LogicaCompileException($"Predicate {predicate} does not have a value, but compilation as function was requested.", clause.FullText)
                : new FunctionQuery([.. parameters], [.. keys], value.Term, null);
        }
        catch (LogicaCompileException e)
        {
            return new FunctionQuery([], [], null, e);
        }
    }

    private RecursiveComponent? Unfolded(string predicate) =>
        model.RecursionOf(predicate) is { IsUnfolded: true, Socratic: false } component ? component : null;

    private RuleTyping? Typing(QueryContext context)
    {
        if (!types.IsTyped)
        {
            return null;
        }

        foreach (RuleTyping typing in types.TypingsOf(context.Clause))
        {
            if (typing.Phase == context.Phase && typing.Level == context.Level && string.Equals(typing.Reader, context.Reader, StringComparison.Ordinal))
            {
                return typing;
            }
        }

        return null;
    }

    private bool InstanceIsNil(string predicate, TypingPhase phase, int level, string? reader) =>
        (rulesOf.GetValueOrDefault(predicate) ?? []).Any(clause => types.TypingsOf(clause).Any(t =>
            t.Phase == phase && t.Level == level && string.Equals(t.Reader, reader, StringComparison.Ordinal) && t.InstanceIsNil));

    // What an atom of predicate p reads, in the phase of the clause it occurs in (report 09 §11.5).
    private DTable Resolve(string predicate, QueryContext context)
    {
        if (predicate == "nil")
        {
            return new DTable(predicate, NilRelation.Instance);
        }

        RecursiveComponent? own = context.Phase == TypingPhase.Rule ? null : Unfolded(context.Clause.Predicate);
        if (own is not null && own.Members.Contains(predicate))
        {
            string reader = context.Reader ?? context.Clause.Predicate;

            // A vertical recursion's helpers are members like the others (the reference's C_recursive_head; rung 4 types
            // them so).
            bool helper = !own.Order.Contains(predicate) && own.Style is not (RecursionStyle.Vertical or RecursionStyle.Fixpoint);
            if (helper)
            {
                return InstanceIsNil(predicate, context.Phase, context.Level, reader)
                    ? new DTable(predicate, NilRelation.Instance)
                    : new DTable(predicate, new HelperRelation(predicate, context.Phase, context.Level));
            }

            switch (context.Phase)
            {
                case TypingPhase.Step:
                case TypingPhase.Final when own.Style == RecursionStyle.Fixpoint:
                    // The least fixpoint (F1): a member is read from the component's recursive CTE, its helpers too.
                    return new DTable(predicate, new StateRelation(predicate));
                case TypingPhase.Final when own.Style == RecursionStyle.Diamond:
                    return own.Order.IndexOf(predicate) < own.Order.IndexOf(reader)
                        ? Final(predicate)
                        : new DTable(predicate, new StateRelation(predicate));
                case TypingPhase.Level when own.Style == RecursionStyle.Vertical && predicate != own.Representative:
                    // Vertical: only the representative is levelled; the other members are computed inside each level
                    // from the representative's level below (the reference's C_recursive_head copies, report 02 §3.2).
                    return SameLevel(predicate, context.Level);
                case TypingPhase.Level:
                    return Below(predicate, context.Level);
                case TypingPhase.Final when own.Style == RecursionStyle.Vertical && reader != own.Representative:
                    // C := C_recursive_head(P_recursive: P): another member's final reads the finals.
                    return Final(predicate);
                case TypingPhase.Final when own.Style == RecursionStyle.Vertical && predicate != own.Representative:
                    return SameLevel(predicate, Levels(own) - 1);
                case TypingPhase.Final:
                    return Below(predicate, Levels(own) - 1);
                default:
                    return new DTable(predicate, new PredicateRelation(predicate + "_RZero"));
            }
        }

        if (Unfolded(predicate) is not null)
        {
            return Final(predicate);
        }

        if (rulesOf.TryGetValue(predicate, out List<Clause>? rules) && Injectable(predicate, rules))
        {
            return new DTable(predicate, new PredicateRelation(predicate)) { Context = new QueryContext(rules[0], TypingPhase.Rule, 0, null) };
        }

        // A predicate without rules that names a DuckDB table function or table macro reads it (U2).
        if (rules is null && model.DuckDbTable(predicate) is { } function)
        {
            return new DTable(predicate, new TableFunctionRelation(function.Name)) { Function = function };
        }

        return new DTable(predicate, new PredicateRelation(predicate));
    }

    // The level below level i of a member of flat recursion: nil under level 0 and where that level is proven empty.
    private DTable Below(string member, int level) =>
        level == 0 || InstanceIsNil(member, TypingPhase.Level, level - 1, null)
            ? new DTable(member, NilRelation.Instance)
            : new DTable(member, new LevelRelation(member, level - 1));

    // A member other than the representative of a vertical recursion at level i, nil where it is proven empty.
    private DTable SameLevel(string member, int level) =>
        InstanceIsNil(member, TypingPhase.Level, level, null)
            ? new DTable(member, NilRelation.Instance)
            : new DTable(member, new LevelRelation(member, level));

    private static int Levels(RecursiveComponent component) =>
        component.Style == RecursionStyle.Iterative ? (int)component.Ignition!.Value : (int)component.Depth + 1;

    // A member's final: injected by the usual rule in the diamond style; the flat styles ground it.
    private DTable Final(string member)
    {
        RecursiveComponent component = Unfolded(member)!;
        List<Clause> rules = rulesOf[member];
        return component.Style == RecursionStyle.Diamond && Injectable(member, rules)
            ? new DTable(member, new FinalRelation(member)) { Context = new QueryContext(rules[0], TypingPhase.Final, 0, null) }
            : new DTable(member, new FinalRelation(member));
    }

    // Whether a call is a function (U2): a lowercase name that is neither a function nor a predicate is an error, where
    // a capitalized one is the value of an external table.
    private bool IsFunction(string name) =>
        model.IsFunction(name) || (model.IsUnknownFunction(name)
            ? throw new LogicaCompileException(
                $"Function {name} is neither one of Logica's nor one of DuckDB's (a lowercase name is DuckDB's: see duckdb_functions()).", default)
            : false);

    // Injection: exactly one rule, not distinct, none of @OrderBy, @Limit, @Ground, @NoInject, @With.
    private bool Injectable(string predicate, List<Clause> rules) =>
        rules.Count == 1 && !rules[0].IsDistinct && model.Annotations.OkInjection(predicate);

    private Structure Extract(DRule rule, Structure? outer, QueryContext context) =>
        Extraction.Extract(rule, outer, IsFunction, p =>
        {
            DTable table = Resolve(p, context);
            table.ReadIn = context;
            return table;
        });

    // The signature a relation has where it is read (the reference's predicate_signatures of the machinery's names): a
    // step reads the portal, which TypeRepr made a copy of the final; a diamond's final reads the step.
    private Signature? SignatureOf(RelationRef relation, QueryContext readIn)
    {
        string reader = readIn.Reader ?? readIn.Clause.Predicate;
        return relation switch
        {
            NilRelation => null,
            PredicateRelation p => types.PublishedCells.GetValueOrDefault(p.Predicate) ?? Builtins.Table.GetValueOrDefault(p.Predicate)
                ?? (model.DuckDbFunction(p.Predicate) is { } duckDb ? Builtins.OfDuckDb(duckDb) : null),
            TableFunctionRelation t => model.DuckDbFunction(t.Function) is { } scalar ? Builtins.OfDuckDb(scalar) : null,
            StateRelation s when readIn.Phase == TypingPhase.Final => types.InstanceCells.GetValueOrDefault(new InstanceKey(s.Member, TypingPhase.Step, 0, null)),
            StateRelation s => types.PublishedCells.GetValueOrDefault(s.Member),
            FinalRelation f => types.PublishedCells.GetValueOrDefault(f.Member),
            LevelRelation l => types.InstanceCells.GetValueOrDefault(new InstanceKey(l.Member, TypingPhase.Level, l.Level, null)),
            HelperRelation h => types.InstanceCells.GetValueOrDefault(new InstanceKey(h.Helper, h.Phase, h.Level, reader)),
            _ => null,
        };
    }

    private static LogicaType? Remembered(DTerm term) =>
        term.Remembered ?? term switch
        {
            DNode { Typing: { } typing, ShapeNode: >= 0 } n => typing.TypeOfNode(n.ShapeNode),
            DVarRef { Typing: { } typing, ShapeNode: >= 0 } v => typing.TypeOfNode(v.ShapeNode),
            _ => null,
        };

    // The second type pass (TypeInferenceForStructure), for a typed program.
    private StructureTypes? Typecheck(Structure s, QueryContext context) =>
        !types.IsTyped
            ? null
            : StructureTyping.Infer(
                s,
                t => SignatureOf(t.Relation, t.ReadIn ?? context),
                (name, readIn) => SignatureOf(Resolve(name, readIn).Relation, readIn),
                Remembered,
                context);

    // SingleRuleSql up to printing.
    private RuleQuery Compile(QueryContext context, bool mustNotBeNil)
    {
        string stage = "extract";
        try
        {
            Structure s = Extract(Extraction.Instantiate(context.Clause, Typing(context), context), null, context);
            stage = "inject";
            Inject(s);
            stage = "eliminate";
            s.Eliminate(assertFull: true, unfoldRecords: true);
            s.UnificationsToConstraints();
            stage = "types";
            StructureTypes? structureTypes = Typecheck(s, context);
            if (s.Tables.Any(static t => t.Relation is NilRelation))
            {
                if (mustNotBeNil)
                {
                    throw new LogicaCompileException(
                        $"Single rule is nil for predicate {s.Predicate}. Recursion unfolding failed.", context.Clause.FullText);
                }

                return new RuleQuery(null, true, null, null);
            }

            stage = "sql";
            return Close(s, structureTypes);
        }
        catch (LogicaCompileException e)
        {
            return new RuleQuery(null, false, e, stage);
        }
    }

    // TranslateRule(combine, vocabulary, is_combine=True): the same passes on the decorated combine, inside the
    // vocabulary of the structure it is printed from.
    private RuleQuery CompileCombine(DCombine combine, Structure outer)
    {
        QueryContext context = combine.Context;
        string stage = "extract";
        int depth = 0;
        for (Structure? s0 = outer; s0 is not null; s0 = s0.Outer)
        {
            depth++;
        }

        if (depth > CombineDepthLimit)
        {
            // The reference runs into Python's recursion limit and reports it as a rule that is too deep.
            return new RuleQuery(null, false, TooDeep(outer.FullText), stage);
        }

        try
        {
            Structure s = Extract(Extraction.Decorate(combine), outer, context);
            stage = "inject";
            Inject(s);
            stage = "eliminate";
            s.Eliminate(assertFull: true, unfoldRecords: true);
            s.UnificationsToConstraints();
            stage = "types";
            StructureTypes? structureTypes = Typecheck(s, context);
            if (s.Tables.Any(static t => t.Relation is NilRelation))
            {
                return new RuleQuery(null, true, null, null);
            }

            stage = "sql";
            return Close(s, structureTypes);
        }
        catch (LogicaCompileException e)
        {
            return new RuleQuery(null, false, e, stage);
        }
    }

    // RunInjections: passes until the tables do not change; an injected table is replaced by the callee's tables, its
    // columns by unifications with the callee's select.
    private void Inject(Structure s)
    {
        for (int iteration = 1; ; iteration++)
        {
            if (iteration > InjectionLimit)
            {
                throw TooDeep(s.FullText);
            }

            var newTables = new List<DTable>();
            bool changed = false;
            foreach (DTable table in s.Tables.ToList())
            {
                if (table.Context is not { } calleeContext)
                {
                    newTables.Add(table);
                    continue;
                }

                changed = true;
                Structure callee = Extract(Extraction.Instantiate(calleeContext.Clause, Typing(calleeContext), calleeContext), null, calleeContext);
                callee.Eliminate(assertFull: false, unfoldRecords: false);
                newTables.AddRange(callee.Tables);

                // InjectStructure.
                s.Columns.AddRange(callee.Columns);
                s.Unifications.AddRange(callee.Unifications);
                s.Unnestings.AddRange(callee.Unnestings);
                s.Constraints.AddRange(callee.Constraints);
                foreach (var (variable, log) in callee.SynonymLog)
                {
                    s.SynonymLog[variable] = log;
                }

                var columns = new List<DColumn>(s.Columns.Count);
                foreach (DColumn column in s.Columns)
                {
                    if (!ReferenceEquals(column.Table, table))
                    {
                        columns.Add(column);
                        continue;
                    }

                    DTerm variable = DVarRef.Plain(column.Variable);
                    if (!column.Except.IsEmpty)
                    {
                        // ..r after other fields: the callee's head without them. A head with its own ..rest has no
                        // field list to leave them out of.
                        if (SelectOf(callee, FieldKey.Rest) is not null)
                        {
                            throw new LogicaCompileException(
                                $"Predicate {table.Predicate} is read with ..rest after other fields and has ..rest in its head, so it cannot be injected; annotate it with @NoInject.",
                                s.FullText);
                        }

                        var fields = callee.Select
                            .Where(f => !RuleInference.Excepted(column.Except, f.Key))
                            .OrderBy(static f => f.Key, FieldKeyOrder.Instance)
                            .ToImmutableArray();
                        s.Unifications.Add(new DUnification(variable, new DNode { Kind = DKind.Record, Arguments = fields }));
                    }
                    else if (SelectOf(callee, column.Field) is { } value)
                    {
                        s.Unifications.Add(new DUnification(variable, value));
                    }
                    else if (SelectOf(callee, FieldKey.Rest) is { } rest)
                    {
                        s.Unifications.Add(new DUnification(variable, new DNode { Kind = DKind.Subscript, Field = column.Field, Child = rest }));
                    }
                    else if (column.Field == FieldKey.Rest)
                    {
                        var fields = callee.Select.OrderBy(static f => f.Key, FieldKeyOrder.Instance).ToImmutableArray();
                        s.Unifications.Add(new DUnification(variable, new DNode { Kind = DKind.Record, Arguments = fields }));
                    }
                    else
                    {
                        throw new LogicaCompileException(
                            $"Predicate {table.Predicate} does not have an argument {column.Field}, but this rule tries to access it. ",
                            s.FullText);
                    }
                }

                s.Columns = columns;
            }

            if (!changed)
            {
                return;
            }

            s.Tables = newTables;
        }
    }

    private static DTerm? SelectOf(Structure s, FieldKey field)
    {
        foreach (var (key, value) in s.Select)
        {
            if (key == field)
            {
                return value;
            }
        }

        return null;
    }

    // The structure as a query: variables to the positions of their columns and unnestings; the combines compiled in
    // the order the printer reaches them (select, unnestings, constraints), the first error of one being the rule's.
    private RuleQuery Close(Structure s, StructureTypes? structureTypes)
    {
        LogicaCompileException? error = null;
        QueryTerm Term(DTerm term, bool compileCombines) =>
            Untyped(term, compileCombines) with { Type = structureTypes?.Of(term) };

        QueryTerm Untyped(DTerm term, bool compileCombines) =>
            term switch
            {
                DVarRef v => Variable(s, v.Variable),
                DNode n => n.Kind switch
                {
                    DKind.Number => new QueryLiteral("num", n.Name),
                    DKind.String => new QueryLiteral("str", n.Name),
                    DKind.Bool => new QueryLiteral("bool", n.BoolValue ? "true" : "false"),
                    DKind.Null => new QueryLiteral("null", "1"),
                    DKind.PredicateLiteral => new QueryLiteral("pred", n.Name),
                    DKind.List => new QueryList([.. n.Elements.Select(e => Term(e, compileCombines))]) { Text = n.Heritage.Text },
                    DKind.Call => new QueryCall(n.Name, [.. n.Arguments.Select(a => new KeyValuePair<FieldKey, QueryTerm>(a.Key, Term(a.Value, compileCombines)))]),
                    DKind.Record => new QueryRecord([.. n.Arguments.Select(a => new KeyValuePair<FieldKey, QueryTerm>(a.Key, Term(a.Value, compileCombines)))]),
                    DKind.Subscript => new QueryField(Term(n.Child!, compileCombines), n.Field),
                    DKind.If => new QueryIf(
                        [.. n.Branches.Select(b => new KeyValuePair<QueryTerm, QueryTerm>(Term(b.Key, compileCombines), Term(b.Value, compileCombines)))],
                        Term(n.Child!, compileCombines)),
                    DKind.Combine => Subquery(n.Combine!, compileCombines),
                    _ => throw new InvalidOperationException($"Unexpected node {n.Kind}."),
                },
                _ => throw new InvalidOperationException($"Unexpected term {term.GetType().Name}."),
            };

        QuerySubquery Subquery(DCombine combine, bool compile)
        {
            if (!compile)
            {
                return new QuerySubquery(null, combine.Kind == CombineKind.Negation);
            }

            RuleQuery query = CompileCombine(structureTypes is null ? combine : Remember(combine, structureTypes), s);
            if (query.Error is not null)
            {
                error ??= query.Error;
            }

            return new QuerySubquery(query, combine.Kind == CombineKind.Negation);
        }

        var tables = s.Tables.Select(t => new QueryTable(
            t.Relation,
            [.. s.Columns.Where(c => ReferenceEquals(c.Table, t)).Select(static c => c.Field)])
        {
            Inputs = [.. t.Inputs.Select(i => new KeyValuePair<FieldKey, QueryTerm>(i.Key, Term(i.Value, true)))],
        }).ToImmutableArray();
        var select = s.Select.Select(f => new SelectColumn(f.Key, Term(f.Value, true), s.Aggregated.Contains(f.Key))).ToImmutableArray();
        var unnestings = s.Unnestings.Select(u => Term(u.Value, true)).ToImmutableArray();
        var constraints = s.Constraints.Select(c => Term(c, c is not DNode { Kind: DKind.Call, Name: "~" })).ToImmutableArray();
        var query = new ConjunctiveQuery(s.Predicate, s.Distinct, tables, unnestings, constraints, select);
        if (error is not null)
        {
            return new RuleQuery(query, false, error, "combine");
        }

        try
        {
            SortUnnestings(s);
        }
        catch (LogicaCompileException e)
        {
            return new RuleQuery(query, false, e, "sql");
        }

        return new RuleQuery(query, false, null, null);
    }

    // The types the enclosing structure's pass gave the nodes of a combine travel with them into its own pass.
    private static DCombine Remember(DCombine combine, StructureTypes types)
    {
        DTerm Term(DTerm term) =>
            term switch
            {
                DVarRef v => v with { Remembered = types.Of(v) ?? v.Remembered },
                DNode n => n with
                {
                    Remembered = types.Of(n) ?? n.Remembered,
                    Arguments = [.. n.Arguments.Select(a => DNode.Arg(a.Key, Term(a.Value)))],
                    Elements = [.. n.Elements.Select(Term)],
                    Child = n.Child is null ? null : Term(n.Child),
                    Branches = [.. n.Branches.Select(b => new KeyValuePair<DTerm, DTerm>(Term(b.Key), Term(b.Value)))],
                    Combine = n.Combine is null ? null : Remember(n.Combine, types),
                },
                _ => term,
            };

        DGoal Goal(DGoal goal) =>
            goal switch
            {
                DAtom atom => new DAtom(atom.Predicate, [.. atom.Arguments.Select(a => DNode.Arg(a.Key, Term(a.Value)))], atom.Excepts) { CallHeritage = atom.CallHeritage },
                DUnify unify => new DUnify(Term(unify.Left), Term(unify.Right)),
                DInclusion inclusion => new DInclusion(Term(inclusion.Element), Term(inclusion.List)),
                DAnd and => new DAnd([.. and.Goals.Select(Goal)]),
                DOr or => new DOr([.. or.Goals.Select(Goal)]),
                _ => goal,
            };

        return combine.With((DNode)Term(combine.Aggregation), [.. combine.Body.Select(Goal)]);
    }

    private static QueryTerm Variable(Structure s, DVar variable)
    {
        int up = 0;
        for (Structure? scope = s; scope is not null; scope = scope.Outer, up++)
        {
            if (scope.ColumnOf(variable) is { } column)
            {
                if (column.Table is null)
                {
                    int index = scope.Unnestings.FindIndex(u => ReferenceEquals(u.Key, variable));
                    return new QueryUnnest(up, index);
                }

                return new QueryColumn(up, scope.Tables.IndexOf(column.Table), column.Field) { Except = column.Except };
            }
        }

        return new QueryVariable(variable.Name);
    }

    // SortUnnestings: an unnesting's list may use the elements of others; a cycle is an error.
    private static void SortUnnestings(Structure s)
    {
        var pending = new Dictionary<DVar, HashSet<DVar>>(ReferenceEqualityComparer.Instance);
        var unnested = new HashSet<DVar>(s.Unnestings.Select(static u => u.Key), ReferenceEqualityComparer.Instance);
        foreach (var (variable, list) in s.Unnestings)
        {
            HashSet<DVar> uses = Terms.Mentioned(list, true);
            uses.IntersectWith(unnested);
            pending[variable] = uses;
        }

        var done = new HashSet<DVar>(ReferenceEqualityComparer.Instance);
        while (pending.Count > 0)
        {
            DVar? next = pending.Where(p => p.Value.IsSubsetOf(done)).Select(static p => p.Key).FirstOrDefault();
            if (next is null)
            {
                throw new LogicaCompileException(
                    "There seem to be a circular dependency of In calls. This error might also come from injected sub-rules.",
                    s.FullText);
            }

            pending.Remove(next);
            done.Add(next);
        }
    }
}
