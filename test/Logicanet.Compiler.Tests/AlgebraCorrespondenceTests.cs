using System.Text;
using System.Text.Json;
using Logicanet.Compiler.Algebra;
using Logicanet.Compiler.Model;
using Logicanet.Compiler.Queries;
using Logicanet.Compiler.Types;

namespace Logicanet.Compiler.Tests;

/// <summary>
/// Correspondence of rung 6 with the reference's predicate level and plans (report 10 §7.1): for every program of both
/// corpora, typed as a DuckDB program, the placement of every predicate, every loop, and the plan of every predicate of
/// the program's own text compiled as the goal, as dumped by <c>tools/reference/dump_ra.py</c>.
/// </summary>
public sealed partial class AlgebraCorrespondenceTests
{
    public static TheoryData<string> Programs() => Corpus.Names();

    [Theory]
    [MemberData(nameof(Programs))]
    public void PlansAreTheReferences(string name)
    {
        JsonElement expected = Reference(name);
        if (expected.GetProperty("outcome").GetString() is not ("typed" or "untyped") || name == "parse/integration_tests/socratic/sqlite_rec_depth.l")
        {
            return;
        }

        ProgramModel model = TypesCorrespondenceTests.Model(name);
        if (model.Recursion.Any(static c => c.Socratic || c.Neural) || model.Annotations.All("@NeuralTarget").Count > 0)
        {
            // Out of scope, as at rung 5: socratic and neural recursion, neural targets.
            return;
        }

        // R7 (a user's @Ground on a member of a diamond is dropped) is fixed; the switch shows the reference's placement.
        ProgramTypes types = ProgramTypes.Infer(model);
        var algebra = new ProgramAlgebra(model, types, new ConjunctiveQueries(model, types), referenceGroundOfMembers: true);
        var failures = new StringBuilder();
        ComparePredicates(failures, expected, algebra, model);
        CompareLoops(failures, expected, algebra);
        foreach (JsonElement goal in expected.GetProperty("goals").EnumerateArray())
        {
            CompareGoal(failures, goal, algebra, model);
        }

        Assert.True(failures.Length == 0, failures.ToString());
    }

    [Theory]
    [MemberData(nameof(Programs))]
    public void LoweringIsConserved(string name)
    {
        JsonElement expected = Reference(name);
        if (expected.GetProperty("outcome").GetString() is not ("typed" or "untyped") || name == "parse/integration_tests/socratic/sqlite_rec_depth.l")
        {
            return;
        }

        ProgramModel model = TypesCorrespondenceTests.Model(name);
        var queries = new ConjunctiveQueries(model, ProgramTypes.Infer(model));
        var failures = new StringBuilder();
        foreach (Core.Clause clause in model.Expanded.Clauses.Where(static c => !c.IsAnnotation))
        {
            foreach (QueryContext context in queries.ContextsOf(clause))
            {
                if (queries.Rule(context).Query is not { } query || queries.Rule(context).Error is not null)
                {
                    continue;
                }

                string before = Text(query, withHints: false);
                string after = Text(Lowering.Raise(Lowering.Lower(query), query.Head), withHints: false);
                if (before != after)
                {
                    failures.AppendLine($"{clause.Predicate} {context.Phase} {context.Level}:\n  {before}\n  {after}");
                }
            }
        }

        Assert.True(failures.Length == 0, failures.ToString());
    }

    private static void ComparePredicates(StringBuilder failures, JsonElement expected, ProgramAlgebra algebra, ProgramModel model)
    {
        foreach (JsonElement predicate in expected.GetProperty("predicates").EnumerateArray())
        {
            string p = predicate.GetProperty("ref").GetString()!;
            if (p.Contains('(', StringComparison.Ordinal) || p.Contains('#', StringComparison.Ordinal) || !model.Predicates.ContainsKey(p))
            {
                continue;
            }

            RelationNode node = algebra.Node(algebra.RelationOf(p))!;
            string theirs = string.Join(' ', [
                $"rules={predicate.GetProperty("rules").GetInt32()}",
                $"distinct={predicate.GetProperty("distinct").GetBoolean()}",
                $"injectable={predicate.GetProperty("injectable").GetBoolean()}",
                $"placement={predicate.GetProperty("placement").GetString()}",
                $"table={(predicate.TryGetProperty("table", out JsonElement t) ? TableText(t.GetProperty("name"), t.GetProperty("overwrite"), t.GetProperty("copy"), step: false) : "-")}",
                $"order_by={(predicate.TryGetProperty("order_by", out JsonElement o) ? string.Join(",", o.EnumerateArray().Select(static e => e.GetString())) : "")}",
                $"limit={(predicate.TryGetProperty("limit", out JsonElement l) ? l.ToString() : "")}"]);
            string ours = string.Join(' ', [
                $"rules={node.Contexts.Length}",
                $"distinct={node.Contexts.Length > 0 && node.Contexts[0].Clause.IsDistinct}",
                $"injectable={node.Injectable}",
                $"placement={How(node.Placement)}",
                $"table={(node.Placement == Placement.Stored ? TableText(node.Table!, p, model) : "-")}",
                $"order_by={string.Join(",", node.OrderBy)}",
                $"limit={node.Limit}"]);
            if (theirs != ours)
            {
                failures.AppendLine($"predicate {p}:\n  reference {theirs}\n  ours      {ours}");
            }
        }
    }

    private static void CompareLoops(StringBuilder failures, JsonElement expected, ProgramAlgebra algebra)
    {
        foreach (JsonElement loop in expected.GetProperty("loops").EnumerateArray())
        {
            string key = loop.GetProperty("ref").GetString()!;
            if (loop.GetProperty("python_plan").GetBoolean() || key.Contains('#', StringComparison.Ordinal) || !key.StartsWith("Loop(", StringComparison.Ordinal))
            {
                continue;
            }

            string main = key[5..^1];
            Fixpoint? fixpoint = algebra.FixpointOf(main);
            if (fixpoint is null && System.Text.RegularExpressions.Regex.IsMatch(main, @"_f\d+$"))
            {
                // A copy the reference numbers differently (rung 5's renumbered programs): compared through the goals.
                continue;
            }

            if (fixpoint is null)
            {
                failures.AppendLine($"loop {key}: no fixpoint");
                continue;
            }

            string theirs = string.Join(' ', [
                $"steps={string.Join(",", loop.GetProperty("steps").EnumerateArray().Select(static e => e.GetString()))}",
                $"repetitions={loop.GetProperty("repetitions").GetInt64()}",
                $"stop={(loop.GetProperty("stop").ValueKind == JsonValueKind.Null ? "" : string.Join(",", loop.GetProperty("stop").EnumerateArray().Select(static e => e.GetString())))}",
                $"cadence={(loop.GetProperty("cadence").ValueKind == JsonValueKind.Null ? 1 : loop.GetProperty("cadence").GetInt64())}"]);
            string ours = string.Join(' ', [
                $"steps={string.Join(",", fixpoint.Round.Select(static s => s.Key))}",
                $"repetitions={fixpoint.Repetitions}",
                $"stop={string.Join(",", fixpoint.Round.Where(static s => s.WritesStop).Select(static s => s.Key))}",
                $"cadence={fixpoint.StopCadence}"]);
            if (theirs != ours)
            {
                failures.AppendLine($"{key}:\n  reference {theirs}\n  ours      {ours}");
            }
        }
    }

    private static void CompareGoal(StringBuilder failures, JsonElement goal, ProgramAlgebra algebra, ProgramModel model)
    {
        string name = goal.GetProperty("goal").GetString()!;
        if (model.RecursionOf(name) is { IsUnfolded: true } component && !component.Order.Contains(name))
        {
            // The helper of a multi-body aggregation in a recursion: the reference compiles its template, which reads
            // machinery that has no rules. Its instances are compared where the members read them.
            return;
        }

        if (goal.ToString().Contains("@copy", StringComparison.Ordinal))
        {
            // Copies of a copied recursion the dump cannot name (psql_graph_coloring_test.l): rung 5's renumbered program.
            return;
        }

        Plan plan = algebra.Plan(name);
        string outcome = goal.GetProperty("outcome").GetString()!;
        if (outcome != "ok")
        {
            string type = goal.GetProperty("type").GetString()!;
            string message = goal.GetProperty("message").GetString()!;
            string actual = plan.Error is null ? "ok" : $"{(plan.IsTypeError ? "type_error" : "compile_error")}: {plan.Error.Message}";
            if (plan.Error is null && OrderedByDirection(message))
            {
                // R13 fixed: a direction in capitals is a direction, not a column the predicate lacks.
                return;
            }

            if (message.StartsWith("Type is needed, but not determined for {'", StringComparison.Ordinal)
                && actual.StartsWith("compile_error: Type is needed, but not determined for ", StringComparison.Ordinal))
            {
                // The reference prints the expression's Python dictionary where it has no source text.
                return;
            }

            if (actual.Contains("is read with ..rest after other fields", StringComparison.Ordinal))
            {
                // C3 (rung 5): Logicanet rejects what the reference compiles to BigQuery's syntax.
                return;
            }

            if ($"{type}: {message}" != actual && !(message.Length == 600 && actual.StartsWith($"{type}: {message}", StringComparison.Ordinal)))
            {
                failures.AppendLine($"goal {name}:\n  reference {type}: {message}\n  ours      {actual}");
            }

            return;
        }

        if (plan.Error is not null)
        {
            if (!plan.Error.Message.Contains("is read with ..rest after other fields", StringComparison.Ordinal))
            {
                failures.AppendLine($"goal {name}:\n  reference ok\n  ours      {plan.Error.Message}");
            }

            return;
        }

        var theirs = new List<string>();
        foreach (JsonElement statement in goal.GetProperty("statements").EnumerateArray())
        {
            string key = statement.GetProperty("ref").GetString()!;
            if (IsInit(key))
            {
                continue;
            }

            string kind = statement.GetProperty("kind").GetString()!;
            string table = kind == "table"
                ? TableText(statement.GetProperty("table"), statement.GetProperty("overwrite"), statement.GetProperty("copy"), key.Contains('(', StringComparison.Ordinal))
                : "-";
            theirs.Add($"statement {key} {kind} {table}");
            theirs.Add($"  requires {string.Join(", ", statement.GetProperty("requires").EnumerateArray().Select(static r => r.GetString()!).Where(static r => !IsInit(r)))}");
            if (statement.TryGetProperty("ctes", out JsonElement ctes))
            {
                theirs.Add(CtesText(key, ctes.EnumerateArray().Select(static c => c.GetString()!), model));
            }
        }

        foreach (JsonProperty read in goal.GetProperty("reads").EnumerateObject().Where(static r => !IsInit(r.Name)))
        {
            theirs.Add(ReadsText(read.Name, read.Value.EnumerateArray().Select(static r => $"{r[0].GetString()}/{r[1].GetString()}"), model));
        }

        if (goal.TryGetProperty("nil", out JsonElement nil) && nil.ValueKind == JsonValueKind.Object)
        {
            theirs.AddRange(nil.EnumerateObject().Select(static n => $"nil {n.Name}: {n.Value.GetInt32()}"));
        }

        if (goal.TryGetProperty("closure", out JsonElement closure) && closure.ValueKind == JsonValueKind.Array)
        {
            theirs.Add($"closure {string.Join(", ", closure.EnumerateArray().Select(static c => c.GetString()!).Where(static c => !IsInit(c)).Order(StringComparer.Ordinal))}");
        }
        else
        {
            theirs.Add("closure ");
        }

        theirs.Add($"loops {string.Join(", ", goal.GetProperty("loops").EnumerateArray().Select(static l => l.GetString()).Order(StringComparer.Ordinal))}");

        CheckOrder(failures, name, plan);
        var ours = new List<string>();
        foreach (Statement statement in plan.Statements)
        {
            string kind = statement.Kind switch
            {
                StatementKind.Goal => "goal",
                StatementKind.External => "external",
                _ => "table",
            };
            string table = statement.Kind switch
            {
                StatementKind.Step => $"of:{statement.Step!.Writes.Key} overwrite={true} copy={(statement.Step.WritesStop ? "stop" : "")}",
                StatementKind.Table => TableText(statement.Table!, statement.Key, model),
                _ => "-",
            };
            ours.Add($"statement {statement.Key} {kind} {table}");
            ours.Add($"  requires {string.Join(", ", statement.Requires)}");
            if (statement.Kind != StatementKind.External)
            {
                ours.Add(CtesText(statement.Key, statement.Ctes.Select(static c => c.Ref.Key), model));
            }
        }

        foreach (var (relation, list) in plan.Reads)
        {
            // A grounded name without rules is a table of the database the reference counts as a table.
            ours.Add(ReadsText(
                relation,
                list.Select(r => $"{r.Key}/{(r.Value == Placement.External && model.Annotations.Ground(r.Key) is not null ? "table" : How(r.Value))}"),
                model));
        }

        ours.AddRange(plan.Nil.Select(static n => $"nil {n.Key}: {n.Value}"));
        ours.Add($"closure {string.Join(", ", plan.Closure)}");
        ours.Add($"loops {string.Join(", ", plan.Loops.Select(static l => l.Key).Order(StringComparer.Ordinal))}");
        if (model.Recursion.Any(c => c.Members.Any(m => model.OriginOf(m) != m)))
        {
            // A functor's copy of a recursion: the reference's copy reads its origin's loop, or a copy of it that it
            // numbers differently; Logicanet's copy is a component of its own. Loops are compared by their origin.
            // The dump names a copied helper by its phase or after the copy: helpers are compared without their phase.
            theirs = [.. theirs.Select(static line => PhaseOfHelper().Replace(Uncopied(line), "$1"))];
            ours = [.. ours.Select(line => PhaseOfHelper().Replace(
                Uncopied(Machinery().Replace(line, m => m.Groups[1].Value + "(" + model.OriginOf(m.Groups[2].Value))),
                "$1"))];
            theirs = Distinct(theirs);
            ours = Distinct(ours);
        }

        Compare(failures, $"goal {name}", theirs, ours);
    }

    private static bool IsInit(string key) => key.StartsWith("Init(", StringComparison.Ordinal);

    // The reference's order is one valid order (SortActions); ours must be one too: a statement after what it reads,
    // a loop's round as one block.
    private static void CheckOrder(StringBuilder failures, string goal, Plan plan)
    {
        var position = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < plan.Statements.Length; i++)
        {
            position[plan.Statements[i].Key] = i;
        }

        foreach (Statement statement in plan.Statements)
        {
            foreach (string required in statement.Requires)
            {
                bool sameRound = statement.Loop is { } loop && plan.Statements[position[required]].Loop == loop
                    && loop.Round.Contains(statement.Step!) && loop.Round.Contains(plan.Statements[position[required]].Step!);
                if (position[required] > position[statement.Key] && !sameRound)
                {
                    failures.AppendLine($"goal {goal}: {statement.Key} runs before {required}, which it reads");
                }
            }
        }

        foreach (Fixpoint loop in plan.Loops)
        {
            var at = plan.Statements.Select((s, i) => (s, i)).Where(p => p.s.Step is { } step && loop.Round.Contains(step)).Select(static p => p.i).ToList();
            if (at.Count > 0 && at[^1] - at[0] + 1 != at.Count)
            {
                failures.AppendLine($"goal {goal}: the round of {loop.Key} is not one block");
            }
        }
    }

    // "Predicate P is ordered by columns DESC which it lacks.": every column it lacks is a direction.
    private static bool OrderedByDirection(string message)
    {
        System.Text.RegularExpressions.Match match = System.Text.RegularExpressions.Regex.Match(message, "^Predicate .* is ordered by columns (.*) which it lacks\\.$");
        return match.Success && match.Groups[1].Value.Split(", ").All(static c => c is "DESC" or "ASC");
    }

    // A functor's copy, and the helper of a recursion (a copy in the reference), has its rules ordered by their Python
    // text in the reference: what it reads is compared as a set.
    private static string ReadsText(string relation, IEnumerable<string> reads, ProgramModel model) =>
        $"reads {relation}: {string.Join(", ", IsCopy(relation, model) ? reads.Order(StringComparer.Ordinal) : reads)}";

    // The CTEs of a statement follow the order its relations read them: a set where a copy is among them.
    private static string CtesText(string statement, IEnumerable<string> ctes, ProgramModel model)
    {
        var list = ctes.ToList();
        bool copy = IsCopy(statement, model) || list.Any(c => IsCopy(c, model));
        return $"  ctes {string.Join(", ", copy ? list.Order(StringComparer.Ordinal) : list)}";
    }

    private static bool IsCopy(string relation, ProgramModel model) =>
        relation.StartsWith("Helper(", StringComparison.Ordinal) || relation.Contains('#', StringComparison.Ordinal)
        || (!relation.Contains('(', StringComparison.Ordinal) && model.Predicates.ContainsKey(relation) && model.OriginOf(relation) != relation);

    [System.Text.RegularExpressions.GeneratedRegex(@"\b(Step|State|Level|Loop|Helper|Before|Converged)\(([^,)]+)")]
    private static partial System.Text.RegularExpressions.Regex Machinery();

    [System.Text.RegularExpressions.GeneratedRegex(@"\bHelper\(([^,)]+),[^)]*\)")]
    private static partial System.Text.RegularExpressions.Regex PhaseOfHelper();

    private static string Uncopied(string line) => System.Text.RegularExpressions.Regex.Replace(line, @"(_f\d+|#f\d+(f\d+)*)+", "");

    // The reference's dump keeps one entry per name: a copy's reads collapse onto its origin's.
    private static List<string> Distinct(List<string> lines) =>
        [.. lines.Where(static l => !l.StartsWith("reads ", StringComparison.Ordinal)).Concat(lines.Where(static l => l.StartsWith("reads ", StringComparison.Ordinal)).Distinct())];

    private static string How(Placement placement) =>
        placement switch
        {
            Placement.Shared => "cte",
            Placement.Expanded => "inline",
            Placement.External => "external",
            _ => "table",
        };

    // The dump writes a default table name as {"of": ref}, the name of a loop's table as {"of": what it holds first}.
    private static string TableText(JsonElement name, JsonElement overwrite, JsonElement copy, bool step)
    {
        string text = name.ValueKind == JsonValueKind.Object ? $"of:{name.GetProperty("of").GetString()}" : name.GetString()!;
        string copied = copy.ValueKind == JsonValueKind.Null || (!step && copy.GetString() == "stop") ? "" : copy.GetString()!;
        return $"{text} overwrite={overwrite.GetBoolean()} copy={copied}";
    }

    private static string TableText(StoredTable table, string key, ProgramModel model)
    {
        string text = table.Name == model.Annotations.Dataset + "." + key ? $"of:{key}" : table.Name;
        return $"{text} overwrite={table.Overwrite} copy={table.CopyTo ?? ""}";
    }

    private static void Compare(StringBuilder failures, string what, List<string> theirs, List<string> ours)
    {
        theirs.Sort(StringComparer.Ordinal);
        ours.Sort(StringComparer.Ordinal);
        if (theirs.SequenceEqual(ours))
        {
            return;
        }

        var missing = theirs.ToList();
        var extra = new List<string>();
        foreach (string line in ours)
        {
            if (!missing.Remove(line))
            {
                extra.Add(line);
            }
        }

        failures.AppendLine($"{what}:");
        missing.ForEach(m => failures.AppendLine($"  reference {m}"));
        extra.ForEach(e => failures.AppendLine($"  ours      {e}"));
    }

    // A conjunctive query as text, without its head and type hints, for the conservation test.
    internal static string Text(ConjunctiveQuery query, bool withHints)
    {
        var text = new StringBuilder();
        text.Append(query.Distinct ? "distinct " : "").Append("from [");
        text.AppendJoin(", ", query.Tables.Select(static t => $"{t.Relation.Key}({string.Join(",", t.Columns)})"));
        text.Append("] unnest [").AppendJoin(", ", query.Unnestings.Select(Term)).Append("] where [");
        text.AppendJoin(", ", query.Constraints.Where(c => withHints || !Lowering.IsHint(c)).Select(Term));
        text.Append("] select [").AppendJoin(", ", query.Select.Select(static c => $"{c.Field}{(c.IsAggregated ? "+" : "")}={Term(c.Term)}")).Append(']');
        return text.ToString();
    }

    private static string Term(QueryTerm term) =>
        (term switch
        {
            QueryColumn c => $"t{c.Up}.{c.Table}.{c.Field}",
            QueryUnnest u => $"u{u.Up}.{u.Index}",
            QueryVariable v => $"var {v.Name}",
            QueryLiteral l => $"{l.Kind}:{l.Text}",
            QueryList l => $"[{string.Join(", ", l.Elements.Select(Term))}]",
            QueryCall c => $"{c.Function}({string.Join(", ", c.Arguments.Select(static a => $"{a.Key}: {Term(a.Value)}"))})",
            QueryRecord r => $"{{{string.Join(", ", r.Fields.Select(static f => $"{f.Key}: {Term(f.Value)}"))}}}",
            QueryField f => $"{Term(f.Record)}.{f.Field}",
            QueryIf i => $"if({string.Join(", ", i.Branches.Select(static b => $"{Term(b.Key)} -> {Term(b.Value)}"))}; {Term(i.Otherwise)})",
            QuerySubquery { Query.Query: { } q } s => $"{(s.IsNegation ? "not" : "agg")}({Text(q, withHints: false)})",
            QuerySubquery s => $"{(s.IsNegation ? "not" : "agg")}(nil)",
            _ => term.GetType().Name,
        }) + (term.Type is { } type ? ":" + type.Render() : "");

    private static JsonElement Reference(string name)
    {
        Assert.True(name != Corpus.Missing, Corpus.Instructions);
        int slash = name.IndexOf('/', StringComparison.Ordinal);
        string path = Path.Combine(Corpus.ReferenceDirectory, "ra", name[..slash], name[(slash + 1)..] + ".json");
        Assert.True(File.Exists(path), "The reference's plans are missing. From the repository root, after dump_parse.py:\n"
            + "  python -X utf8 -B tools/reference/dump_ra.py");
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path), new JsonDocumentOptions { MaxDepth = 4096 });
        return document.RootElement.Clone();
    }
}
