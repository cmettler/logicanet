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
// Ported to C# for Logicanet from compiler/universe.py (PredicateSql, CheckOrderByClause, OrderByClause, LimitClause,
// SubqueryTranslator.TranslateTable, TranslateWithedTable, TranslateTableAttachedToFile, PerformIterationClosure,
// UseFlagsAsParameters), compiler/dialect_libraries/recursion_library.py and common/concertina_lib.py (the loop);
// changed from the original.

using System.Collections.Immutable;
using System.Globalization;
using Logicanet.Compiler.Core;
using Logicanet.Compiler.Model;
using Logicanet.Compiler.Queries;
using Logicanet.Compiler.Types;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Algebra;

/// <summary>
/// Rung 6: the relations of a program as operators, its recursive components as <see cref="Fixpoint"/> nodes, and the
/// plan of a goal (report 10 §6). Built on demand and memoised, like rung 5.
/// </summary>
/// <remarks>
/// <para>A relation is what a <see cref="RelationRef"/> of rung 5 names: a predicate, the final of a recursive member,
/// a member's state in a loop, a level of flat recursion, a helper of a multi-body aggregation in a phase. Its body is
/// the union of its rules' conjunctive queries lowered to operators; where it is evaluated is its
/// <see cref="Placement"/>, a function of its rules and annotations alone (report 10 §2).</para>
/// <para>A plan follows the reference's compilation of a goal (<c>FormattedPredicateSql</c>): the goal's rules in
/// order, each printed in the reference's order (select, tables, unnestings, constraints), so that what a relation
/// reads is placed when first read and the first error is the reference's.</para>
/// </remarks>
public sealed class ProgramAlgebra
{
    private const int FlagRounds = 100;

    private readonly ProgramModel model;
    private readonly ProgramTypes types;
    private readonly Dictionary<string, List<Clause>> rulesOf = new(StringComparer.Ordinal);
    private readonly Dictionary<RelationRef, RelationNode> nodes = [];
    private readonly Dictionary<RecursiveComponent, Fixpoint> fixpoints = new(ReferenceEqualityComparer.Instance);
    private readonly bool referenceGroundOfMembers;

    /// <summary>The algebra of a program.</summary>
    public ProgramAlgebra(ProgramModel model, ProgramTypes types)
        : this(model, types, new ConjunctiveQueries(model, types))
    {
    }

    /// <summary>The algebra of a program whose queries are built already.</summary>
    public ProgramAlgebra(ProgramModel model, ProgramTypes types, ConjunctiveQueries queries)
        : this(model, types, queries, referenceGroundOfMembers: false)
    {
    }

    /// <summary>With <paramref name="referenceGroundOfMembers"/>, a user's <c>@Ground</c> on a member of a diamond is
    /// dropped as the reference drops it (R7), so that the correspondence test sees the reference's placement.</summary>
    internal ProgramAlgebra(ProgramModel model, ProgramTypes types, ConjunctiveQueries queries, bool referenceGroundOfMembers)
    {
        this.referenceGroundOfMembers = referenceGroundOfMembers;
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(queries);
        this.model = model;
        this.types = types;
        Queries = queries;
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

    /// <summary>Rung 5.</summary>
    public ConjunctiveQueries Queries { get; }

    /// <summary>What a predicate of the program is when it is read or asked for: the final of a visible member of a
    /// recursion the reference unfolds, else the predicate.</summary>
    public RelationRef RelationOf(string predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        return Unfolded(predicate) is { } component && component.Order.Contains(predicate)
            ? new FinalRelation(predicate)
            : new PredicateRelation(predicate);
    }

    /// <summary>The relation a reference names; null for <c>nil</c>.</summary>
    public RelationNode? Node(RelationRef relation)
    {
        ArgumentNullException.ThrowIfNull(relation);
        if (relation is NilRelation or TableFunctionRelation)
        {
            return null;
        }

        if (!nodes.TryGetValue(relation, out RelationNode? node))
        {
            node = Build(relation);
            nodes[relation] = node;
        }

        return node;
    }

    /// <summary>The loop of the recursive component a predicate belongs to; null outside unfolded recursion.</summary>
    public Fixpoint? FixpointOf(string predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        if (Unfolded(predicate) is not { } component || component.Style == RecursionStyle.Fixpoint)
        {
            // The least fixpoint (F1) is no loop: one recursive CTE (FixpointRelation).
            return null;
        }

        if (!fixpoints.TryGetValue(component, out Fixpoint? fixpoint))
        {
            fixpoint = BuildFixpoint(component);
            fixpoints[component] = fixpoint;
        }

        return fixpoint;
    }

    /// <summary>The plan of a goal: what it needs, in an order that runs it, or the first error.</summary>
    public Plan Plan(string goal)
    {
        ArgumentNullException.ThrowIfNull(goal);
        return new Planner(this, goal).Run();
    }

    /// <summary>A text with the program's flags substituted, to their fixed point (<c>UseFlagsAsParameters</c>, applied
    /// to string literals and table names only: decision of 2026-12-14).</summary>
    public string Substitute(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!text.Contains("${", StringComparison.Ordinal))
        {
            return text;
        }

        string previous = string.Empty;
        for (int round = 1; !string.Equals(text, previous, StringComparison.Ordinal); round++)
        {
            if (round > FlagRounds)
            {
                throw new LogicaCompileException(
                    "You seem to have recursive flags. It is disallowed.",
                    new SourceSpan("Flags:\n" + string.Join('\n', model.Annotations.FlagValues.Select(f => $"--{f.Key}={FlagText(f.Value)}"))));
            }

            previous = text;
            foreach (var (flag, value) in model.Annotations.FlagValues)
            {
                text = text.Replace("${" + flag + "}", FlagText(value), StringComparison.Ordinal);
            }
        }

        return text;
    }

    private static string FlagText(AnnotationValue value) =>
        value switch
        {
            StringValue s => s.Value,
            IntegerValue i => i.Value.ToString(CultureInfo.InvariantCulture),
            FloatValue f => f.Value.ToString("R", CultureInfo.InvariantCulture),
            BoolValue b => b.Value ? "True" : "False",
            _ => value.ToString() ?? string.Empty,
        };

    private RecursiveComponent? Unfolded(string predicate) =>
        model.RecursionOf(predicate) is { IsUnfolded: true, Socratic: false } component ? component : null;

    private List<Clause> ClausesOf(string predicate) => rulesOf.GetValueOrDefault(predicate) ?? [];

    // The instances of a predicate's clauses in a phase: for a helper, those of the member that reads it.
    private ImmutableArray<QueryContext> Contexts(string predicate, TypingPhase phase, int level, bool anyReader)
    {
        var contexts = ImmutableArray.CreateBuilder<QueryContext>();
        foreach (Clause clause in ClausesOf(predicate))
        {
            if (phase == TypingPhase.Rule)
            {
                contexts.Add(new QueryContext(clause, phase, 0, null));
                continue;
            }

            QueryContext? context = Queries.ContextsOf(clause).FirstOrDefault(c =>
                c.Phase == phase && (phase == TypingPhase.Final || c.Level == level) && (anyReader || c.Reader is null));
            if (context is not null)
            {
                contexts.Add(context);
            }
        }

        return contexts.ToImmutable();
    }

    // Level i of a member of flat recursion is proven empty (the reference's nil pass).
    private bool LevelIsNil(string member, int level) =>
        ClausesOf(member).Any(clause => types.TypingsOf(clause).Any(t =>
            t.Phase == TypingPhase.Level && t.Level == level && t.Reader is null && t.InstanceIsNil));

    private RelationNode Build(RelationRef relation) =>
        relation switch
        {
            PredicateRelation p => Ordinary(p),
            FinalRelation f when Unfolded(f.Member) is { Style: RecursionStyle.Fixpoint } component => FixpointFinal(f, component),
            FinalRelation f => Final(f),
            FixpointRelation f => FixpointNode(f),
            StateRelation s => Make(s, s.Member, Contexts(s.Member, TypingPhase.Step, 0, false), Placement.LoopState, false, null, null, null),
            LevelRelation l => Level(l),
            HelperRelation h => Make(h, h.Helper, Contexts(h.Helper, h.Phase, h.Level, true), Placement.Shared, false, null, null, null),
            SnapshotRelation s => Snapshot(s),
            ConvergedRelation c => new RelationNode(c, c.Main, [], [], [], null, Placement.LoopState, false, null, [], null, null, null, false),
            _ => throw new ArgumentException($"Unexpected relation {relation.Key}.", nameof(relation)),
        };

    // A predicate outside unfolded recursion (report 10 §2.1): stored with @Ground, a CTE by default or with @With,
    // inline with @NoWith, external without rules.
    private RelationNode Ordinary(PredicateRelation relation)
    {
        string p = relation.Predicate;
        List<Clause> clauses = ClausesOf(p);
        LogicaCompileException? setup = null;
        GroundSpec? ground = null;
        bool with = true;
        try
        {
            ground = model.Annotations.Ground(p);
            with = model.Annotations.With(p);
        }
        catch (LogicaCompileException e)
        {
            setup = e;
        }

        if (clauses.Count == 0)
        {
            var external = new StoredTable(Substitute(ground?.TableName ?? p), ground?.Overwrite ?? true, ground?.CopyToFile);
            return new RelationNode(relation, p, [], [], [], null, Placement.External, false, external, [], null, setup, setup, false);
        }

        Placement placement = ground is not null ? Placement.Stored : with ? Placement.Shared : Placement.Expanded;
        StoredTable? table = ground is null ? null : new StoredTable(Substitute(ground.TableName), ground.Overwrite, ground.CopyToFile);
        return Make(relation, p, Contexts(p, TypingPhase.Rule, 0, false), placement, Injectable(p, clauses), table, p, setup);
    }

    // The final of a member: in a diamond an ordinary predicate (injected, a CTE, or as its annotations say; a user's
    // @Ground stores it: R7 fixed); in the iterative style a table; else a CTE.
    private RelationNode Final(FinalRelation relation)
    {
        string m = relation.Member;
        RecursiveComponent component = Unfolded(m)!;
        List<Clause> clauses = ClausesOf(m);
        LogicaCompileException? setup = null;
        GroundSpec? ground = null;
        bool with = true;
        try
        {
            ground = model.Annotations.Ground(m);
            with = model.Annotations.With(m);
        }
        catch (LogicaCompileException e)
        {
            setup = e;
        }

        ImmutableArray<QueryContext> contexts = Contexts(m, TypingPhase.Final, 0, false);
        if (component.Style == RecursionStyle.Iterative)
        {
            StoredTable table = ground is null
                ? new StoredTable(Substitute(model.Annotations.Dataset + "." + m), true, null)
                : new StoredTable(Substitute(ground.TableName), ground.Overwrite, ground.CopyToFile);
            return Make(relation, m, contexts, Placement.Stored, false, table, m, setup);
        }

        if (referenceGroundOfMembers && component.Style == RecursionStyle.Diamond && ground is not null)
        {
            ground = null;
            with = !model.Annotations.ForceNoWith(m);
        }

        Placement placement = ground is not null ? Placement.Stored : with ? Placement.Shared : Placement.Expanded;
        StoredTable? stored = ground is null ? null : new StoredTable(Substitute(ground.TableName), ground.Overwrite, ground.CopyToFile);
        bool injectable = component.Style == RecursionStyle.Diamond && Injectable(m, clauses);
        return Make(relation, m, contexts, placement, injectable, stored, m, setup);
    }

    // The least fixpoint of a component (F1): every member's rules in its step phase, members read as their state, as
    // one recursive CTE. Its error is the first of a member's, in member order.
    private RelationNode FixpointNode(FixpointRelation relation)
    {
        RecursiveComponent component = Unfolded(relation.Main)!;
        var contexts = ImmutableArray.CreateBuilder<QueryContext>();
        var rules = ImmutableArray.CreateBuilder<RuleQuery>();
        var members = ImmutableArray.CreateBuilder<NativeMember>();
        LogicaCompileException? error = null;
        bool isTypeError = false;
        foreach (string member in component.Members)
        {
            ImmutableArray<QueryContext> own = Contexts(member, TypingPhase.Step, 0, true);
            ImmutableArray<RuleQuery> queries = [.. own.Select(Queries.Rule)];
            contexts.AddRange(own);
            rules.AddRange(queries);
            if (error is null)
            {
                (error, isTypeError) = RulesError(member, own, queries);
            }

            ImmutableArray<FieldKey> columns = queries.FirstOrDefault(static r => r.Query is not null)?.Query!.Select.Select(static c => c.Field).ToImmutableArray() ?? [];
            ImmutableArray<Operator> lowered = error is null
                ? [.. queries.Where(static r => !r.IsNil && r.Query is not null).Select(r => Lowering.Lower(r.Query!, Substitute))]
                : [];
            members.Add(new NativeMember(member, columns, lowered));
        }

        Operator? body = error is null ? new NativeFixpoint(relation.Main, members.ToImmutable()) : null;
        return new RelationNode(relation, relation.Main, contexts.ToImmutable(), rules.ToImmutable(), [], body, Placement.Shared, false, null, [], null, null, error, isTypeError);
    }

    // A member's final in the least fixpoint: its rows of the component's CTE, then its @OrderBy and @Limit.
    private RelationNode FixpointFinal(FinalRelation relation, RecursiveComponent component)
    {
        string m = relation.Member;
        RelationNode fixpoint = Node(new FixpointRelation(component.Main))!;
        ImmutableArray<FieldKey> columns = fixpoint.Body is NativeFixpoint native
            ? native.Members.First(n => n.Member == m).Columns
            : [];
        ImmutableArray<string> orderBy = [];
        long? limit = null;
        LogicaCompileException? before = null;
        try
        {
            orderBy = [.. (model.Annotations.OrderBy(m) ?? []).Select(OrderText)];
            limit = model.Annotations.Limit(m);
            before = CheckOrderBy(m);
        }
        catch (LogicaCompileException e)
        {
            before = e;
        }

        Operator rows = new MemberRows(new Read(new FixpointRelation(component.Main), []), m, columns);
        Operator body = orderBy.Length > 0 || limit is not null ? new OrderLimit(rows, OrderKeys(orderBy), limit) : rows;
        LogicaCompileException? error = before ?? fixpoint.Error;
        return new RelationNode(relation, m, [], [], columns, error is null ? body : null, Placement.Shared, false, null, orderBy, limit, before, error, before is null && fixpoint.IsTypeError);
    }

    // A level of flat recursion: a step of the loop in the iterative style, a CTE when unrolled. Every level inherits
    // the member's @OrderBy and @Limit (report 10 §5.2, kept: decision D2).
    private RelationNode Level(LevelRelation relation)
    {
        RecursiveComponent component = Unfolded(relation.Member)!;
        Placement placement = component.Style == RecursionStyle.Iterative ? Placement.LoopState : Placement.Shared;
        return Make(
            relation,
            relation.Member,
            Contexts(relation.Member, TypingPhase.Level, relation.Level, false),
            placement,
            false,
            null,
            relation.Member,
            null);
    }

    // X_before(..r) :- X(..r): a copy of the state.
    private RelationNode Snapshot(SnapshotRelation relation)
    {
        ImmutableArray<FieldKey> columns = Node(new StateRelation(relation.Member))!.Columns;
        var body = new Project(
            new Read(new StateRelation(relation.Member), columns),
            [.. columns.Select(static c => new SelectColumn(c, new QueryColumn(0, 0, c), false))]);
        return new RelationNode(relation, relation.Member, [], [], columns, body, Placement.LoopState, false, null, [], null, null, null, false);
    }

    // Injection: exactly one rule, not distinct, none of @OrderBy, @Limit, @Ground, @NoInject, @With.
    private bool Injectable(string predicate, List<Clause> clauses)
    {
        try
        {
            return clauses.Count == 1 && !clauses[0].IsDistinct && model.Annotations.OkInjection(predicate);
        }
        catch (LogicaCompileException)
        {
            return false;
        }
    }

    // PredicateSql of a relation, without what it reads: the @OrderBy check, then the rules.
    private RelationNode Make(
        RelationRef relation,
        string predicate,
        ImmutableArray<QueryContext> contexts,
        Placement placement,
        bool injectable,
        StoredTable? table,
        string? annotated,
        LogicaCompileException? setup)
    {
        ImmutableArray<RuleQuery> rules = [.. contexts.Select(Queries.Rule)];
        ImmutableArray<string> orderBy = [];
        long? limit = null;
        LogicaCompileException? before = setup;
        if (annotated is not null)
        {
            try
            {
                orderBy = [.. (model.Annotations.OrderBy(annotated) ?? []).Select(OrderText)];
                limit = model.Annotations.Limit(annotated);
                before ??= CheckOrderBy(annotated);
            }
            catch (LogicaCompileException e)
            {
                before ??= e;
            }
        }

        LogicaCompileException? error = before;
        bool isTypeError = false;
        if (error is null)
        {
            (error, isTypeError) = RulesError(predicate, contexts, rules);
        }

        ImmutableArray<FieldKey> columns = rules.FirstOrDefault(static r => r.Query is not null)?.Query!.Select.Select(static c => c.Field).ToImmutableArray() ?? [];
        Operator? body = null;
        if (error is null)
        {
            try
            {
                body = Body(rules, orderBy, limit);
            }
            catch (LogicaCompileException e)
            {
                error = e;
            }
        }

        return new RelationNode(relation, predicate, contexts, rules, columns, body, placement, injectable, table, orderBy, limit, before, error, isTypeError);
    }

    private static string OrderText(AnnotationValue value) =>
        value switch
        {
            StringValue s => s.Value,
            _ => value.ToString() ?? string.Empty,
        };

    // CheckOrderByClause: with a signature, every column @OrderBy names must exist. A direction is skipped in any case
    // (R13 fixed); the lacking columns are listed in the order written.
    private LogicaCompileException? CheckOrderBy(string predicate)
    {
        if (!types.IsTyped || !types.Signatures.TryGetValue(predicate, out PredicateSignature? signature)
            || model.Annotations.OrderBy(predicate) is not { } order)
        {
            return null;
        }

        var columns = new List<string>();
        foreach (string entry in order.Select(OrderText))
        {
            if (entry.Equals("desc", StringComparison.OrdinalIgnoreCase) || entry.Equals("asc", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string column = entry.Split(' ')[0];
            if (!columns.Contains(column, StringComparer.Ordinal))
            {
                columns.Add(column);
            }
        }

        var actual = signature.Fields.Select(static f => f.Key.IsIndex ? "col" + f.Key.Index.ToString(CultureInfo.InvariantCulture) : f.Key.Name)
            .ToHashSet(StringComparer.Ordinal);
        if (actual.Contains("*"))
        {
            return null;
        }

        var lacking = columns.Where(c => !actual.Contains(c)).ToList();
        return lacking.Count == 0
            ? null
            : new LogicaCompileException(
                $"Predicate {predicate} is ordered by columns {string.Join(", ", lacking)} which it lacks.",
                model.Annotations.Get("@OrderBy", predicate)!.Text);
    }

    // The errors PredicateSql raises from the rules themselves, in order.
    private static (LogicaCompileException? Error, bool IsTypeError) RulesError(
        string predicate, ImmutableArray<QueryContext> contexts, ImmutableArray<RuleQuery> rules)
    {
        if (contexts.Length == 0)
        {
            return (NoRules(predicate), false);
        }

        bool several = contexts.Length > 1;
        for (int i = 0; i < rules.Length; i++)
        {
            if (several && contexts[i].Clause.IsDistinct)
            {
                return (DistinctUnion(contexts[i].Clause), false);
            }

            if (rules[i].Error is { } error)
            {
                return (error, rules[i].Stage == "types");
            }
        }

        if (!several && rules[0].IsNil)
        {
            return (SingleNil(contexts[0].Clause), false);
        }

        return several && rules.All(static r => r.IsNil) ? (AllNil(predicate, contexts[^1].Clause), false) : (null, false);
    }

    internal static LogicaCompileException NoRules(string predicate) =>
        new LogicaCompileException($"No rules are defining {predicate}, but compilation was requested.", new SourceSpan(@"        ¯\_(ツ)_/¯"));

    internal static LogicaCompileException DistinctUnion(Clause clause) =>
        new LogicaCompileException(
            "For distinct denoted predicates multiple rules are not currently supported. Consider taking union of bodies "
            + "manually, if that was what you intended.",
            clause.FullText);

    internal static LogicaCompileException SingleNil(Clause clause) =>
        new LogicaCompileException($"Single rule is nil for predicate {clause.Predicate}. Recursion unfolding failed.", clause.FullText);

    internal static LogicaCompileException AllNil(string predicate, Clause last) =>
        new LogicaCompileException($"All disjuncts are nil for predicate {predicate}.", last.FullText);

    // The union of the rules that are not nil, then @OrderBy and @Limit.
    private Operator Body(ImmutableArray<RuleQuery> rules, ImmutableArray<string> orderBy, long? limit)
    {
        var inputs = rules.Where(static r => !r.IsNil && r.Query is not null).Select(r => Lowering.Lower(r.Query!, Substitute)).ToImmutableArray();
        Operator body = inputs.Length == 1 ? inputs[0] : new UnionAll(inputs);
        return orderBy.Length > 0 || limit is not null ? new OrderLimit(body, OrderKeys(orderBy), limit) : body;
    }

    // "col0 desc" or "col0", "DESC": a column and its direction.
    private static ImmutableArray<OrderKey> OrderKeys(ImmutableArray<string> orderBy)
    {
        var keys = new List<OrderKey>();
        foreach (string entry in orderBy)
        {
            bool direction = entry.Equals("desc", StringComparison.OrdinalIgnoreCase) || entry.Equals("asc", StringComparison.OrdinalIgnoreCase);
            if (direction && keys.Count > 0)
            {
                keys[^1] = keys[^1] with { Direction = entry };
                continue;
            }

            string[] parts = entry.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            keys.Add(new OrderKey(parts.Length > 0 ? parts[0] : entry, parts.Length > 1 ? string.Join(' ', parts[1..]) : null));
        }

        return [.. keys];
    }

    // The loop of a component (report 10 §5, §6.5).
    private Fixpoint BuildFixpoint(RecursiveComponent component)
    {
        ImmutableArray<string> members = component.Order;
        int cadence = (int)(component.StopCadence ?? 1);
        StopCondition stop = component.Stop is { } s ? new StopWhenNotEmpty(s)
            : component.Fixpoint ? new StopWhenConverged(members)
            : NoStop.Instance;
        switch (component.Style)
        {
            case RecursionStyle.Diamond:
            {
                var round = ImmutableArray.CreateBuilder<LoopStep>();
                if (component.Fixpoint)
                {
                    round.AddRange(members.Select(static m => new LoopStep(StepKind.Snapshot, m, 0, new SnapshotRelation(m), new SnapshotRelation(m), false)));
                }

                round.AddRange(members.Select(m =>
                    new LoopStep(StepKind.Step, m, 0, new StateRelation(m), new StateRelation(m), m == component.Stop)));
                if (component.Fixpoint)
                {
                    round.Add(new LoopStep(StepKind.Compare, component.Main, 0, new ConvergedRelation(component.Main), new ConvergedRelation(component.Main), true));
                }

                return new Fixpoint(component, members, [], round.ToImmutable(), component.Repetitions ?? component.Depth, stop, cadence);
            }

            case RecursionStyle.Iterative:
            {
                int ignition = (int)component.Ignition!.Value;
                var prelude = ImmutableArray.CreateBuilder<LoopStep>();
                for (int level = 0; level <= ignition - 4; level++)
                {
                    foreach (string m in members.Where(m => !LevelIsNil(m, level)))
                    {
                        prelude.Add(new LoopStep(StepKind.Level, m, level, new LevelRelation(m, level), new LevelRelation(m, level), m == component.Stop));
                    }
                }

                // The two halves: level g − 3 writes its own table (B), reading A; level g − 2 writes the table of level
                // g − 4 (A), reading B.
                var round = ImmutableArray.CreateBuilder<LoopStep>();
                round.AddRange(members.Select(m => new LoopStep(
                    StepKind.Level, m, ignition - 3, new LevelRelation(m, ignition - 3), new LevelRelation(m, ignition - 3), m == component.Stop)));
                round.AddRange(members.Select(m => new LoopStep(
                    StepKind.Level, m, ignition - 2, new LevelRelation(m, ignition - 2), new LevelRelation(m, ignition - 4), m == component.Stop)));
                return new Fixpoint(component, members, prelude.ToImmutable(), round.ToImmutable(), component.Repetitions ?? component.Depth, stop, 1);
            }

            default:
            {
                // Unrolled: the levels below the final, each a CTE of the statement that reads the recursion. Vertical:
                // the other members (helpers included) inside each level, before the representative, and once more
                // under its final.
                bool vertical = component.Style == RecursionStyle.Vertical;
                ImmutableArray<string> others = [.. component.Members.Where(m => m != component.Representative)];
                var prelude = ImmutableArray.CreateBuilder<LoopStep>();
                for (int level = 0; level <= component.Depth; level++)
                {
                    IEnumerable<string> levelled = !vertical ? members
                        : level == component.Depth ? others
                        : others.Append(component.Representative);
                    if (!vertical && level == component.Depth)
                    {
                        break;
                    }

                    foreach (string m in levelled.Where(m => !LevelIsNil(m, level)))
                    {
                        prelude.Add(new LoopStep(StepKind.Level, m, level, new LevelRelation(m, level), new LevelRelation(m, level), false));
                    }
                }

                return new Fixpoint(component, members, prelude.ToImmutable(), [], 0, NoStop.Instance, 1);
            }
        }
    }

    // The compilation of one goal.
    private sealed class Planner(ProgramAlgebra algebra, string goal)
    {
        private readonly Dictionary<string, Builder> statements = new(StringComparer.Ordinal);
        private readonly List<Builder> created = [];
        private readonly Stack<Builder> current = new();
        private readonly Stack<string> compiling = new();
        private readonly Dictionary<string, List<KeyValuePair<string, Placement>>> reads = new(StringComparer.Ordinal);
        private readonly HashSet<RelationNode> compiled = [];
        private readonly Dictionary<string, int> nil = new(StringComparer.Ordinal);
        private readonly List<Fixpoint> loops = [];
        private bool recording = true;

        public Plan Run()
        {
            LogicaCompileException? error = null;
            bool isTypeError = false;
            try
            {
                RelationNode node = algebra.Node(algebra.RelationOf(goal))!;
                if (node.Placement == Placement.External)
                {
                    throw new Failure(node.Error ?? NoRules(goal), false);
                }

                Builder statement = Begin(goal, StatementKind.Goal, node, null, null, node.Placement == Placement.Stored ? node.Table : null);
                if (algebra.model.Annotations.CompileAsUdf.Contains(goal, StringComparer.Ordinal))
                {
                    // A function (@CompileAsUdf, F(x) --> e): the reference prints its definition instead of a query
                    // (FunctionSql); it reads no table. Its definition is printed by rung 7.
                    if (node.Contexts.Length > 1)
                    {
                        throw new Failure(
                            new LogicaCompileException(
                                $"Predicate {goal} is defined by more than 1 rule and can not be compiled into a function.",
                                node.Contexts[0].Clause.FullText),
                            false);
                    }

                    return Finish(null, false);
                }

                current.Push(statement);
                Compile(node, goal);
                current.Pop();

                // The iteration closure: every step of a loop the goal reaches, until no new loop is reached (R10 fixed).
                for (int i = 0; i < loops.Count; i++)
                {
                    foreach (LoopStep step in loops[i].Round)
                    {
                        EnsureStep(loops[i], step);
                    }
                }
            }
            catch (Failure failure)
            {
                error = failure.Error;
                isTypeError = failure.IsTypeError;
            }
            catch (LogicaCompileException e)
            {
                error = e;
            }

            return Finish(error, isTypeError);
        }

        private Plan Finish(LogicaCompileException? error, bool isTypeError) =>
            new Plan(
                goal,
                error,
                isTypeError,
                Order(),
                [.. loops],
                reads.ToImmutableDictionary(static r => r.Key, static r => r.Value.ToImmutableArray(), StringComparer.Ordinal),
                nil.ToImmutableDictionary(StringComparer.Ordinal));

        private Builder Begin(string key, StatementKind kind, RelationNode? node, LoopStep? step, Fixpoint? loop, StoredTable? table)
        {
            var statement = new Builder(key, kind, node, step, loop, table);
            statements[key] = statement;
            created.Add(statement);
            return statement;
        }

        // PredicateSql of a relation: the check before the rules, then each rule printed, reading what it reads.
        private void Compile(RelationNode node, string key)
        {
            if (recording && !reads.ContainsKey(key))
            {
                reads[key] = [];
            }

            if (compiling.Contains(key))
            {
                // A relation that reads itself, outside unfolded recursion: the reference recurses until Python's limit.
                throw new Failure(ConjunctiveQueries.TooDeep(node.Contexts.Length > 0 ? node.Contexts[0].Clause.FullText : default), false);
            }

            compiling.Push(key);
            try
            {
                if (node.OrderError is { } before)
                {
                    throw new Failure(before, false);
                }

                if (node.Ref is FinalRelation final && algebra.Unfolded(final.Member) is { Style: RecursionStyle.Fixpoint } component)
                {
                    // A member of a least fixpoint (F1): its rows of the component's one recursive CTE.
                    if (node.Error is { } failed)
                    {
                        throw new Failure(failed, node.IsTypeError);
                    }

                    Reach(new FixpointRelation(component.Main));
                    return;
                }

                if (node.Ref is FixpointRelation)
                {
                    if (node.Error is { } failed)
                    {
                        throw new Failure(failed, node.IsTypeError);
                    }

                    for (int i = 0; i < node.Rules.Length; i++)
                    {
                        WalkRule(node.Rules[i], node.Contexts[i].Clause.FullText);
                    }

                    return;
                }

                if (node.Contexts.Length == 0)
                {
                    throw new Failure(NoRules(node.Predicate), false);
                }

                bool several = node.Contexts.Length > 1;
                int nils = 0;
                for (int i = 0; i < node.Rules.Length; i++)
                {
                    if (several && node.Contexts[i].Clause.IsDistinct)
                    {
                        throw new Failure(DistinctUnion(node.Contexts[i].Clause), false);
                    }

                    RuleQuery rule = node.Rules[i];
                    WalkRule(rule, node.Contexts[i].Clause.FullText);
                    if (rule.IsNil)
                    {
                        if (!several)
                        {
                            throw new Failure(SingleNil(node.Contexts[i].Clause), false);
                        }

                        nils++;
                    }
                }

                if (several && nils == node.Rules.Length)
                {
                    throw new Failure(AllNil(node.Predicate, node.Contexts[^1].Clause), false);
                }

                if (recording && nils > 0)
                {
                    nil[key] = nils;
                }
            }
            finally
            {
                compiling.Pop();
            }
        }

        // SingleRuleSql, then AsSql in the reference's order: the select list, the tables, the unnestings in dependency
        // order, the constraints. Errors of printing (a subquery, a list without a type) come where they are printed.
        private void WalkRule(RuleQuery rule, SourceSpan text)
        {
            if (rule.Error is { } error && rule.Stage is not ("combine" or "sql"))
            {
                throw new Failure(error, rule.Stage == "types");
            }

            if (rule.IsNil || rule.Query is not { } query)
            {
                return;
            }

            foreach (SelectColumn column in query.Select)
            {
                WalkTerm(column.Term, text);
            }

            foreach (QueryTable table in query.Tables)
            {
                Reach(table.Relation);
                foreach (var (_, input) in table.Inputs)
                {
                    WalkTerm(input, text);
                }
            }

            if (rule.Stage == "sql")
            {
                throw new Failure(rule.Error!, false);
            }

            foreach (int index in Lowering.UnnestOrder(query.Unnestings))
            {
                WalkTerm(query.Unnestings[index], text);
            }

            foreach (QueryTerm constraint in query.Constraints.Where(static c => !Lowering.IsHint(c)))
            {
                WalkTerm(constraint, text);
            }

            if (rule.Stage == "combine")
            {
                throw new Failure(rule.Error!, false);
            }
        }

        private void WalkTerm(QueryTerm term, SourceSpan text)
        {
            switch (term)
            {
                case QueryList list:
                    foreach (QueryTerm element in list.Elements)
                    {
                        WalkTerm(element, text);
                    }

                    // ListLiteral on a PostgreSQL-ish dialect: the element type is printed, so it must be known.
                    if (list.Type is not ListType { IsFullyDefined: true })
                    {
                        throw new Failure(
                            new LogicaCompileException(
                                $"Type is needed, but not determined for {list.Text}. Please give hints with ~ operator!", text),
                            false);
                    }

                    break;
                case QueryCall { Function: "SqlExpr" } call:
                    WalkSqlExpr(call, text);
                    break;
                case QueryCall call:
                    foreach (var argument in call.Arguments)
                    {
                        // An analytic function's partition and order lists are printed as columns
                        // (ListLiteralInternals), so their type is not needed.
                        if (Types.Builtins.IsAnalytic(call.Function) && argument.Value is QueryList columns
                            && (argument.Key == FieldKey.Of(1) || argument.Key == FieldKey.Of(2)))
                        {
                            foreach (QueryTerm element in columns.Elements)
                            {
                                WalkTerm(element, text);
                            }

                            continue;
                        }

                        WalkTerm(argument.Value, text);
                    }

                    break;
                case QueryRecord record:
                    foreach (var field in record.Fields)
                    {
                        WalkTerm(field.Value, text);
                    }

                    break;
                case QueryField field:
                    WalkTerm(field.Record, text);
                    break;
                case QueryIf conditional:
                    foreach (var branch in conditional.Branches)
                    {
                        WalkTerm(branch.Key, text);
                        WalkTerm(branch.Value, text);
                    }

                    WalkTerm(conditional.Otherwise, text);
                    break;
                case QuerySubquery { Query: { } subquery }:
                    WalkRule(subquery, text);
                    break;
            }
        }

        // GenericSqlExpression: SqlExpr(template, {args}) prints the template with the arguments' SQL; only the record
        // of arguments is printed otherwise. The messages show the reference's rendering of string literals.
        private void WalkSqlExpr(QueryCall call, SourceSpan text)
        {
            var keys = call.Arguments.Select(static a => a.Key).ToList();
            if (keys.Count != 2 || !keys.Contains(FieldKey.Of(0)) || !keys.Contains(FieldKey.Of(1)))
            {
                string got = "{" + string.Join(", ", call.Arguments.Select(static a =>
                    (a.Key.IsIndex ? a.Key.Index.ToString(CultureInfo.InvariantCulture) : PythonRepr(a.Key.Name)) + ": " + PythonRepr(Rendered(a.Value)))) + "}";
                throw new Failure(new LogicaCompileException($"SqlExpr must have 2 positional arguments, got: {got}", text), false);
            }

            QueryTerm template = call.Arguments.First(static a => a.Key == FieldKey.Of(0)).Value;
            QueryTerm arguments = call.Arguments.First(static a => a.Key == FieldKey.Of(1)).Value;
            if (template is not QueryLiteral { Kind: "str" })
            {
                throw new Failure(new LogicaCompileException($"SqlExpr must have first argument be string, got: {Rendered(template)}", text), false);
            }

            if (arguments is not QueryRecord record)
            {
                throw new Failure(new LogicaCompileException($"Sectond argument of SqlExpr must be record literal. Got: {Rendered(arguments)}", text), false);
            }

            foreach (var field in record.Fields)
            {
                WalkTerm(field.Value, text);
            }
        }

        // The reference's DuckDB text of a string literal (StrLiteral); other terms are printed by rung 7.
        private static string Rendered(QueryTerm term) =>
            term is QueryLiteral { Kind: "str" } literal
                ? "E'" + literal.Text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "''", StringComparison.Ordinal)
                    .Replace("\t", "\\t", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal) + "'"
                : term is QueryLiteral { Kind: "num" } number ? number.Text : "...";

        // Python's repr of a string.
        private static string PythonRepr(string value)
        {
            char quote = value.Contains('\'', StringComparison.Ordinal) && !value.Contains('"', StringComparison.Ordinal) ? '"' : '\'';
            var text = new System.Text.StringBuilder().Append(quote);
            foreach (char c in value)
            {
                text.Append(c switch
                {
                    '\\' => "\\\\",
                    '\n' => "\\n",
                    '\t' => "\\t",
                    '\r' => "\\r",
                    _ when c == quote => "\\" + c,
                    _ => c.ToString(),
                });
            }

            return text.Append(quote).ToString();
        }

        // TranslateTable: place what a rule reads.
        private void Reach(RelationRef relation)
        {
            if (relation is StateRelation state && algebra.Unfolded(state.Member) is { Style: RecursionStyle.Fixpoint })
            {
                // A member read inside a least fixpoint: the recursive CTE itself.
                return;
            }

            if (algebra.Node(relation) is not { } node)
            {
                return;
            }

            Record(relation.Key, node.Placement);
            Builder statement = current.Peek();
            switch (node.Placement)
            {
                case Placement.Shared:
                    if (statement.CteSet.Contains(node))
                    {
                        return;
                    }

                    if (compiled.Add(node))
                    {
                        Compile(node, relation.Key);
                    }
                    else
                    {
                        // Compiled again for this statement only to place what it reads here.
                        bool saved = recording;
                        recording = false;
                        try
                        {
                            Compile(node, relation.Key);
                        }
                        finally
                        {
                            recording = saved;
                        }
                    }

                    if (statement.CteSet.Add(node))
                    {
                        statement.Ctes.Add(node);
                    }

                    break;
                case Placement.Expanded:
                    Compile(node, relation.Key);
                    break;
                case Placement.Stored:
                    if (!statements.ContainsKey(relation.Key))
                    {
                        Builder table = Begin(relation.Key, StatementKind.Table, node, null, null, node.Table);
                        current.Push(table);
                        Compile(node, relation.Key);
                        current.Pop();
                    }

                    statement.Requires.Add(relation.Key);
                    break;
                case Placement.External:
                    if (!statements.ContainsKey(relation.Key))
                    {
                        Begin(relation.Key, StatementKind.External, node, null, null, node.Table);
                    }

                    statement.Requires.Add(relation.Key);
                    break;
                case Placement.LoopState:
                    ReachLoop(relation, statement);
                    break;
            }
        }

        // A state, level or snapshot of a loop: the loop is in the plan; the statement reads the step that writes it,
        // except a step or snapshot reading the state of its own loop, which reads the state as the round left it.
        private void ReachLoop(RelationRef relation, Builder statement)
        {
            string member = relation switch
            {
                StateRelation s => s.Member,
                LevelRelation l => l.Member,
                SnapshotRelation s => s.Member,
                ConvergedRelation c => c.Main,
                _ => throw new InvalidOperationException($"Unexpected loop relation {relation.Key}."),
            };
            Fixpoint loop = algebra.FixpointOf(member)!;
            if (!loops.Contains(loop))
            {
                loops.Add(loop);
            }

            bool own = ReferenceEquals(statement.Loop, loop) && statement.Step is { Kind: StepKind.Step or StepKind.Snapshot };
            LoopStep? writer = relation is StateRelation && own ? null : loop.Steps.FirstOrDefault(s => s.Relation == relation);
            if (writer is not null)
            {
                EnsureStep(loop, writer);
                statement.Requires.Add(writer.Key);
            }
        }

        private void EnsureStep(Fixpoint loop, LoopStep step)
        {
            if (statements.ContainsKey(step.Key))
            {
                return;
            }

            RelationNode node = algebra.Node(step.Relation)!;
            Builder statement = Begin(step.Key, StatementKind.Step, node, step, loop, null);
            current.Push(statement);
            try
            {
                switch (step.Kind)
                {
                    case StepKind.Step or StepKind.Level:
                        Compile(node, step.Key);
                        break;
                    case StepKind.Snapshot:
                        Machinery(step.Key, [new StateRelation(step.Member)]);
                        break;
                    case StepKind.Compare:
                        Machinery(step.Key, [.. loop.Members.SelectMany(static m => new RelationRef[] { new SnapshotRelation(m), new StateRelation(m) })]);
                        break;
                }
            }
            finally
            {
                current.Pop();
            }
        }

        // A step of fixpoint detection: it reads these relations.
        private void Machinery(string key, IEnumerable<RelationRef> relations)
        {
            if (recording && !reads.ContainsKey(key))
            {
                reads[key] = [];
            }

            compiling.Push(key);
            try
            {
                foreach (RelationRef relation in relations)
                {
                    Reach(relation);
                }
            }
            finally
            {
                compiling.Pop();
            }
        }

        private void Record(string relation, Placement how)
        {
            if (!recording || compiling.Count == 0)
            {
                return;
            }

            List<KeyValuePair<string, Placement>> list = reads[compiling.Peek()];
            if (!list.Exists(r => string.Equals(r.Key, relation, StringComparison.Ordinal)))
            {
                list.Add(new KeyValuePair<string, Placement>(relation, how));
            }
        }

        // An order that runs the plan: a statement after those it reads, a loop's round as one block (the reference's
        // SortActions keeps loops whole too); ties in the order of names.
        private ImmutableArray<Statement> Order()
        {
            var units = new List<(string Key, List<Builder> Members)>();
            var unitOf = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (Builder statement in created)
            {
                if (statement.Step is { } step && statement.Loop is { } loop && loop.Round.Contains(step))
                {
                    if (!unitOf.TryGetValue(loop.Key, out int index))
                    {
                        index = units.Count;
                        units.Add((loop.Key, []));
                        unitOf[loop.Key] = index;
                    }

                    unitOf[statement.Key] = index;
                    units[index].Members.Add(statement);
                }
                else
                {
                    unitOf[statement.Key] = units.Count;
                    units.Add((statement.Key, [statement]));
                }
            }

            var requires = units.Select((u, i) => u.Members.SelectMany(static m => m.Requires)
                .Where(unitOf.ContainsKey).Select(r => unitOf[r]).Where(j => j != i).ToHashSet()).ToList();
            var done = new bool[units.Count];
            var ordered = new List<Builder>();
            for (int emitted = 0; emitted < units.Count; emitted++)
            {
                int next = Enumerable.Range(0, units.Count)
                    .Where(i => !done[i] && requires[i].All(j => done[j]))
                    .OrderBy(i => units[i].Key, StringComparer.Ordinal)
                    .DefaultIfEmpty(-1)
                    .First();
                if (next < 0)
                {
                    next = Enumerable.Range(0, units.Count).First(i => !done[i]);
                }

                done[next] = true;
                List<Builder> members = units[next].Members;
                if (members[0].Loop is { } loop && members[0].Step is { } first && loop.Round.Contains(first))
                {
                    members = [.. loop.Round.Select(s => members.Find(m => m.Step == s)).OfType<Builder>()];
                }

                ordered.AddRange(members);
            }

            return [.. ordered.Select(static b => b.Build())];
        }

        private sealed class Builder(string key, StatementKind kind, RelationNode? node, LoopStep? step, Fixpoint? loop, StoredTable? table)
        {
            public string Key { get; } = key;

            public LoopStep? Step { get; } = step;

            public Fixpoint? Loop { get; } = loop;

            public List<RelationNode> Ctes { get; } = [];

            public HashSet<RelationNode> CteSet { get; } = [];

            public SortedSet<string> Requires { get; } = new(StringComparer.Ordinal);

            public Statement Build() =>
                new Statement(Key, kind, node, Step, Loop, [.. Ctes], [.. Requires], table);
        }

        private sealed class Failure(LogicaCompileException error, bool isTypeError) : Exception(error.Message)
        {
            public LogicaCompileException Error { get; } = error;

            public bool IsTypeError { get; } = isTypeError;
        }
    }
}
