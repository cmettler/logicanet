// The classifier behind report 13 (docs/analysis/13-dbspnet.md), 2026-12-15: every recursive component of the corpus
// (components.tsv) and the features of every program's goals (programs.tsv), and per program the faithful bound against
// the iteration until nothing changes on the oracle's goals. To rerun: copy into test/Logicanet.Compiler.Tests (it is a
// part of FixpointCorpusTests), set Out, build, and run with -- --filter-method "*ZzClassify" --explicit only (about 8 min).
using System.Collections.Immutable;
using Logicanet.Compiler.Core;
using Logicanet.Compiler.Model;
using Logicanet.Compiler.Sql;
using Logicanet.Compiler.Types;

namespace Logicanet.Compiler.Tests;

public sealed partial class FixpointCorpusTests
{
    private const string Out = @"<scratchpad>\dbsp\classify";

    [Fact(Explicit = true)]
    public void ZzClassify()
    {
        Directory.CreateDirectory(Out);
        var components = new List<string>
        {
            "program\toracle_ok\trep\tvisible\thelpers\tstyle\tdepth\tstop\tsatellites\tneural\tsocratic\tcopy\tset\thead_aggs\tneg_member\tagg_member\tmax_member_reads\tmax_imports\tunnest\tnested_types\tf1",
        };
        var programs = new List<string>
        {
            "program\toracle_ok\tcomponents\tnested_types\taggs\tnegation\tunnest\tsqlexpr\tbounded_vs_converged",
        };

        foreach (string name in Corpus.Names().Select(static r => r.Data))
        {
            var expected = ResultsCorrespondenceTests.Reference(name);
            var goals = expected is { } e
                ? e.GetProperty("goals").EnumerateArray()
                    .Where(static g => g.GetProperty("outcome").GetString() == "ok"
                        && !(g.TryGetProperty("volatile", out var v) && v.GetBoolean())
                        && (g.TryGetProperty("second", out var s) ? s.GetString() : "same") is not "differs")
                    .Select(static g => g.GetProperty("goal").GetString()!).ToList()
                : [];

            CoreProgram core;
            ProgramModel model;
            ProgramTypes types;
            try
            {
                core = Core(name);
                model = ProgramModel.Build(core);
                types = ProgramTypes.Infer(model);
            }
            catch (Exception)
            {
                continue;
            }

            // Program-level features over every predicate.
            var aggs = new SortedSet<string>(StringComparer.Ordinal);
            bool negation = false, unnest = false, sqlexpr = false, nested = false;
            var libraryNames = model.Library.Clauses.Select(static c => c.Predicate).ToHashSet(StringComparer.Ordinal);
            var needed = new HashSet<string>(StringComparer.Ordinal);
            foreach (string goal in goals)
            {
                needed.Add(goal);
                needed.UnionWith(model.Dependencies.Closure(goal));
            }

            foreach (Predicate predicate in model.Predicates.Values)
            {
                if (predicate.Name.StartsWith('@') || !needed.Contains(predicate.Name) || libraryNames.Contains(predicate.Name))
                {
                    continue;
                }

                if (types.Signatures.TryGetValue(predicate.Name, out PredicateSignature? sig) && sig.Fields.Any(f => Nested(f.Value)))
                {
                    nested = true;
                }

                foreach (Clause clause in predicate.Clauses)
                {
                    var w = new Walker(ImmutableHashSet<string>.Empty, model);
                    w.Clause(clause);
                    aggs.UnionWith(w.Aggregates);
                    negation |= w.Negation;
                    unnest |= w.Unnest;
                    sqlexpr |= w.SqlExpr;
                }
            }

            var own = model.Recursion.Where(c => c.Members.All(m => model.OriginOf(m) == m)).ToList();
            foreach (RecursiveComponent component in model.Recursion)
            {
                var members = component.Members.ToImmutableHashSet(StringComparer.Ordinal);
                var specs = model.Annotations.Recursive.Where(s => members.Contains(s.Predicate)).ToList();
                bool set = true;
                var headAggs = new SortedSet<string>(StringComparer.Ordinal);
                bool negMember = false, aggMember = false, inGoal = false, nestedTypes = false;
                int maxReads = 0, maxImports = 0;
                foreach (string member in component.Members)
                {
                    if (!model.Predicates.TryGetValue(member, out Predicate? predicate))
                    {
                        continue;
                    }

                    if (types.Signatures.TryGetValue(member, out PredicateSignature? sig) && sig.Fields.Any(f => Nested(f.Value)))
                    {
                        nestedTypes = true;
                    }

                    bool helper = member.Contains("_MultBodyAggAux", StringComparison.Ordinal);
                    foreach (Clause clause in predicate.Clauses)
                    {
                        set &= helper || clause.IsDistinct;
                        foreach (Argument argument in clause.Head.Items)
                        {
                            if (argument.Aggregate is { } aggregate)
                            {
                                headAggs.Add(aggregate.Function);
                            }
                        }

                        var w = new Walker(members, model);
                        w.Clause(clause);
                        negMember |= w.NegMember;
                        aggMember |= w.AggMember;
                        inGoal |= w.Unnest;
                        maxReads = Math.Max(maxReads, w.MemberReads);
                        if (w.MemberReads > 0)
                        {
                            maxImports = Math.Max(maxImports, w.Imports);
                        }
                    }
                }

                string f1 = "-";
                bool copy = component.Members.Any(m => model.OriginOf(m) != m);
                if (component.IsUnfolded && !component.Socratic && !component.Neural && component.Style == RecursionStyle.Diamond && !copy
                    && !specs.Any(s => s.Stop is not null || s.Satellites is not null))
                {
                    try
                    {
                        _ = ProgramModel.Build(Rewrite(core, [component], fixpoint: true));
                        f1 = "yes";
                    }
                    catch (LogicaCompileException x)
                    {
                        int at = x.Message.IndexOf(": ", StringComparison.Ordinal);
                        int end = x.Message.IndexOf(". To iterate", StringComparison.Ordinal);
                        f1 = "no: " + (at >= 0 && end > at ? x.Message[(at + 2)..end] : x.Message.Split('\n')[0]);
                    }
                }

                components.Add(string.Join('\t', name, goals.Count, component.Representative, component.Order.Length,
                    component.Members.Length - component.Order.Length, component.Style, component.Depth == RecursiveComponent.Unbounded ? -1 : component.Depth,
                    component.Stop ?? "-", specs.Any(s => s.Satellites is not null) ? "yes" : "-", component.Neural ? "yes" : "-", component.Socratic ? "yes" : "-",
                    copy ? "yes" : "-", set ? "set" : "bag", headAggs.Count == 0 ? "-" : string.Join(',', headAggs),
                    negMember ? "yes" : "-", aggMember ? "yes" : "-", maxReads, maxImports, inGoal ? "yes" : "-", nestedTypes ? "yes" : "-", f1));
            }

            // The faithful bound against the iteration until nothing changes, on the oracle's goals.
            string bounded = "-";
            var eligible = own.Where(c => c.IsUnfolded && !c.Socratic && !c.Neural && c.Style == RecursionStyle.Diamond && c.Depth != RecursiveComponent.Unbounded
                && !model.Annotations.Recursive.Any(s => c.Members.Contains(s.Predicate) && (s.Stop is not null || s.Satellites is not null))).ToList();
            if (goals.Count > 0 && eligible.Count > 0)
            {
                try
                {
                    SqlCompiler faithful = Compiler(model);
                    SqlCompiler converged = Compiler(ProgramModel.Build(Rewrite(core, eligible, fixpoint: false)));
                    int same = 0, differ = 0, capped = 0, failed = 0;
                    foreach (string goal in goals)
                    {
                        try
                        {
                            (string[] Header, string[] Types, List<string> Rows)? a, b;
                            using (var host = new DuckDbHost())
                            {
                                ExecutionPlan plan = faithful.Compile(goal);
                                a = plan.Error is null ? RunCapped(plan, host) : null;
                            }

                            using (var host = new DuckDbHost())
                            {
                                ExecutionPlan plan = converged.Compile(goal);
                                b = plan.Error is null ? RunCapped(plan, host) : null;
                            }

                            if (a is null || b is null)
                            {
                                capped++;
                            }
                            else if (a.Value.Rows.SequenceEqual(b.Value.Rows))
                            {
                                same++;
                            }
                            else
                            {
                                differ++;
                            }
                        }
                        catch (Exception x)
                        {
                            failed++;
                            File.AppendAllText(Path.Combine(Out, "failures.txt"), $"{name}\t{goal}\t{x.GetType().Name}: {x.Message.Split('\n')[0]}\n");
                        }
                    }

                    bounded = $"same={same} differ={differ} capped={capped} failed={failed}";
                }
                catch (Exception x)
                {
                    bounded = "error: " + x.Message.Split('\n')[0];
                }
            }

            programs.Add(string.Join('\t', name, goals.Count, own.Count, nested ? "yes" : "-", aggs.Count == 0 ? "-" : string.Join(',', aggs),
                negation ? "yes" : "-", unnest ? "yes" : "-", sqlexpr ? "yes" : "-", bounded));
        }

        File.WriteAllLines(Path.Combine(Out, "components.tsv"), components);
        File.WriteAllLines(Path.Combine(Out, "programs.tsv"), programs);
        File.AppendAllText(Path.Combine(Out, "failures.txt"), "");
    }

    private static bool Nested(LogicaType type) => type is ListType or RecordType;

    private sealed class Walker(ImmutableHashSet<string> members, ProgramModel model)
    {
        public SortedSet<string> Aggregates { get; } = new(StringComparer.Ordinal);
        public bool Negation { get; private set; }
        public bool Unnest { get; private set; }
        public bool SqlExpr { get; private set; }
        public bool NegMember { get; private set; }
        public bool AggMember { get; private set; }
        public int MemberReads { get; private set; }
        public int Imports { get; private set; }

        public void Clause(Clause clause)
        {
            foreach (Argument argument in clause.Head.Items)
            {
                if (argument.Value is { } value)
                {
                    Term(value, false, false);
                }
                else if (argument.Aggregate is { } aggregate)
                {
                    Aggregates.Add(aggregate.Function);
                    Term(aggregate.Argument, false, false);
                }
            }

            if (clause.Body is { } body)
            {
                Body(body, false, false);
            }
        }

        private void Body(Body body, bool negated, bool aggregated)
        {
            foreach (Goal goal in body.Goals)
            {
                Goal(goal, negated, aggregated);
            }
        }

        private void Goal(Goal goal, bool negated, bool aggregated)
        {
            switch (goal)
            {
                case AtomGoal atom:
                    Read(atom.Predicate, negated, aggregated, atom: true);
                    Arguments(atom.Arguments, negated, aggregated);
                    break;
                case ConstraintGoal constraint:
                    Arguments(constraint.Arguments, negated, aggregated);
                    break;
                case NotGoal not:
                    Negation = true;
                    Body(not.Body, true, aggregated);
                    break;
                case UnifyGoal unify:
                    Term(unify.Left, negated, aggregated);
                    Term(unify.Right, negated, aggregated);
                    break;
                case InGoal inclusion:
                    Unnest = true;
                    Term(inclusion.Element, negated, aggregated);
                    Term(inclusion.List, negated, aggregated);
                    break;
                case AndGoal and:
                    Body(and.Body, negated, aggregated);
                    break;
                case OrGoal or:
                    foreach (Goal disjunct in or.Disjuncts)
                    {
                        Goal(disjunct, negated, aggregated);
                    }

                    break;
            }
        }

        private void Arguments(Arguments arguments, bool negated, bool aggregated)
        {
            foreach (Argument argument in arguments.Items)
            {
                if (argument.Value is { } value)
                {
                    Term(value, negated, aggregated);
                }
            }
        }

        private void Term(Term term, bool negated, bool aggregated)
        {
            switch (term)
            {
                case CallTerm call:
                    if (call.Function == "SqlExpr")
                    {
                        SqlExpr = true;
                    }

                    Read(call.Function, negated, aggregated, atom: false);
                    Arguments(call.Arguments, negated, aggregated);
                    break;
                case ListTerm list:
                    foreach (Term element in list.Elements)
                    {
                        Term(element, negated, aggregated);
                    }

                    break;
                case RecordTerm record:
                    Arguments(record.Fields, negated, aggregated);
                    break;
                case SubscriptTerm subscript:
                    Term(subscript.Record, negated, aggregated);
                    break;
                case IfTerm conditional:
                    foreach (IfBranch branch in conditional.Branches)
                    {
                        Term(branch.Condition, negated, aggregated);
                        Term(branch.Consequence, negated, aggregated);
                    }

                    Term(conditional.Otherwise, negated, aggregated);
                    break;
                case AggregateTerm aggregate:
                    Aggregates.Add(aggregate.Function);
                    Term(aggregate.Argument, negated, true);
                    if (aggregate.Body is { } body)
                    {
                        Body(body, negated, true);
                    }

                    break;
                case NotTerm not:
                    Negation = true;
                    Body(not.Body, true, aggregated);
                    break;
            }
        }

        private void Read(string predicate, bool negated, bool aggregated, bool atom)
        {
            if (members.Contains(predicate))
            {
                if (negated)
                {
                    NegMember = true;
                }
                else if (aggregated)
                {
                    AggMember = true;
                }
                else
                {
                    MemberReads++;
                }
            }
            else if (atom || model.Predicates.ContainsKey(predicate))
            {
                if (!negated && !aggregated)
                {
                    Imports++;
                }
            }
        }
    }
}
