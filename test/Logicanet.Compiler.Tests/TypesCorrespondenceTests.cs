using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using Logicanet.Compiler.Core;
using Logicanet.Compiler.Model;
using Logicanet.Compiler.Types;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Tests;

/// <summary>
/// Correspondence of rung 4 with the reference's type inference: for every program of both corpora, typed as a DuckDB
/// program, the outcome (and the message of a type error), every predicate's signature, the types of every expression
/// of every rule (as the reference's typed syntax tree in JSON), per phase for the rules of recursive components, and
/// the record type definitions, as dumped by <c>tools/reference/dump_types.py</c> (report 08 §13.7).
/// </summary>
public sealed class TypesCorrespondenceTests
{
    private static readonly Lazy<ImmutableArray<string>> StandardLibrary = new(LoadLibrary);

    public static TheoryData<string> Programs() => Corpus.Names();

    // Errors the reference raises while it builds the program, from passes Logicanet has not ported yet.
    private static readonly string[] LaterRungs =
    [
        "Socrates only supports distinct denoted rules.",
        "Semigroup not defined as a UDF",
    ];

    [Theory]
    [MemberData(nameof(Programs))]
    public void OutcomeIsTheReferences(string name)
    {
        JsonElement expected = Reference(name);
        string outcome = expected.GetProperty("outcome").GetString()!;
        string? message = expected.TryGetProperty("message", out JsonElement m) ? m.GetString() : null;
        ProgramTypes? types = null;
        LogicaCompileException? error = null;
        try
        {
            types = ProgramTypes.Infer(Model(name));
        }
        catch (LogicaCompileException e)
        {
            error = e;
        }

        switch (outcome)
        {
            case "typed" when Diverges(name):
                break;
            case "typed":
                Assert.True(error is null, error?.Message);
                Assert.True(types!.IsTyped);
                break;
            case "untyped":
                Assert.True(error is null, error?.Message);
                Assert.False(types!.IsTyped);
                break;
            case "type_error" when FixedDefects.CallsAnalytic(name) && message!.Contains("simultaneously", StringComparison.Ordinal):
                // F6: the reference's error comes from an analytic function's column lists; Logicanet types it.
                Assert.True(error is null, error?.Message);
                break;
            case "type_error":
                Assert.True(error is not null, "The reference finds a type error:\n" + message);
                Assert.Equal(message, error.Message);
                break;
            case "crash":
                // The reference fails with a Python error (a defect, report 08 §14): Logicanet types the program or
                // reports an error.
                break;
            default:
                if (error is null)
                {
                    Assert.Contains(LaterRungs, later => message!.StartsWith(later, StringComparison.Ordinal));
                }
                else
                {
                    Assert.Equal(message, error.Message);
                }

                break;
        }
    }

    [Theory]
    [MemberData(nameof(Programs))]
    public void SignaturesAreTheReferences(string name)
    {
        if (Typed(name) is not var (expected, model, types))
        {
            return;
        }

        bool renumbered = Renumbered(expected, model);
        ImmutableHashSet<string> restAfterFields = FixedDefects.RestAfterFields(model);
        var reference = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (JsonElement signature in expected.GetProperty("signatures").EnumerateArray())
        {
            reference[signature[0].GetString()!] = signature;
        }

        var failures = new StringBuilder();
        foreach (var (predicate, signature) in types.Signatures.OrderBy(static s => s.Key, StringComparer.Ordinal))
        {
            if ((renumbered && model.OriginOf(predicate) != predicate) || restAfterFields.Contains(predicate))
            {
                continue;
            }

            if (!reference.TryGetValue(predicate, out JsonElement theirs))
            {
                failures.Append(predicate).Append(": no signature in the reference; Logicanet: ").AppendLine(signature.Render());
                continue;
            }

            string mine = "[" + string.Join(",", signature.Fields.Select(f =>
                $"[{Quote(f.Key.IsIndex ? "#" + f.Key : f.Key.Name)},{Canonical(TypedRuleJson.TypeJson(f.Value))}]")) + "]";
            string their = Canonical(theirs[1]);
            if (mine != their || signature.Render() != theirs[2].GetString())
            {
                failures.Append(predicate).Append(":\n  reference: ").Append(theirs[2].GetString()).Append(' ').AppendLine(their)
                    .Append("  Logicanet: ").Append(signature.Render()).Append(' ').AppendLine(mine);
            }
        }

        Assert.True(failures.Length == 0, failures.ToString());
    }

    [Theory]
    [MemberData(nameof(Programs))]
    public void RulesAreTheReferences(string name)
    {
        if (Typed(name) is not var (expected, model, types))
        {
            return;
        }

        bool renumbered = Renumbered(expected, model);
        HashSet<string> learned = Learned(model);
        ImmutableHashSet<string> restAfterFields = FixedDefects.RestAfterFields(model);

        // The reference's rules by head; recursive components are compared by phase (PhasesAreTheReferences).
        var reference = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (JsonElement rule in expected.GetProperty("rules").EnumerateArray())
        {
            Add(reference, rule[0].GetString()!, renumbered ? Anonymous(rule[1].GetString()!) : rule[1].GetString()!);
        }

        var mine = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        ImmutableArray<string> library = StandardLibrary.Value;
        bool standard = expected.GetProperty("library").ValueKind == JsonValueKind.String;
        var libraryTexts = new List<string>();
        foreach (RuleTyping typing in types.Typings)
        {
            if (typing.Phase != TypingPhase.Rule)
            {
                continue;
            }

            string text = TypedRuleJson.Write(typing);
            if (IsLibrary(typing.Clause))
            {
                libraryTexts.Add(text);
                continue;
            }

            string predicate = typing.Clause.Predicate;
            if (learned.Contains(predicate) || (renumbered && model.OriginOf(predicate) != predicate) || restAfterFields.Contains(predicate))
            {
                continue;
            }

            Add(mine, predicate, renumbered ? Anonymous(text) : text);
        }

        var failures = new StringBuilder();
        foreach (var (predicate, texts) in mine.OrderBy(static p => p.Key, StringComparer.Ordinal))
        {
            Compare(failures, predicate, reference.GetValueOrDefault(predicate) ?? [], texts);
        }

        if (standard)
        {
            Compare(failures, "(library)", [.. library], libraryTexts);
        }

        Assert.True(failures.Length == 0, failures.ToString());
    }

    [Theory]
    [MemberData(nameof(Programs))]
    public void PhasesAreTheReferences(string name)
    {
        if (Typed(name) is not var (expected, model, types) || !expected.TryGetProperty("by_origin", out JsonElement byOrigin))
        {
            return;
        }

        bool renumbered = Renumbered(expected, model);
        var mine = new Dictionary<string, Dictionary<string, List<string>>>(StringComparer.Ordinal);
        foreach (RuleTyping typing in types.Typings)
        {
            string? phase = typing.Phase switch
            {
                TypingPhase.Template => "template",
                TypingPhase.Step => "step",
                TypingPhase.Level => "level" + typing.Level,
                TypingPhase.Final => "final",
                _ => null,
            };
            if (phase is null)
            {
                continue;
            }

            if (!mine.TryGetValue(typing.Clause.Predicate, out var phases))
            {
                phases = new Dictionary<string, List<string>>(StringComparer.Ordinal);
                mine[typing.Clause.Predicate] = phases;
            }

            Add(phases, phase, Anonymous(TypedRuleJson.Write(typing)));
        }

        var failures = new StringBuilder();
        foreach (JsonProperty member in byOrigin.EnumerateObject())
        {
            foreach (JsonProperty phase in member.Value.EnumerateObject())
            {
                if (phase.Name == "portal" || phase.Name.StartsWith("copy", StringComparison.Ordinal))
                {
                    // The portal is machinery Logicanet does not have; a user functor's copy is a component of its own.
                    continue;
                }

                if (phase.Name == "final" && model.RecursionOf(member.Name) is { Socratic: true })
                {
                    // Socratic recursion's final P is the copy rule P(...) :- P_diamond(...): out of scope.
                    continue;
                }

                List<string> theirs = [.. phase.Value.EnumerateArray().Select(static t => Anonymous(t.GetString()!))];
                List<string> ours = mine.GetValueOrDefault(member.Name)?.GetValueOrDefault(phase.Name) ?? [];
                if (renumbered)
                {
                    // The reference lists some of the user's copies under a member's phase: every typing of
                    // Logicanet's must be among the reference's.
                    theirs = [.. theirs];
                    ours = [.. ours.Where(text => !theirs.Remove(text))];
                    theirs.Clear();
                }

                Compare(failures, $"{member.Name} {phase.Name}", theirs, ours);
            }
        }

        Assert.True(failures.Length == 0, failures.ToString());
    }

    [Theory]
    [MemberData(nameof(Programs))]
    public void DefinitionsAreTheReferences(string name)
    {
        if (Typed(name) is not var (expected, model, types))
        {
            return;
        }

        string Pair(string rendered, string statement) => rendered + " => " + statement;
        List<string> theirs = [.. expected.GetProperty("definitions").EnumerateArray()
            .Select(d => Pair(d[0].GetString()!, d[1].GetString()!)).Order(StringComparer.Ordinal)];
        List<string> ours = [.. types.Definitions.Select(d => Pair(d.Key, d.Value)).Order(StringComparer.Ordinal)];
        if (!FixedDefects.RestAfterFields(model).IsEmpty)
        {
            // C3 fixed: a record type the reference derives from ..r after other fields has those fields too.
            return;
        }

        if (model.Recursion.Any(static c => c.Fixpoint))
        {
            // The reference detects a fixpoint with rules of its own (P_before, P_fixpoint: Array{...} == Array{...}),
            // whose record types Logicanet, which detects it in the backend, does not have.
            Assert.Empty(ours.Except(theirs, StringComparer.Ordinal));
            return;
        }

        Assert.Equal(theirs, ours);
        if (!expected.TryGetProperty("by_origin", out _))
        {
            Assert.Equal(expected.GetProperty("preamble").GetString(), types.Preamble);
        }
    }

    // The reference's machinery names are mapped back to the members they copy, but its level 0 reads nil where
    // Logicanet keeps the member: predicate names do not take part in the comparison of phases.
    private static string Anonymous(string text) =>
        System.Text.RegularExpressions.Regex.Replace(text, "\"predicate_name\": \"[^\"]*\"", "\"predicate_name\": \"\"");

    private static void Add(Dictionary<string, List<string>> map, string key, string value)
    {
        if (!map.TryGetValue(key, out List<string>? list))
        {
            list = [];
            map[key] = list;
        }

        list.Add(value);
    }

    private static void Compare(StringBuilder failures, string what, List<string> theirs, List<string> ours)
    {
        var missing = new List<string>(theirs);
        var extra = new List<string>();
        foreach (string text in ours)
        {
            if (!missing.Remove(text))
            {
                extra.Add(text);
            }
        }

        if (missing.Count > 0 || extra.Count > 0)
        {
            failures.Append(what).Append(": ").Append(missing.Count).Append(" rules only in the reference, ")
                .Append(extra.Count).AppendLine(" only in Logicanet");
            failures.Append(FirstDifference(missing.FirstOrDefault(), extra.FirstOrDefault())).AppendLine();
        }
    }

    private static string FirstDifference(string? theirs, string? ours)
    {
        if (theirs is null || ours is null)
        {
            return "  " + (theirs ?? ours ?? string.Empty)[..Math.Min(4000, (theirs ?? ours ?? string.Empty).Length)];
        }

        string[] a = theirs.Split('\n');
        string[] b = ours.Split('\n');
        for (int i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            if (a[i] != b[i])
            {
                int from = Math.Max(0, i - 12);
                return $"  at line {i}:\n  reference: {string.Join("\n  ", a[from..Math.Min(a.Length, i + 4)])}\n  Logicanet: {string.Join("\n  ", b[from..Math.Min(b.Length, i + 4)])}";
            }
        }

        return $"  lengths {a.Length} and {b.Length}";
    }

    private static bool IsLibrary(Clause clause) => DuckDbLibrary.Program.Clauses.Contains(clause, ReferenceEqualityComparer.Instance);

    private static ImmutableArray<string> LoadLibrary()
    {
        string path = Path.Combine(Corpus.ReferenceDirectory, "types", "library_duckdb.json");
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
        return [.. document.RootElement.EnumerateArray().Select(static r => r[1].GetString()!)];
    }

    private static (JsonElement Expected, ProgramModel Model, ProgramTypes Types)? Typed(string name)
    {
        JsonElement expected = Reference(name);
        if (expected.GetProperty("outcome").GetString() != "typed" || Diverges(name))
        {
            return null;
        }

        ProgramModel model = Model(name);
        return (expected, model, ProgramTypes.Infer(model));
    }

    // Socratic recursion is out of scope. The reference unfolds this program's recursive predicate Num and checks
    // distinct afterwards, against the library's Num; Logicanet checks the program as written and rejects it.
    private static bool Diverges(string name) => name == "parse/integration_tests/socratic/sqlite_rec_depth.l";

    // The reference expands functors after it unfolds recursion and numbers the copies its machinery makes with the
    // user's (E_f16 for Logicanet's E_f1): in a program with both, copies are not compared by name.
    private static bool Renumbered(JsonElement expected, ProgramModel model) =>
        expected.TryGetProperty("by_origin", out _) && IsCopy(model, model.Expanded.Clauses.Select(static c => c.Predicate));

    private static bool IsCopy(ProgramModel model, IEnumerable<string> predicates) =>
        predicates.Any(p => model.OriginOf(p) != p);

    // The predicates a @NeuralTarget learns: the reference rewrites their rules (out of scope, report 04).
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

    /// <summary>The program as a DuckDB program: every <c>@Engine</c>'s engine replaced by <c>"duckdb"</c>, as the dump
    /// does.</summary>
    internal static ProgramModel Model(string name) => DuckDbModel(Corpus.Parse(name).Rules);

    /// <summary>The model of a program typed as a DuckDB program: every <c>@Engine</c> says <c>duckdb</c>;
    /// <paramref name="change"/> edits its core program first.</summary>
    internal static ProgramModel DuckDbModel(IReadOnlyList<Rule> rules, Func<CoreProgram, CoreProgram>? change = null)
    {
        CoreProgram core = CoreLowering.Lower(rules);
        if (change is not null)
        {
            core = change(core);
        }

        var clauses = core.Clauses.Select(static clause =>
            clause.Predicate == "@Engine" && clause.Head.Items is [{ Value: StringTerm engine } first, ..]
                ? clause with { Head = new Arguments(clause.Head.Items.SetItem(0, first with { Value = new StringTerm("duckdb", engine.Heritage) })) }
                : clause);
        return ProgramModel.Build(new CoreProgram([.. clauses]));
    }

    private static JsonElement Reference(string name)
    {
        Assert.True(name != Corpus.Missing, Corpus.Instructions);
        int slash = name.IndexOf('/', StringComparison.Ordinal);
        string path = Path.Combine(Corpus.ReferenceDirectory, "types", name[..slash], name[(slash + 1)..] + ".json");
        Assert.True(File.Exists(path), "The reference's types are missing. From the repository root, after dump_parse.py:\n"
            + "  python -X utf8 -B tools/reference/dump_types.py --logica D:/repos/logica --out artifacts/reference/types");
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
        return document.RootElement.Clone();
    }

    private static string Quote(string text) => JsonSerializer.Serialize(text);

    private static string Canonical(JsonElement element) =>
        element.ValueKind switch
        {
            JsonValueKind.String => Quote(element.GetString()!),
            JsonValueKind.Array => "[" + string.Join(",", element.EnumerateArray().Select(Canonical)) + "]",
            JsonValueKind.Object => "{" + string.Join(",", element.EnumerateObject().OrderBy(static p => p.Name, StringComparer.Ordinal)
                .Select(p => Quote(p.Name) + ":" + Canonical(p.Value))) + "}",
            _ => element.GetRawText(),
        };

    private static string Canonical(object value) =>
        value switch
        {
            string text => Quote(text),
            IEnumerable<KeyValuePair<string, object>> members => "{" + string.Join(",", members.OrderBy(static p => p.Key, StringComparer.Ordinal)
                .Select(p => Quote(p.Key) + ":" + Canonical(p.Value))) + "}",
            System.Collections.IEnumerable items => "[" + string.Join(",", items.Cast<object>().Select(Canonical)) + "]",
            _ => throw new ArgumentException($"Unexpected {value.GetType().Name}.", nameof(value)),
        };
}
