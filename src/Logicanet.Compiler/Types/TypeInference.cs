// Copyright 2023 Google LLC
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
// Ported to C# for Logicanet from type_inference/research/infer.py (TypesInferenceEngine, BuildDependencies,
// BuildComplexities, TypeErrorChecker, TypeCollector, BuildPreamble) and compiler/universe.py (ShouldTypecheck,
// RunTypechecker); the schedule of recursive components follows compiler/functors.py (UnfoldRecursions) and
// compiler/dialect_libraries/recursion_library.py. Changed from the original.

using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;
using Logicanet.Compiler.Core;
using Logicanet.Compiler.Model;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Types;

/// <summary>The engine of <see cref="ProgramTypes.Infer"/>.</summary>
internal sealed class TypeInference
{
    private readonly ProgramModel model;
    private readonly List<Clause> clauses = [];
    private readonly Dictionary<string, List<Clause>> rulesOf = new(StringComparer.Ordinal);
    private readonly Dictionary<Clause, RuleShape> shapes = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, Instance> published = new(StringComparer.Ordinal);
    private readonly Dictionary<InstanceKey, Instance> instances = [];
    private readonly List<Pending> pending = [];

    // The tables whose column types are given, that the program has no rules for (ProgramTypes.Infer).
    private readonly Dictionary<string, Signature> tables = new(StringComparer.Ordinal);

    public TypeInference(ProgramModel model, IEnumerable<PredicateSignature>? tables)
    {
        this.model = model;
        foreach (Clause clause in model.Expanded.Clauses.Concat(model.Library.Clauses))
        {
            if (clause.IsAnnotation)
            {
                continue;
            }

            clauses.Add(clause);
            if (!rulesOf.TryGetValue(clause.Predicate, out List<Clause>? rules))
            {
                rules = [];
                rulesOf[clause.Predicate] = rules;
            }

            rules.Add(clause);
        }

        var given = new HashSet<string>(StringComparer.Ordinal);
        foreach (PredicateSignature table in tables ?? [])
        {
            ArgumentNullException.ThrowIfNull(table, nameof(tables));
            if (!given.Add(table.Name))
            {
                throw new ArgumentException($"Table {table.Name} is given twice.", nameof(tables));
            }

            Signature signature = Signature.Of(table);
            if (!rulesOf.ContainsKey(table.Name))
            {
                this.tables[table.Name] = signature;
            }
        }
    }

    public ProgramTypes Run()
    {
        if (!ShouldTypecheck())
        {
            return new ProgramTypes(false, ImmutableDictionary<string, PredicateSignature>.Empty, [], []);
        }

        // A table with given types is published before any clause is typed, as the facts of its types would be: every
        // reader copies its signature, and nothing unifies into it.
        foreach (var (name, signature) in tables)
        {
            Published(name).Signature = signature;
        }

        DependencyGraph graph = Graph();
        var done = new HashSet<RecursiveComponent>(ReferenceEqualityComparer.Instance);
        var plainCycles = new HashSet<int>();
        foreach (Clause clause in Order(graph))
        {
            string predicate = clause.Predicate;
            if (model.RecursionOf(predicate) is { } component)
            {
                if (done.Add(component))
                {
                    TypeComponent(component);
                }
            }
            else if (graph.IsRecursive(predicate))
            {
                // A cycle the model does not unfold (it runs through the library): typed as it stands.
                int index = graph.ComponentOf(predicate);
                if (plainCycles.Add(index))
                {
                    TypePlain(graph.Components[index]);
                }
            }
            else
            {
                TypeClause(clause, Published(predicate), null, TypingPhase.Rule, 0, null);
            }
        }

        ResolveTypeRepr();
        var resolver = new Resolver();
        var typings = ImmutableArray.CreateBuilder<RuleTyping>(pending.Count);
        foreach (Pending p in pending)
        {
            var types = new LogicaType[p.Cells.Length];
            for (int i = 0; i < types.Length; i++)
            {
                types[i] = resolver.Resolve(p.Cells[i]);
            }

            typings.Add(new RuleTyping(p.Shape, types, p.Phase, p.Level, p.Reader, p.Nil));
        }

        var signatures = ImmutableDictionary.CreateBuilder<string, PredicateSignature>(StringComparer.Ordinal);
        foreach (var (name, instance) in published)
        {
            if (instance.Signature is { } signature)
            {
                signatures[name] = new PredicateSignature(name, Resolver.ResolveFields(resolver, signature));
            }
        }

        ImmutableArray<RuleTyping> all = typings.MoveToImmutable();
        CheckForErrors(all);
        var cells = new Dictionary<InstanceKey, Signature>();
        foreach (var (key, instance) in instances)
        {
            if (instance.Signature is { } signature)
            {
                cells[key] = signature;
            }
        }

        var publishedCells = new Dictionary<string, Signature>(StringComparer.Ordinal);
        foreach (var (name, instance) in published)
        {
            if (instance.Signature is { } signature)
            {
                publishedCells[name] = signature;
            }
        }

        return new ProgramTypes(true, signatures.ToImmutable(), all, Definitions(all)) { InstanceCells = cells, PublishedCells = publishedCells };
    }

    // The reference: on by default for psql, duckdb and clickhouse; the first @Engine's type_checking: decides.
    // Logicanet types only DuckDB programs.
    private bool ShouldTypecheck()
    {
        if (model.Annotations.Engine != "duckdb")
        {
            return false;
        }

        Annotation? engine = model.Annotations.All("@Engine").FirstOrDefault();
        return engine?.Arguments["type_checking"] is not { } value || IsTruthy(value);
    }

    private static bool IsTruthy(AnnotationValue value) =>
        value switch
        {
            BoolValue b => b.Value,
            NullValue => false,
            IntegerValue i => !i.Value.IsZero,
            FloatValue f => f.Value != 0,
            StringValue s => s.Value.Length > 0,
            ListValue l => l.Elements.Length > 0,
            RecordValue r => r.Fields.Length > 0,
            _ => true,
        };

    // The graph of the program and the library, with the model's mentions (which include the orbits of @Recursive).
    private DependencyGraph Graph()
    {
        var mentions = new Dictionary<string, ImmutableArray<string>>(StringComparer.Ordinal);
        foreach (var (predicate, names) in model.Dependencies.Direct)
        {
            mentions[predicate] = [.. names];
        }

        return DependencyGraph.Build(clauses, mentions);
    }

    // The reference types rules stably sorted by the "complexity" of their predicate: 0 without rules, else 1 plus the
    // complexities of what it mentions (BuildComplexities), which puts every callee before its callers. Here a
    // component has one complexity, from what it mentions outside itself; for a program without recursion this is
    // the reference's number. Values count paths, so they can exceed 64 bits. A table with given types counts 1, as a
    // predicate of facts does: the clauses are typed in the order they would be with its facts.
    private IEnumerable<Clause> Order(DependencyGraph graph)
    {
        var complexity = new BigInteger[graph.Components.Length];
        for (int c = 0; c < graph.Components.Length; c++)
        {
            var members = new HashSet<string>(graph.Components[c], StringComparer.Ordinal);
            var mentioned = new HashSet<string>(StringComparer.Ordinal);
            foreach (string member in members)
            {
                foreach (Clause clause in rulesOf[member])
                {
                    mentioned.UnionWith(Shape(clause).MentionedNames());
                    mentioned.UnionWith(model.Dependencies.Direct.GetValueOrDefault(member) ?? []);
                }
            }

            BigInteger value = BigInteger.One;
            foreach (string name in mentioned)
            {
                if (!members.Contains(name) && rulesOf.ContainsKey(name))
                {
                    value += complexity[graph.ComponentOf(name)];
                }
                else if (tables.ContainsKey(name))
                {
                    value += BigInteger.One;
                }
            }

            complexity[c] = value;
        }

        return clauses.Select((clause, index) => (clause, index))
            .OrderBy(x => complexity[graph.ComponentOf(x.clause.Predicate)])
            .ThenBy(x => x.index)
            .Select(x => x.clause);
    }

    private RuleShape Shape(Clause clause)
    {
        if (!shapes.TryGetValue(clause, out RuleShape? shape))
        {
            shape = RuleShape.Of(clause);
            shapes[clause] = shape;
        }

        return shape;
    }

    private Instance Published(string predicate)
    {
        if (!published.TryGetValue(predicate, out Instance? instance))
        {
            instance = new Instance(predicate, true);
            published[predicate] = instance;
        }

        return instance;
    }

    private Signature? Lookup(string name, Dictionary<string, Signature?>? environment)
    {
        if (environment is not null && environment.TryGetValue(name, out Signature? signature))
        {
            return signature == Signature.Nil ? null : signature;
        }

        if (published.TryGetValue(name, out Instance? instance) && instance.Signature is not null)
        {
            return instance.Signature;
        }

        return Builtins.Table.GetValueOrDefault(name)
            ?? (model.DuckDbFunction(name) is { } duckDb ? Builtins.OfDuckDb(duckDb) : null);
    }

    private void TypeInstance(string predicate, Instance instance, Dictionary<string, Signature?>? environment, TypingPhase phase, int level, string? reader)
    {
        List<Clause> rules = rulesOf.GetValueOrDefault(predicate) ?? [];

        // The reference proves an instance empty when every rule of it mentions nil (or an instance proven empty)
        // outside aggregations, negations and predicate literals (RemoveRulesProvenToBeNil): its readers then read nil.
        // Only the levels of flat and vertical recursion read nil.
        if (environment is not null && rules.Count > 0)
        {
            var nil = new HashSet<string>(environment.Where(static e => e.Value == Signature.Nil).Select(static e => e.Key), StringComparer.Ordinal);
            instance.Nil = nil.Count > 0 && rules.All(clause =>
                Renaming.CountOutsideCombines(clause, nil) - (nil.Contains(clause.Predicate) ? 1 : 0) > 0);
        }

        foreach (Clause clause in rules)
        {
            TypeClause(clause, instance, environment, phase, level, reader);
        }
    }

    // One clause, then its head into the instance's signature (UpdateTypes).
    private void TypeClause(Clause clause, Instance instance, Dictionary<string, Signature?>? environment, TypingPhase phase, int level, string? reader)
    {
        RuleShape shape = Shape(clause);
        Signature? head = instance.Signature ?? (instance.Published ? Builtins.Table.GetValueOrDefault(instance.Predicate) : null);
        Cell[] cells = RuleInference.Infer(shape, name => Lookup(name, environment), head);
        UpdateTypes(instance, shape, cells);
        pending.Add(new Pending(shape, cells, phase, level, reader, instance.Nil));
        instances[new InstanceKey(instance.Predicate, phase, level, reader)] = instance;
    }

    private static void UpdateTypes(Instance instance, RuleShape shape, Cell[] cells)
    {
        Signature? signature = instance.Signature;
        bool first = signature is null;
        if (signature is null)
        {
            // A predicate named like a built-in starts from a copy of the built-in's signature; the reference unifies
            // with the built-in's own cells (defect D3 of report 08).
            if (instance.Published && Builtins.Table.TryGetValue(instance.Predicate, out Signature? builtin))
            {
                signature = builtin.Copy();
            }
            else
            {
                signature = new Signature();
                foreach (ShapeArgument argument in shape.HeadArguments)
                {
                    signature.Add(argument.Key, new Cell(Atom.Any));
                }
            }

            instance.Signature = signature;
            instance.FirstFields = [.. shape.HeadArguments.Select(static a => a.Key)];
        }

        foreach (ShapeArgument argument in shape.HeadArguments)
        {
            if (signature[argument.Key] is not { } cell)
            {
                throw Inconsistent(shape.Clause, argument.Key);
            }

            Unification.Unify(cell, cells[shape.Nodes[argument.Node].Cell]);
        }

        // The reference checks one direction only: a later rule with fewer fields is accepted, and compiles to a
        // UNION ALL of selects with different numbers of columns (defect D12 of report 08).
        if (!first)
        {
            foreach (FieldKey field in instance.FirstFields!)
            {
                if (!shape.HeadArguments.Any(a => a.Key == field))
                {
                    throw Inconsistent(shape.Clause, field);
                }
            }
        }
    }

    private static LogicaCompileException Inconsistent(Clause clause, FieldKey field) =>
        new LogicaCompileException(
            TypeMessages.Nice(
                clause.FullText.Text.ToString(),
                $"Predicate {clause.Predicate} has inconcistent rules, some include field {field} while others do not."),
            clause.FullText);

    // A cycle typed as it stands, its clauses in program order (the reference's order on a cycle depends on the hash
    // seed, defect D10 of report 08).
    private void TypePlain(IEnumerable<string> members)
    {
        var set = new HashSet<string>(members, StringComparer.Ordinal);
        foreach (Clause clause in clauses)
        {
            if (set.Contains(clause.Predicate))
            {
                TypeClause(clause, Published(clause.Predicate), null, TypingPhase.Rule, 0, null);
            }
        }
    }

    // A recursive component, typed once per phase of the reference's unfolding (report 08 §7.2, §13.4).
    private void TypeComponent(RecursiveComponent component)
    {
        if (!component.IsUnfolded)
        {
            TypePlain(component.Members);
            return;
        }

        var schedule = new Schedule(this, component);
        switch (component.Style)
        {
            case RecursionStyle.Diamond:
            case RecursionStyle.Fixpoint:
                // The least fixpoint is typed as a diamond that converges: the types of its step and final.
                schedule.Diamond();
                break;
            case RecursionStyle.Iterative:
                schedule.Flat(checked((int)component.Ignition!.Value));
                break;
            case RecursionStyle.Horizontal:
                schedule.Flat(checked((int)component.Depth + 1));
                break;
            default:
                schedule.Vertical();
                break;
        }
    }

    // TypeRepr("P", "f"), after every predicate is typed: a copy of the column's type.
    private void ResolveTypeRepr()
    {
        foreach (Pending p in pending)
        {
            foreach (ShapeEvent e in p.Shape.Events)
            {
                if (e.Kind != ShapeEventKind.Yield)
                {
                    continue;
                }

                foreach (int node in e.Nodes!)
                {
                    ShapeNode call = p.Shape.Nodes[node];
                    if (call.Kind != NodeKind.Call || call.Name != "TypeRepr")
                    {
                        continue;
                    }

                    if (call.Arguments.Length < 2
                        || p.Shape.Nodes[call.Arguments[0].Node] is not { Kind: NodeKind.String } predicateArgument
                        || p.Shape.Nodes[call.Arguments[1].Node] is not { Kind: NodeKind.String } fieldArgument)
                    {
                        throw new LogicaCompileException(
                            "TypeRepr takes the name of a predicate and of one of its fields, as strings.",
                            call.Heritage ?? p.Shape.Clause.FullText);
                    }

                    string predicate = predicateArgument.Name;
                    string text = fieldArgument.Name;
                    FieldKey field = FieldKey.Of(text);
                    if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int position)
                        || (text.StartsWith("col", StringComparison.Ordinal)
                            && int.TryParse(text.AsSpan(3), NumberStyles.None, CultureInfo.InvariantCulture, out position)))
                    {
                        field = FieldKey.Of(position);
                    }

                    if (Lookup(predicate, null) is not { } signature)
                    {
                        throw new LogicaCompileException($"TypeRepr references unknown predicate {predicate}.", call.Heritage ?? default);
                    }

                    if (signature[field] is not { } cell)
                    {
                        throw new LogicaCompileException(
                            $"TypeRepr references unknown field {field} of predicate {predicate}.", call.Heritage ?? default);
                    }

                    Unification.Unify(p.Cells[call.Cell], new TypeCopier().Copy(cell));
                }
            }
        }
    }

    // The first conflict, by the reference's rule order: every clause as it stands, a recursive one as its template
    // (where the reference finds it, in the program position of P_ROne), then the other phases.
    private void CheckForErrors(ImmutableArray<RuleTyping> typings)
    {
        var first = new Dictionary<Clause, RuleTyping>(ReferenceEqualityComparer.Instance);
        foreach (RuleTyping typing in typings)
        {
            first.TryAdd(typing.Clause, typing);
        }

        foreach (Clause clause in clauses)
        {
            if (first.TryGetValue(clause, out RuleTyping? typing))
            {
                Check(typing);
            }
        }

        foreach (RuleTyping typing in typings)
        {
            if (!ReferenceEquals(first[typing.Clause], typing))
            {
                Check(typing);
            }
        }
    }

    // TypeErrorChecker on one rule: of its conflicts (in walk order), the first variable with a location, else the
    // first expression that is not a literal, else the last literal (ContextualizedError.ReplaceIfMoreUseful).
    internal static void Check(RuleTyping typing)
    {
        RuleShape shape = typing.Shape;
        BadType? error = null;
        ShapeNode? chosen = null;
        foreach (int index in shape.ExpressionOrder())
        {
            if (typing.TypeOfNode(index) is not BadType bad)
            {
                continue;
            }

            ShapeNode node = shape.Nodes[index];
            bool replace = chosen is null
                || chosen.Heritage is null
                || (chosen.Kind != NodeKind.Variable && node.Kind == NodeKind.Variable && IsTruthy(node.VariableName))
                || chosen.IsLiteral;
            if (replace)
            {
                error = bad;
                chosen = node;
            }
        }

        if (error is null || chosen is null)
        {
            return;
        }

        SourceSpan location = chosen.Heritage ?? shape.Clause.FullText;
        if (error.Mine is MessageType verbatim)
        {
            throw new LogicaCompileException(verbatim.Message, location);
        }

        // A node without text is one the parser made; the reference then fails with KeyError: 'expression_heritage'
        // (defect D8 of report 08). Here the rule's text stands in for it.
        string context = TypeMessages.Display(chosen.Heritage, shape.Clause);
        string subject = chosen.Kind == NodeKind.Variable && IsTruthy(chosen.VariableName)
            ? $"Variable {chosen.VariableName} "
            : $"Expression {(chosen.Heritage ?? shape.Clause.FullText).Text} ";
        throw new LogicaCompileException(TypeMessages.Nice(context, subject + TypeMessages.Describe(error)), location);
    }

    // Python's truth of a variable name: a positional name 0 is false.
    private static bool IsTruthy(FieldKey name) => !name.IsIndex || name.Index != 0;

    // TypeCollector: the record types of every typed node, in order of first appearance, each named and defined;
    // definitions sorted by the length of the type's text, so that a type comes after the types it contains.
    private static ImmutableArray<KeyValuePair<string, string>> Definitions(ImmutableArray<RuleTyping> typings)
    {
        var types = new Dictionary<string, LogicaType>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (RuleTyping typing in typings)
        {
            foreach (int node in typing.Shape.ExpressionOrder())
            {
                LogicaType type = typing.TypeOfNode(node);
                string rendered = type.Render();
                if (types.TryAdd(rendered, type))
                {
                    order.Add(rendered);
                }
                else
                {
                    types[rendered] = type;
                }
            }
        }

        var definitions = new List<KeyValuePair<string, string>>();
        foreach (string rendered in order)
        {
            if (types[rendered] is not RecordType { IsFullyDefined: true } record)
            {
                continue;
            }

            string name = TypeNames.RecordTypeName(rendered);
            if (name == TypeNames.EmptyRecord)
            {
                continue;
            }

            string fields = string.Join(", ", record.SortedFields.Select(static f => ColumnName(f.Key) + " " + TypeNames.SqlType(f.Value)));
            definitions.Add(new KeyValuePair<string, string>(
                rendered,
                $"-- Logica type: {name}\ndrop type if exists {name} cascade; create type {name} as struct({fields});\n"));
        }

        return [.. definitions.Select((d, i) => (d, i)).OrderBy(x => CodePoints(x.d.Key)).ThenBy(x => x.i).Select(x => x.d)];
    }

    private static string ColumnName(FieldKey key) =>
        key.IsIndex ? "col" + key.Index.ToString(CultureInfo.InvariantCulture) : key.Name == "cast" ? "\"cast\"" : key.Name;

    private static int CodePoints(string text) => text.EnumerateRunes().Count();

    private sealed class Instance(string predicate, bool published)
    {
        public string Predicate { get; } = predicate;

        // Published: the predicate's own signature, which everyone outside the component reads.
        public bool Published { get; } = published;

        public Signature? Signature { get; set; }

        public List<FieldKey>? FirstFields { get; set; }

        // Proven empty: its readers read nil.
        public bool Nil { get; set; }
    }

    private sealed record Pending(RuleShape Shape, Cell[] Cells, TypingPhase Phase, int Level, string? Reader, bool Nil);

    // The instances the reference's unfolding makes of a component's rules, and what each one reads.
    private sealed class Schedule
    {
        private readonly TypeInference inference;
        private readonly RecursiveComponent component;
        private readonly HashSet<string> members;
        private readonly List<string> helpers;
        private readonly List<string> sorted;

        public Schedule(TypeInference inference, RecursiveComponent component)
        {
            this.inference = inference;
            this.component = component;
            members = new HashSet<string>(component.Members, StringComparer.Ordinal);
            var visible = new HashSet<string>(component.Order, StringComparer.Ordinal);
            helpers = [.. component.Members.Where(m => !visible.Contains(m)).Order(StringComparer.Ordinal)];
            sorted = [.. component.Order.Order(StringComparer.Ordinal)];
        }

        private ImmutableSortedSet<string> Direct(string predicate) =>
            inference.model.Dependencies.Direct.GetValueOrDefault(predicate) ?? [];

        private ImmutableArray<string> Reads(string predicate) => component.Reads.GetValueOrDefault(predicate, []);

        private static Dictionary<string, Signature?> Environment() => new(StringComparer.Ordinal);

        private Signature? Type(string predicate, Instance instance, Dictionary<string, Signature?> environment, TypingPhase phase, int level, string? reader)
        {
            inference.TypeInstance(predicate, instance, environment, phase, level, reader);
            if (instance.Nil && instance.Published && !predicate.Contains('_', StringComparison.Ordinal))
            {
                throw new LogicaCompileException(
                    $"Predicate {predicate} was proven to be empty. Most likely initial base condition of recursion is missing, "
                    + "or flat recursion is not given enough steps.",
                    inference.rulesOf[predicate][0].FullText);
            }

            return instance.Nil ? Signature.Nil : instance.Signature;
        }

        private Signature? Type(string predicate, Dictionary<string, Signature?> environment, TypingPhase phase, int level, string? reader = null) =>
            Type(predicate, new Instance(predicate, false), environment, phase, level, reader);

        // The helpers (_MultBodyAggAux) a member reads are copied with it and typed first, in its environment.
        private Signature? WithHelpers(string predicate, Dictionary<string, Signature?> environment, TypingPhase phase, int level, bool publish)
        {
            var own = new Dictionary<string, Signature?>(environment, StringComparer.Ordinal);
            foreach (string helper in helpers)
            {
                if (Direct(predicate).Contains(helper))
                {
                    own[helper] = Type(helper, environment, phase, level, predicate);
                }
            }

            Instance instance = publish ? inference.Published(predicate) : new Instance(predicate, false);
            return Type(predicate, instance, own, phase, level, null);
        }

        // Helpers under their own names, members as P_ROne: mentions of members unconstrained.
        private void Templates()
        {
            Dictionary<string, Signature?> unknown = Environment();
            foreach (string member in sorted)
            {
                unknown[member] = null;
            }

            foreach (string helper in helpers)
            {
                Type(helper, inference.Published(helper), unknown, TypingPhase.Template, 0, null);
            }

            foreach (string member in sorted)
            {
                Type(member, unknown, TypingPhase.Template, 0);
            }
        }

        // P_ROne; P_diamond reads the portals (P_portal: Any per column of P's first head); P reads what is earlier
        // in the round as P, the rest as P_diamond.
        public void Diamond()
        {
            Templates();
            ImmutableArray<string> order = component.Order;
            var position = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < order.Length; i++)
            {
                position[order[i]] = i;
            }

            var portal = new Dictionary<string, Signature?>(StringComparer.Ordinal);
            foreach (string member in order)
            {
                if (inference.rulesOf.GetValueOrDefault(member) is [Clause first, ..])
                {
                    var signature = new Signature();
                    foreach (Argument argument in first.Head.Items)
                    {
                        signature.Add(argument.Key, new Cell(Atom.Any));
                    }

                    portal[member] = signature;
                }
            }

            var step = new Dictionary<string, Signature?>(StringComparer.Ordinal);
            foreach (string member in order)
            {
                Dictionary<string, Signature?> environment = Environment();
                foreach (string read in Reads(member))
                {
                    environment[read] = portal.GetValueOrDefault(read);
                }

                step[member] = WithHelpers(member, environment, TypingPhase.Step, 0, publish: false);
            }

            var final = new Dictionary<string, Signature?>(StringComparer.Ordinal);
            foreach (string member in order)
            {
                if (component.Socratic)
                {
                    // Socratic recursion's final P is the copy rule P(...) :- P_diamond(...).
                    inference.Published(member).Signature = step[member]?.Copy();
                    final[member] = inference.Published(member).Signature;
                    continue;
                }

                Dictionary<string, Signature?> environment = Environment();
                foreach (string read in Reads(member))
                {
                    environment[read] = position[read] < position[member] ? final[read] : step[read];
                }

                final[member] = WithHelpers(member, environment, TypingPhase.Final, 0, publish: true);
            }
        }

        // Iterative (P_ifr<i>) and horizontal (P_fr<i>) levels: level i reads level i - 1, level 0 nil; P is a copy of
        // the last level, so it reads the level before it.
        public void Flat(int levels)
        {
            Templates();
            var previous = new Dictionary<string, Signature?>(StringComparer.Ordinal);
            for (int i = 0; i < levels; i++)
            {
                var current = new Dictionary<string, Signature?>(StringComparer.Ordinal);
                foreach (string member in sorted)
                {
                    Dictionary<string, Signature?> environment = Environment();
                    foreach (string read in Reads(member))
                    {
                        environment[read] = i == 0 ? Signature.Nil : previous[read];
                    }

                    current[member] = WithHelpers(member, environment, TypingPhase.Level, i, publish: false);
                }

                if (i < levels - 1)
                {
                    previous = current;
                }
            }

            foreach (string member in sorted)
            {
                Dictionary<string, Signature?> environment = Environment();
                foreach (string read in Reads(member))
                {
                    environment[read] = levels == 1 ? Signature.Nil : previous[read];
                }

                WithHelpers(member, environment, TypingPhase.Final, 0, publish: true);
            }
        }

        // Vertical: the main predicate's rules read the level below (P_r<i>); the other members are typed afresh
        // inside each level (c_recursive_head), callees first; afterwards each of them reads the final P.
        public void Vertical()
        {
            string main = component.Representative;
            List<string> others = [.. component.Members.Where(m => m != main).Order(StringComparer.Ordinal)];
            IEnumerable<string> Next(string predicate) =>
                Direct(predicate).Where(m => m != main && m != predicate && members.Contains(m)).Order(StringComparer.Ordinal);

            Dictionary<string, Signature?> MainEnvironment(Signature? recursive, Dictionary<string, Signature?> copies)
            {
                Dictionary<string, Signature?> environment = Environment();
                environment[main] = recursive;
                foreach (string other in others)
                {
                    if (Direct(main).Contains(other))
                    {
                        environment[other] = copies.GetValueOrDefault(other);
                    }
                }

                return environment;
            }

            Dictionary<string, Signature?> Members(Signature? recursive, TypingPhase phase, int level)
            {
                var done = new Dictionary<string, Signature?>(StringComparer.Ordinal);
                Signature? Make(string predicate)
                {
                    if (done.TryGetValue(predicate, out Signature? known))
                    {
                        return known;
                    }

                    Dictionary<string, Signature?> environment = Environment();
                    environment[main] = recursive;
                    foreach (string next in Next(predicate))
                    {
                        environment[next] = Make(next);
                    }

                    Signature? signature = Type(predicate, environment, phase, level);
                    done[predicate] = signature;
                    return signature;
                }

                foreach (string other in others)
                {
                    Make(other);
                }

                return done;
            }

            Dictionary<string, Signature?> templates = Members(null, TypingPhase.Template, 0);
            Type(main, MainEnvironment(null, templates), TypingPhase.Template, 0);
            Signature? previous = Signature.Nil;
            for (int i = 0; i <= component.Depth; i++)
            {
                Dictionary<string, Signature?> copies = Members(previous, TypingPhase.Level, i);
                Signature? level = Type(main, MainEnvironment(previous, copies), TypingPhase.Level, i);
                if (i < component.Depth)
                {
                    previous = level;
                }
            }

            Dictionary<string, Signature?> finalCopies = Members(previous, TypingPhase.Final, 0);
            Signature? mainFinal = Type(main, inference.Published(main), MainEnvironment(previous, finalCopies), TypingPhase.Final, 0, null);
            foreach (string other in others)
            {
                var copies = new Dictionary<string, Signature?>(StringComparer.Ordinal);
                Signature? Make(string predicate, bool top)
                {
                    Dictionary<string, Signature?> environment = Environment();
                    environment[main] = mainFinal;
                    foreach (string next in Next(predicate))
                    {
                        if (!copies.ContainsKey(next))
                        {
                            copies[next] = null;
                            copies[next] = Make(next, false);
                        }

                        environment[next] = copies[next];
                    }

                    Instance instance = top ? inference.Published(predicate) : new Instance(predicate, false);
                    return Type(predicate, instance, environment, TypingPhase.Final, 0, top ? null : other);
                }

                Make(other, true);
            }
        }
    }
}
