using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Logicanet.Compiler.Core;
using Logicanet.Compiler.Model;
using Logicanet.Compiler.Queries;
using Logicanet.Compiler.Types;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Tests;

/// <summary>
/// Correspondence of rung 5 with the reference's rule structures: for every program of both corpora, typed as a DuckDB
/// program, every rule of every predicate compiled by itself (<c>SingleRuleSql</c> up to printing), in its phase for
/// the rules of recursive components, as dumped by <c>tools/reference/dump_cq.py</c> (report 09 §15.4).
/// </summary>
public sealed class QueriesCorrespondenceTests
{
    public static TheoryData<string> Programs() => Corpus.Names();

    [Theory]
    [MemberData(nameof(Programs))]
    public void RulesAreTheReferences(string name)
    {
        JsonElement expected = Reference(name);
        if (expected.GetProperty("outcome").GetString() is not ("typed" or "untyped") || Diverges(name))
        {
            return;
        }

        ProgramModel model = TypesCorrespondenceTests.Model(name);
        if (model.Recursion.Any(static c => c.Socratic || c.Neural) || model.Annotations.All("@NeuralTarget").Count > 0)
        {
            // Out of scope: socratic recursion (its final rule is a copy of the step); neural recursion and neural targets
            // (the reference rewrites the learned predicates and grounds the inputs of neural iterations).
            return;
        }

        var queries = new ConjunctiveQueries(model, ProgramTypes.Infer(model));
        var origin = new Dictionary<string, (string Who, string Phase)>(StringComparer.Ordinal);
        var helpers = new HashSet<string>(StringComparer.Ordinal);
        if (expected.TryGetProperty("origin", out JsonElement o))
        {
            foreach (JsonProperty p in o.EnumerateObject())
            {
                origin[p.Name] = (p.Value[0].GetString()!, p.Value[1].GetString()!);
            }

            foreach (JsonElement component in expected.GetProperty("recursion").EnumerateArray())
            {
                var visible = component.GetProperty("visible").EnumerateArray().Select(static v => v.GetString()!).ToHashSet(StringComparer.Ordinal);
                helpers.UnionWith(component.GetProperty("members").EnumerateArray().Select(static v => v.GetString()!).Where(m => !visible.Contains(m)));
            }
        }

        bool renumbered = expected.TryGetProperty("origin", out _) && model.Expanded.Clauses.Any(c => model.OriginOf(c.Predicate) != c.Predicate);
        HashSet<string> learned = Learned(model);
        var clausesOf = new Dictionary<string, List<Clause>>(StringComparer.Ordinal);
        foreach (Clause clause in model.Expanded.Clauses.Concat(model.Library.Clauses))
        {
            if (!clause.IsAnnotation)
            {
                if (!clausesOf.TryGetValue(clause.Predicate, out List<Clause>? list))
                {
                    list = [];
                    clausesOf[clause.Predicate] = list;
                }

                list.Add(clause);
            }
        }

        string Map(string p)
        {
            if (p == "nil" || !origin.TryGetValue(p, out var where))
            {
                return p;
            }

            if (helpers.Contains(where.Who))
            {
                return where.Phase is "template" or "read" ? p : $"Helper({where.Who},{where.Phase})";
            }

            return where.Phase switch
            {
                "portal" or "step" => $"State({where.Who})",
                "final" => where.Who,
                _ when where.Phase.StartsWith("level", StringComparison.Ordinal) => $"Level({where.Who},{where.Phase[5..]})",
                _ => p,
            };
        }

        var failures = new StringBuilder();
        var phases = new Dictionary<(string Who, string Phase), List<string>>();
        foreach (JsonElement predicate in expected.GetProperty("predicates").EnumerateArray())
        {
            string p = predicate.GetProperty("name").GetString()!;
            if (p.StartsWith("Nullified", StringComparison.Ordinal) || learned.Contains(p))
            {
                continue;
            }

            if (origin.TryGetValue(p, out var where))
            {
                if (where.Phase is "template" or "portal" or "read" || where.Phase.StartsWith("copy", StringComparison.Ordinal))
                {
                    continue;
                }

                if (!phases.TryGetValue(where, out List<string>? texts))
                {
                    texts = [];
                    phases[where] = texts;
                }

                foreach (JsonElement rule in predicate.GetProperty("rules").EnumerateArray())
                {
                    texts.Add(Canonical(rule, Map, where.Who));
                }

                continue;
            }

            if (!clausesOf.TryGetValue(p, out List<Clause>? clauses) || (renumbered && model.OriginOf(p) != p))
            {
                continue;
            }

            var theirs = predicate.GetProperty("rules").EnumerateArray().Select(r => Canonical(r, Map, p)).ToList();
            var ours = clauses.Select(c => Canonical(c, queries.Rule(new QueryContext(c, TypingPhase.Rule, 0, null)), model)).ToList();
            if (renumbered)
            {
                // Copies are numbered differently (E_f16 for E_f1): tables are compared by the predicate they copy.
                theirs = [.. theirs.Select(Uncopied)];
                ours = [.. ours.Select(Uncopied)];
            }

            if (model.OriginOf(p) != p)
            {
                // Functor copies: the reference orders a copy's rules by their Python text.
                theirs.Sort(StringComparer.Ordinal);
                ours.Sort(StringComparer.Ordinal);
            }

            Compare(failures, p, theirs, ours);
            CompareOutcome(failures, p, predicate.GetProperty("compile"), queries.PredicateError(p));
        }

        foreach (var ((who, phase), theirs) in phases)
        {
            var ours = new List<string>();
            foreach (Clause clause in clausesOf.GetValueOrDefault(who) ?? [])
            {
                foreach (QueryContext context in queries.ContextsOf(clause))
                {
                    // In flat recursion the final is a copy of the last level's rules and reads that level's helpers: the
                    // reference names that one copy of a helper after its last reader, the final.
                    if (helpers.Contains(who) && context.Phase == TypingPhase.Level && context.Level == LastLevel(model, context.Reader))
                    {
                        continue;
                    }

                    if (HelperRelation.PhaseName(context.Phase, context.Level) == phase)
                    {
                        ours.Add(Canonical(clause, queries.Rule(context), model));
                    }
                }
            }

            theirs.Sort(StringComparer.Ordinal);
            ours.Sort(StringComparer.Ordinal);
            if (renumbered)
            {
                // A functor's copy of a recursion: the reference lists the copy's rules under the origin's phases.
                ours = [.. ours.Where(text => !theirs.Remove(text))];
                theirs.Clear();
            }

            Compare(failures, $"{who} {phase}", theirs, ours);
        }

        Assert.True(failures.Length == 0, failures.ToString());
    }

    [Fact]
    public void TheLibraryIsTheReferences()
    {
        string path = Path.Combine(Corpus.ReferenceDirectory, "cq", "library_duckdb.json");
        Assert.True(File.Exists(path), "The reference's rule structures are missing (tools/reference/dump_cq.py).");
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path), new JsonDocumentOptions { MaxDepth = 4096 });
        ProgramModel model = ProgramModel.Build(CoreLowering.Lower(LogicaParser.ParseFile("@Engine(\"duckdb\");").Rules));
        var queries = new ConjunctiveQueries(model, ProgramTypes.Infer(model));
        var failures = new StringBuilder();
        foreach (JsonElement predicate in document.RootElement.EnumerateArray())
        {
            string p = predicate.GetProperty("name").GetString()!;
            var clauses = model.Library.Clauses.Where(c => c.Predicate == p).ToList();
            Compare(
                failures,
                p,
                [.. predicate.GetProperty("rules").EnumerateArray().Select(r => Canonical(r, static n => n, p))],
                [.. clauses.Select(c => Canonical(c, queries.Rule(new QueryContext(c, TypingPhase.Rule, 0, null)), model))]);
            CompareOutcome(failures, p, predicate.GetProperty("compile"), queries.PredicateError(p));
        }

        Assert.True(failures.Length == 0, failures.ToString());
    }

    // A predicate compiled as a whole: the same first error. The @OrderBy columns check belongs to rung 6.
    private static void CompareOutcome(StringBuilder failures, string predicate, JsonElement compile, LogicaCompileException? error)
    {
        string? theirs = compile.GetProperty("outcome").GetString() == "ok" ? null : compile.GetProperty("message").GetString();
        if (theirs is not null && theirs.Contains(" is ordered by columns ", StringComparison.Ordinal))
        {
            return;
        }

        if (error is not null && error.Message.Contains(RestError, StringComparison.Ordinal))
        {
            // ..rest after other fields (defect C3 of report 09): the reference prints BigQuery SQL or fails later.
            return;
        }

        if (theirs != error?.Message)
        {
            failures.Append(predicate).Append(" compiles:\n  reference: ").AppendLine(theirs ?? "ok").Append("  Logicanet: ").AppendLine(error?.Message ?? "ok");
        }
    }

    private static bool Diverges(string name) => name == "parse/integration_tests/socratic/sqlite_rec_depth.l";

    private static string Uncopied(string text) =>
        System.Text.RegularExpressions.Regex.Replace(text, "(\"p\":\"[^\"]*?)(_f\\d+)+\"", "$1\"");

    private static int LastLevel(ProgramModel model, string? member) =>
        member is not null && model.RecursionOf(member) is { Style: RecursionStyle.Iterative or RecursionStyle.Horizontal } c
            ? (c.Style == RecursionStyle.Iterative ? (int)c.Ignition!.Value : (int)c.Depth + 1) - 1
            : -1;

    private static HashSet<string> Learned(ProgramModel model)
    {
        var learned = new HashSet<string>(StringComparer.Ordinal);
        foreach (Annotation target in model.Annotations.All("@NeuralTarget"))
        {
            if (target.Arguments["learn"] is ListValue list)
            {
                learned.UnionWith(list.Elements.OfType<PredicateValue>().Select(static v => v.Predicate));
            }
        }

        return learned;
    }

    private static void Compare(StringBuilder failures, string what, List<string> theirs, List<string> ours)
    {
        // ..rest after other fields: the reference reads it with BigQuery's SELECT AS STRUCT ... EXCEPT, which DuckDB does
        // not have (defect C3 of report 09); Logicanet rejects it.
        if (theirs.Count == ours.Count && theirs.Zip(ours).All(static p =>
            p.First == p.Second || (p.First.Contains("SELECT AS STRUCT", StringComparison.Ordinal) && p.Second.Contains(RestError, StringComparison.Ordinal))))
        {
            return;
        }

        failures.Append(what).Append(": ").Append(theirs.Count).Append(" rules in the reference, ").Append(ours.Count).AppendLine(" in Logicanet");
        for (int i = 0; i < Math.Min(theirs.Count, ours.Count); i++)
        {
            if (theirs[i] != ours[i])
            {
                failures.Append("  reference: ").AppendLine(theirs[i]).Append("  Logicanet: ").AppendLine(ours[i]);
                return;
            }
        }

        failures.Append("  ").AppendLine(theirs.Count > ours.Count ? theirs[ours.Count] : ours[theirs.Count]);
    }

    // The reference's rule: machinery names mapped to Logicanet's relations, the head to its member, the error's kind
    // dropped.
    private static string Canonical(JsonElement rule, Func<string, string> map, string head)
    {
        JsonNode node = JsonNode.Parse(rule.GetRawText(), documentOptions: new JsonDocumentOptions { MaxDepth = 4096 })!;
        Strip(node, map);
        var obj = (JsonObject)node;
        if (obj["head"] is not null)
        {
            obj["head"] = head;
        }

        return node.ToJsonString();
    }

    private static void Strip(JsonNode? node, Func<string, string> map)
    {
        switch (node)
        {
            case JsonObject obj:
                if (obj["error"] is JsonObject error)
                {
                    error.Remove("type");
                }

                if (obj["p"] is JsonValue p && p.TryGetValue(out string? predicate))
                {
                    obj["p"] = map(predicate);
                }

                foreach (var (_, value) in obj.ToList())
                {
                    Strip(value, map);
                }

                break;
            case JsonArray array:
                foreach (JsonNode? item in array)
                {
                    Strip(item, map);
                }

                break;
        }
    }

    private const string RestError = "is read with ..rest after other fields";

    private static string Canonical(Clause clause, RuleQuery query, ProgramModel model)
    {
        var obj = new JsonObject { ["text"] = clause.FullText.Text.ToString() };
        Write(obj, query, model);
        return obj.ToJsonString();
    }

    // The key of a relation as the reference's names map to it; a flat recursion's last level shares its helpers with
    // the final.
    private static string Key(RelationRef relation, ProgramModel model) =>
        relation is HelperRelation { Phase: TypingPhase.Level } helper && model.RecursionOf(helper.Helper) is { } component
        && helper.Level == LastLevel(model, component.Order[0])
            ? $"Helper({helper.Helper},final)"
            : relation.Key;

    private static void Write(JsonObject obj, RuleQuery query, ProgramModel model)
    {
        if (query.IsNil)
        {
            obj["nil"] = true;
            return;
        }

        if (query.Query is { } q)
        {
            obj["head"] = q.Head;
            obj["distinct"] = q.Distinct;
            obj["tables"] = new JsonArray([.. q.Tables.Select(t => (JsonNode)new JsonObject
            {
                ["p"] = Key(t.Relation, model),
                ["fields"] = new JsonArray([.. t.Columns.Select(Field)]),
            })]);
            JsonNode? Term(QueryTerm term) => TermJson(term, model);
            obj["unnest"] = new JsonArray([.. q.Unnestings.Select(Term)]);
            obj["where"] = new JsonArray([.. q.Constraints.Select(Term)]);
            obj["select"] = new JsonArray([.. q.Select.Select(c => (JsonNode)new JsonArray(Field(c.Field), Term(c.Term)))]);
            if (q.Distinct)
            {
                obj["group"] = new JsonArray([.. q.GroupKeys.Select(Field)]);
            }
        }

        if (query.Error is { } e)
        {
            obj["error"] = new JsonObject { ["stage"] = query.Stage, ["message"] = e.Message };
        }
    }

    private static JsonNode Field(FieldKey key) => key.IsIndex ? JsonValue.Create(key.Index) : JsonValue.Create(key.Name);

    private static JsonNode? TermJson(QueryTerm term, ProgramModel model)
    {
        JsonNode? node = UntypedJson(term, model);
        if (term.Type is { } type && node is JsonObject obj)
        {
            obj["t"] = type.Render();
        }

        return node;
    }

    private static JsonNode? UntypedJson(QueryTerm term, ProgramModel model)
    {
        JsonNode? Term(QueryTerm t) => TermJson(t, model);
        return term switch
        {
            QueryColumn c => new JsonObject { ["col"] = new JsonArray(c.Up, c.Table, Field(c.Field)) },
            QueryUnnest u => new JsonObject { ["unnest"] = new JsonArray(u.Up, u.Index) },
            QueryVariable v => new JsonObject { ["var"] = v.Name },
            QueryLiteral { Kind: "null" } => new JsonObject { ["null"] = 1 },
            QueryLiteral l => new JsonObject { [l.Kind] = l.Text },
            QueryList l => new JsonObject { ["list"] = new JsonArray([.. l.Elements.Select(Term)]) },
            QueryCall c => new JsonObject
            {
                ["call"] = c.Function,
                ["args"] = new JsonArray([.. c.Arguments.Select(a => (JsonNode)new JsonArray(Field(a.Key), Term(a.Value)))]),
            },
            QueryRecord r => new JsonObject { ["record"] = new JsonArray([.. r.Fields.Select(a => (JsonNode)new JsonArray(Field(a.Key), Term(a.Value)))]) },
            QueryField f => new JsonObject { ["field"] = new JsonArray(Term(f.Record), Field(f.Field)) },
            QueryIf i => new JsonObject
            {
                ["if"] = new JsonArray([.. i.Branches.Select(b => (JsonNode)new JsonArray(Term(b.Key), Term(b.Value)))]),
                ["else"] = Term(i.Otherwise),
            },
            QuerySubquery s => new JsonObject { ["combine"] = s.Query is null ? null : Subquery(s.Query, model) },
            _ => throw new ArgumentException($"Unexpected term {term.GetType().Name}.", nameof(term)),
        };
    }

    private static JsonObject Subquery(RuleQuery query, ProgramModel model)
    {
        var obj = new JsonObject();
        Write(obj, query, model);
        return obj;
    }

    private static JsonElement Reference(string name)
    {
        Assert.True(name != Corpus.Missing, Corpus.Instructions);
        int slash = name.IndexOf('/', StringComparison.Ordinal);
        string path = Path.Combine(Corpus.ReferenceDirectory, "cq", name[..slash], name[(slash + 1)..] + ".json");
        Assert.True(File.Exists(path), "The reference's rule structures are missing. From the repository root, after dump_parse.py:\n"
            + "  python -X utf8 -B tools/reference/dump_cq.py --logica D:/repos/logica --out artifacts/reference/cq");
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path), new JsonDocumentOptions { MaxDepth = 4096 });
        return document.RootElement.Clone();
    }
}
