using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Logicanet.Compiler.Algebra;
using Logicanet.Compiler.Model;
using Logicanet.Compiler.Sql;
using Logicanet.Compiler.Types;

namespace Logicanet.Compiler.Tests;

/// <summary>
/// Correspondence of rung 7 on results (report 11 §5.4): every goal the reference runs on DuckDB (every predicate of
/// every program of both corpora, typed as a DuckDB program, as <c>tools/reference/dump_results.py --goals own</c>
/// recorded it on DuckDB 1.5.2) is compiled by Logicanet, run on DuckDB 2.0.1 through DuckDB.NET, and compared:
/// header, column types, and rows as a bag, or in order when the goal has <c>@OrderBy</c>.
/// </summary>
public sealed partial class ResultsCorrespondenceTests
{
    public static TheoryData<string> Programs() => Corpus.Names();

    [Theory]
    [MemberData(nameof(Programs))]
    public void ResultsAreTheReferences(string name)
    {
        if (Reference(name) is not { } expected)
        {
            return;
        }

        var goals = expected.GetProperty("goals").EnumerateArray().Where(static g => g.GetProperty("outcome").GetString() == "ok").ToList();
        if (goals.Count == 0)
        {
            return;
        }

        ProgramModel model = TypesCorrespondenceTests.Model(name);
        ProgramTypes types = ProgramTypes.Infer(model);
        var compiler = new SqlCompiler(model, types, new ProgramAlgebra(model, types));
        var failures = new StringBuilder();
        foreach (JsonElement goal in goals)
        {
            Compare(failures, compiler, goal);
        }

        Assert.True(failures.Length == 0, failures.ToString());
    }

    internal static void Compare(StringBuilder failures, SqlCompiler compiler, JsonElement goal)
    {
        string name = goal.GetProperty("goal").GetString()!;
        ExecutionPlan plan = compiler.Compile(name);
        if (plan.Error is not null)
        {
            failures.AppendLine($"goal {name}: ours fails to compile: {plan.Error.Message}");
            return;
        }

        string[] header;
        string[] types;
        List<JsonElement[]> rows;
        using (var host = new DuckDbHost())
        {
            try
            {
                PlanRunner.Run(plan, host);
                (header, types, rows) = host.Query(SqlPrinter.Print(plan.Result!));
            }
            catch (Exception e) when (e is not Xunit.Sdk.XunitException)
            {
                failures.AppendLine($"goal {name}: ours fails to run: {e.Message}\n{Indent(plan.Script())}");
                return;
            }
        }

        string[] theirHeader = [.. goal.GetProperty("header").EnumerateArray().Select(static h => h.GetString()!)];
        string[] theirTypes = [.. goal.GetProperty("types").EnumerateArray().Select(static t => TypeText(t.GetString()!))];
        if (!theirHeader.SequenceEqual(header) || !theirTypes.SequenceEqual(types.Select(TypeText)))
        {
            failures.AppendLine($"goal {name}:\n  reference {string.Join(", ", theirHeader.Zip(theirTypes, static (h, t) => $"{h} {t}"))}"
                + $"\n  ours      {string.Join(", ", header.Zip(types, static (h, t) => $"{h} {t}"))}\n{Indent(plan.Script())}");
            return;
        }

        string second = goal.TryGetProperty("second", out JsonElement s) ? s.GetString() ?? "same" : "same";
        if (second == "differs" || (goal.TryGetProperty("volatile", out JsonElement v) && v.GetBoolean()))
        {
            // The reference's two runs differ, or the goal calls a volatile function: header and types only
            // (decision of 2026-12-14 on volatile functions).
            return;
        }

        bool sortLists = second == "lists";
        DuckType[] parsed = [.. types.Select(ParseType)];
        List<string> theirs = [.. goal.GetProperty("rows").EnumerateArray().Select(r => Row([.. r.EnumerateArray()], parsed, sortLists))];
        List<string> ours = [.. rows.Select(r => Row(r, parsed, sortLists))];
        bool ordered = goal.TryGetProperty("ordered", out JsonElement o) && o.GetBoolean() && second != "order!";
        if (!ordered)
        {
            theirs.Sort(StringComparer.Ordinal);
            ours.Sort(StringComparer.Ordinal);
        }

        if (!theirs.SequenceEqual(ours))
        {
            int at = Enumerable.Range(0, Math.Min(theirs.Count, ours.Count)).FirstOrDefault(i => theirs[i] != ours[i], Math.Min(theirs.Count, ours.Count));
            failures.AppendLine($"goal {name}: rows differ ({theirs.Count} against {ours.Count}{(ordered ? ", ordered" : "")}), first at {at}:"
                + $"\n  reference {(at < theirs.Count ? theirs[at] : "-")}\n  ours      {(at < ours.Count ? ours[at] : "-")}\n{Indent(plan.Script())}");
        }
    }

    // A type as both versions print it: 2.0.1 quotes more field names ("distance") and prints a NULL column "NULL",
    // which the Python client of 1.5.2 calls NULL and a result holds as INTEGER (report 11 §5.4).
    private static string TypeText(string type)
    {
        string unquoted = QuotedName().Replace(type, "$1");
        return unquoted is "NULL" ? "INTEGER" : unquoted;
    }

    [GeneratedRegex(@"""(\w+)""")]
    private static partial Regex QuotedName();

    private static string Indent(string script) =>
        "    " + (script.Length > 4000 ? script[..4000] + "\n…" : script).Replace("\n", "\n    ", StringComparison.Ordinal);

    private static string Row(JsonElement[] cells, DuckType[] types, bool sortLists) =>
        string.Join(" | ", cells.Select((c, i) => Canon(c, types[i], sortLists)));

    private abstract record DuckType;

    private sealed record AtomType(string Name) : DuckType;

    private sealed record ListType(DuckType Element) : DuckType;

    private sealed record StructType((string Name, DuckType Type)[] Fields) : DuckType;

    private static DuckType ParseType(string type)
    {
        type = type.Trim();
        if (type.EndsWith(']'))
        {
            return new ListType(ParseType(type[..type.LastIndexOf('[')]));
        }

        if (type.StartsWith("STRUCT(", StringComparison.OrdinalIgnoreCase) && type.EndsWith(')'))
        {
            var fields = new List<(string, DuckType)>();
            foreach (string part in SplitTop(type[7..^1]))
            {
                string field;
                string rest;
                if (part.StartsWith('"'))
                {
                    int end = part.IndexOf('"', 1);
                    field = part[1..end];
                    rest = part[(end + 1)..];
                }
                else
                {
                    int space = part.IndexOf(' ');
                    field = part[..space];
                    rest = part[(space + 1)..];
                }

                fields.Add((field, ParseType(rest)));
            }

            return new StructType([.. fields]);
        }

        return new AtomType(Parenthesised().Replace(type, string.Empty).ToUpperInvariant());
    }

    [GeneratedRegex(@"\(.*\)$")]
    private static partial Regex Parenthesised();

    private static List<string> SplitTop(string text)
    {
        var parts = new List<string>();
        int depth = 0;
        int start = 0;
        bool quote = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '"')
            {
                quote = !quote;
            }
            else if (quote)
            {
                continue;
            }
            else if (c is '(' or '[')
            {
                depth++;
            }
            else if (c is ')' or ']')
            {
                depth--;
            }
            else if (c == ',' && depth == 0)
            {
                parts.Add(text[start..i].Trim());
                start = i + 1;
            }
        }

        parts.Add(text[start..].Trim());
        return parts;
    }

    // A value as canonical text by its column's type: the oracle's JSON (resultlib.Encode) and DuckDB's to_json agree
    // on it (report 11 §5.3, §5.4).
    private static string Canon(JsonElement value, DuckType type, bool sortLists)
    {
        if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return "null";
        }

        switch (type)
        {
            case ListType list:
            {
                var elements = value.EnumerateArray().Select(e => Canon(e, list.Element, sortLists)).ToList();
                if (sortLists)
                {
                    elements.Sort(StringComparer.Ordinal);
                }

                return "[" + string.Join(",", elements) + "]";
            }

            case StructType record:
                return "{" + string.Join(",", record.Fields.Select(f =>
                    f.Name + ":" + (value.TryGetProperty(f.Name, out JsonElement e) ? Canon(e, f.Type, sortLists) : "?"))) + "}";
            case AtomType { Name: "TINYINT" or "SMALLINT" or "INTEGER" or "BIGINT" or "HUGEINT" or "UTINYINT" or "USMALLINT" or "UINTEGER" or "UBIGINT" or "UHUGEINT" }:
                return value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetRawText();
            case AtomType { Name: "FLOAT" or "DOUBLE" or "REAL" }:
                return value.ValueKind == JsonValueKind.String
                    ? "f:" + value.GetString()!.ToUpperInvariant()
                    : "f:" + value.GetDouble().ToString("G12", CultureInfo.InvariantCulture);
            case AtomType { Name: "DECIMAL" }:
                return Decimal(value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetRawText());
            case AtomType { Name: "BOOLEAN" }:
                return value.GetBoolean() ? "true" : "false";
            case AtomType { Name: var n } when n.StartsWith("TIMESTAMP", StringComparison.Ordinal) || n is "DATE" or "TIME":
            {
                string text = value.GetString()!;
                return text.Contains('.', StringComparison.Ordinal) ? text.TrimEnd('0').TrimEnd('.') : text;
            }

            default:
                return value.ValueKind == JsonValueKind.String ? JsonSerializer.Serialize(value.GetString()) : value.GetRawText();
        }
    }

    private static string Decimal(string text)
    {
        decimal parsed = decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
        return "d:" + parsed.ToString("0.############################", CultureInfo.InvariantCulture);
    }

    internal static JsonElement? Reference(string name)
    {
        Assert.True(name != Corpus.Missing, Corpus.Instructions);
        int slash = name.IndexOf('/', StringComparison.Ordinal);
        string directory = Path.Combine(Corpus.ReferenceDirectory, "results-own");
        Assert.True(Directory.Exists(directory), "The reference's results are missing. From the repository root, after dump_parse.py:\n"
            + "  python -X utf8 -B tools/reference/dump_results.py --goals own --out artifacts/reference/results-own");
        string path = Path.Combine(directory, name[..slash], name[(slash + 1)..] + ".json");
        if (!File.Exists(path))
        {
            return null;
        }

        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path), new JsonDocumentOptions { MaxDepth = 4096 });
        return document.RootElement.Clone();
    }
}
