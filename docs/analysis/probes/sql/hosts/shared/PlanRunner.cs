// Prototype of a test host for rung 7 (report 11 §4): runs a plan of the results oracle (out/results/**.json, key
// "plan": the reference's SQL) on a DuckDB host by the loop rule of report 10 §4.3 and compares the rows with the
// oracle's. Host-neutral: a host implements ISqlHost.
using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HostProbe;

/// <summary>What a test needs from a DuckDB host: statements without rows, and a query's rows.</summary>
public interface ISqlHost : IDisposable
{
    string Name { get; }

    /// <summary>One or more statements; no rows are read.</summary>
    void Execute(string sql);

    /// <summary>One statement; column names and rows. A value is null, bool, an integer type, double, float, decimal,
    /// string, DateTime, a non-generic IList (LIST) or an IDictionary with string keys (STRUCT, in field order).</summary>
    (string[] Columns, List<object?[]> Rows) Query(string sql);
}

public abstract record DuckT;
public sealed record Atom(string Name) : DuckT;
public sealed record ListT(DuckT Element) : DuckT;
public sealed record StructT((string Name, DuckT Type)[] Fields) : DuckT;

public static class Oracle
{
    public static DuckT ParseType(string t)
    {
        t = t.Trim();
        if (t.EndsWith(']')) return new ListT(ParseType(t[..t.LastIndexOf('[')]));
        if (t.StartsWith("STRUCT(", StringComparison.OrdinalIgnoreCase) && t.EndsWith(')'))
        {
            var fields = new List<(string, DuckT)>();
            foreach (string part in SplitTop(t[7..^1]))
            {
                string name, rest;
                if (part.StartsWith('"')) { int end = part.IndexOf('"', 1); name = part[1..end]; rest = part[(end + 1)..]; }
                else { int sp = part.IndexOf(' '); name = part[..sp]; rest = part[(sp + 1)..]; }
                fields.Add((name, ParseType(rest)));
            }
            return new StructT(fields.ToArray());
        }
        return new Atom(Regex.Replace(t, @"\(.*\)$", "").ToUpperInvariant());
    }

    private static List<string> SplitTop(string s)
    {
        var parts = new List<string>(); int depth = 0, start = 0; bool quote = false;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '"') quote = !quote;
            else if (quote) continue;
            else if (c is '(' or '[') depth++;
            else if (c is ')' or ']') depth--;
            else if (c == ',' && depth == 0) { parts.Add(s[start..i].Trim()); start = i + 1; }
        }
        parts.Add(s[start..].Trim());
        return parts;
    }

    private static bool IsInt(string n) => n is "TINYINT" or "SMALLINT" or "INTEGER" or "BIGINT" or "HUGEINT" or "UTINYINT" or "USMALLINT" or "UINTEGER" or "UBIGINT" or "UHUGEINT";
    private static bool IsFloat(string n) => n is "FLOAT" or "DOUBLE" or "REAL";

    private static string Float(double d) =>
        double.IsNaN(d) ? "f:NaN" : double.IsPositiveInfinity(d) ? "f:Infinity" : double.IsNegativeInfinity(d) ? "f:-Infinity"
        : "f:" + d.ToString("G12", CultureInfo.InvariantCulture);

    private static string Decimal(string text)
    {
        if (text.Contains('.')) text = text.TrimEnd('0').TrimEnd('.');
        if (text.StartsWith('.')) text = "0" + text;
        if (text.StartsWith("-.")) text = "-0" + text[1..];
        return "d:" + (text is "" or "-0" or "-" ? "0" : text);
    }

    private static string Quote(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    private static string Time(string text) => text.Contains('.') ? text.TrimEnd('0').TrimEnd('.') : text;

    /// <summary>The oracle's JSON value (resultlib.Encode) in a canonical text, by the column's type.</summary>
    public static string Canon(JsonElement v, DuckT t)
    {
        if (v.ValueKind == JsonValueKind.Null) return "null";
        switch (t)
        {
            case ListT l: return "[" + string.Join(",", v.EnumerateArray().Select(e => Canon(e, l.Element))) + "]";
            case StructT s:
                return "{" + string.Join(",", s.Fields.Select(f => f.Name + ":" + (v.TryGetProperty(f.Name, out JsonElement e) ? Canon(e, f.Type) : "?"))) + "}";
            case Atom a when IsInt(a.Name): return v.ValueKind == JsonValueKind.String ? v.GetString()! : v.GetRawText();
            case Atom a when IsFloat(a.Name):
                return v.ValueKind == JsonValueKind.String ? "f:" + v.GetString() : Float(v.GetDouble());
            case Atom { Name: "DECIMAL" }: return Decimal(v.ValueKind == JsonValueKind.String ? v.GetString()! : v.GetRawText());
            case Atom { Name: "BOOLEAN" }: return v.GetBoolean() ? "true" : "false";
            case Atom a when a.Name.StartsWith("TIMESTAMP") || a.Name is "DATE" or "TIME": return Time(v.GetString()!);
            default: return v.ValueKind == JsonValueKind.String ? Quote(v.GetString()!) : v.GetRawText();
        }
    }

    /// <summary>A host's value in the same canonical text.</summary>
    public static string Canon(object? v, DuckT t)
    {
        if (v is null or DBNull) return "null";
        switch (t)
        {
            case ListT l: return "[" + string.Join(",", ((IEnumerable)v).Cast<object?>().Select(e => Canon(e, l.Element))) + "]";
            case StructT s:
                var d = (IDictionary)v;
                return "{" + string.Join(",", s.Fields.Select(f => f.Name + ":" + (d.Contains(f.Name) ? Canon(d[f.Name], f.Type) : "?"))) + "}";
            case Atom a when IsInt(a.Name): return Convert.ToString(v, CultureInfo.InvariantCulture)!;
            case Atom a when IsFloat(a.Name): return Float(Convert.ToDouble(v, CultureInfo.InvariantCulture));
            case Atom { Name: "DECIMAL" }: return Decimal(v is decimal m ? m.ToString(CultureInfo.InvariantCulture) : v.ToString()!);
            case Atom { Name: "BOOLEAN" }: return (bool)v ? "true" : "false";
            case Atom a when a.Name.StartsWith("TIMESTAMP"):
                return v is DateTime dt ? Time(dt.ToString("yyyy-MM-dd HH:mm:ss.ffffff", CultureInfo.InvariantCulture)) : Time(v.ToString()!);
            case Atom { Name: "DATE" }:
                return v is DateTime dd ? dd.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : v is DateOnly o ? o.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : v.ToString()!;
            default: return v is string str ? Quote(str) : Quote(v.ToString()!);
        }
    }
}

public sealed record Outcome(string Name, string Verdict, int Statements, double Milliseconds, string Detail);

public static class PlanRunner
{
    private static readonly Regex Copy = new(@"COPY (\S+) TO '([^']*)';\n?");

    /// <summary>Runs one goal record of the oracle on a fresh host and compares.</summary>
    public static Outcome Run(string name, JsonElement record, Func<ISqlHost> open)
    {
        var watch = Stopwatch.StartNew();
        int statements = 0;
        try
        {
            using ISqlHost host = open();
            JsonElement plan = record.GetProperty("plan");
            string goal = record.GetProperty("goal").GetString()!;
            foreach (JsonElement p in plan.GetProperty("preambles").EnumerateArray()) { host.Execute(p.GetString()!); statements++; }
            var nodes = plan.GetProperty("nodes").EnumerateArray().ToDictionary(n => n.GetProperty("name").GetString()!);
            var loopOf = new Dictionary<string, string>();
            var loops = new Dictionary<string, JsonElement>();
            foreach (JsonProperty it in plan.GetProperty("iterations").EnumerateObject())
            {
                loops[it.Name] = it.Value;
                foreach (JsonElement p in it.Value.GetProperty("predicates").EnumerateArray())
                    if (nodes.ContainsKey(p.GetString()!)) loopOf[p.GetString()!] = it.Name;
            }
            var units = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (string n in nodes.Keys.Order(StringComparer.Ordinal))
            {
                if (loopOf.TryGetValue(n, out string? loop))
                    units.TryAdd("loop:" + loop, loops[loop].GetProperty("predicates").EnumerateArray().Select(p => p.GetString()!).Where(nodes.ContainsKey).ToList());
                else units[n] = [n];
            }
            var unitOf = units.SelectMany(u => u.Value.Select(m => (m, u.Key))).ToDictionary(x => x.m, x => x.Key);
            var requires = units.ToDictionary(u => u.Key, u => u.Value.SelectMany(m => nodes[m].GetProperty("requires").EnumerateArray().Select(r => r.GetString()!))
                .Where(unitOf.ContainsKey).Select(r => unitOf[r]).Where(r => r != u.Key).ToHashSet());
            (string[] Columns, List<object?[]> Rows)? final = null;
            string finalSql = "";

            bool? Execute(string node)
            {
                JsonElement n = nodes[node];
                if (n.GetProperty("launcher").GetString() != "query") return null;
                statements++;
                string sql = n.GetProperty("sql").GetString()!;
                string? stopTable = null;
                Match m = Copy.Match(sql);
                if (m.Success && loopOf.TryGetValue(node, out string? loop) && loops[loop].GetProperty("stop_signal").ValueKind == JsonValueKind.String
                    && m.Groups[2].Value == loops[loop].GetProperty("stop_signal").GetString())
                {
                    stopTable = m.Groups[1].Value;
                    sql = Copy.Replace(sql, "");
                }
                if (n.GetProperty("type").GetString() == "final") { final = host.Query(sql); finalSql = sql; }
                else host.Execute(sql);
                if (stopTable is null) return null;
                statements++;
                return host.Query($"SELECT count(*) > 0 AS c FROM {stopTable}").Rows[0][0] is true;
            }

            var done = new HashSet<string>();
            while (done.Count < units.Count)
            {
                string unit = units.Keys.First(u => !done.Contains(u) && requires[u].IsSubsetOf(done));
                List<string> members = units[unit];
                if (!unit.StartsWith("loop:")) Execute(members[0]);
                else
                {
                    // The loop's rule (report 10 §4.3; Fixpoint.Run of rung 6).
                    JsonElement it = loops[unit[5..]];
                    long repetitions = it.GetProperty("repetitions").GetInt64();
                    long cadence = it.GetProperty("stop_cadence").ValueKind == JsonValueKind.Number ? it.GetProperty("stop_cadence").GetInt64() : 1;
                    bool hasStop = it.GetProperty("stop_signal").ValueKind == JsonValueKind.String;
                    var queue = new Queue<string>(members);
                    var count = members.ToDictionary(m => m, _ => 0L);
                    bool latched = false, stopHasRows = false;
                    while (queue.TryDequeue(out string? step))
                    {
                        bool? wrote = Execute(step);
                        long n = ++count[step];
                        if (wrote is bool b) stopHasRows = b;
                        if (n >= repetitions) continue;
                        if (hasStop && n % cadence == 0 && (latched || stopHasRows)) { latched = true; continue; }
                        queue.Enqueue(step);
                    }
                }
                done.Add(unit);
            }

            // Types by DESCRIBE: the same text on every host. A NULL-typed column is INTEGER in a result.
            string[] types = host.Query("DESCRIBE " + finalSql.TrimEnd().TrimEnd(';')).Rows.Select(r => (string)r[1]!).Select(t => t == "\"NULL\"" ? "INTEGER" : t).ToArray();
            statements++;
            string[] expectedTypes = record.GetProperty("types").EnumerateArray().Select(t => t.GetString()!).ToArray();
            string[] header = record.GetProperty("header").EnumerateArray().Select(t => t.GetString()!).ToArray();
            if (!header.SequenceEqual(final!.Value.Columns)) return new(name, "HEADER", statements, watch.Elapsed.TotalMilliseconds, string.Join(",", final.Value.Columns));
            if (!expectedTypes.SequenceEqual(types)) return new(name, "TYPES", statements, watch.Elapsed.TotalMilliseconds, string.Join(",", types));
            DuckT[] parsed = types.Select(Oracle.ParseType).ToArray();
            List<string> expected = record.GetProperty("rows").EnumerateArray().Select(r => string.Join("|", r.EnumerateArray().Select((v, i) => Oracle.Canon(v, parsed[i])))).ToList();
            List<string> actual = final.Value.Rows.Select(r => string.Join("|", r.Select((v, i) => Oracle.Canon(v, parsed[i])))).ToList();
            bool ordered = record.GetProperty("ordered").GetBoolean();
            string verdict = expected.SequenceEqual(actual) ? "same"
                : expected.Order(StringComparer.Ordinal).SequenceEqual(actual.Order(StringComparer.Ordinal)) ? (ordered ? "order!" : "order")
                : "differs";
            string detail = "";
            if (verdict == "differs")
            {
                var e = expected.Order(StringComparer.Ordinal).ToList(); var a = actual.Order(StringComparer.Ordinal).ToList();
                int i = Enumerable.Range(0, Math.Min(e.Count, a.Count)).FirstOrDefault(k => e[k] != a[k], -1);
                detail = e.Count != a.Count ? $"{e.Count} rows expected, {a.Count} read" : $"expected {Cut(e[i])} read {Cut(a[i])}";
            }
            return new(name, verdict, statements, watch.Elapsed.TotalMilliseconds, detail);
        }
        catch (Exception e)
        {
            return new(name, "ERROR", statements, watch.Elapsed.TotalMilliseconds, e.GetType().Name + ": " + Cut(e.Message.ReplaceLineEndings(" ")));
        }
    }

    private static string Cut(string s) => s.Length > 160 ? s[..160] : s;

    /// <summary>Every ok goal with a plan under <paramref name="results"/>; prints one line each and a tally.</summary>
    public static int RunAll(string results, Func<ISqlHost> open, string? only = null)
    {
        var tally = new SortedDictionary<string, int>();
        double total = 0; int statements = 0;
        var all = Stopwatch.StartNew();
        string hostName;
        using (ISqlHost probe = open()) hostName = probe.Name;
        foreach (string file in Directory.EnumerateFiles(results, "*.json", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            string rel = Path.GetRelativePath(results, file).Replace('\\', '/');
            if (rel is "manifest.json" || rel.StartsWith("tmp/") || rel.StartsWith("cwd/") || (only is not null && !Regex.IsMatch(rel, only))) continue;
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(file));
            IEnumerable<JsonElement> goals = doc.RootElement.TryGetProperty("goals", out JsonElement gs) ? gs.EnumerateArray() : [doc.RootElement];
            foreach (JsonElement g in goals)
            {
                if (g.GetProperty("outcome").GetString() != "ok" || !g.TryGetProperty("plan", out _)) continue;
                Outcome o = Run(rel + ":" + g.GetProperty("goal").GetString(), g, open);
                string second = g.TryGetProperty("second", out JsonElement s) ? s.GetString()! : "";
                string key = o.Verdict + (second is "same" or "" ? "" : $" (reference's second run: {second})");
                tally[key] = tally.GetValueOrDefault(key) + 1;
                total += o.Milliseconds; statements += o.Statements;
                if (o.Verdict != "same") Console.WriteLine($"{o.Verdict,-8} {o.Name} [{second}] {o.Detail}");
            }
        }
        Console.WriteLine($"host: {hostName}");
        foreach (var (k, n) in tally) Console.WriteLine($"  {n,4} {k}");
        Console.WriteLine($"  goals {tally.Values.Sum()}, statements {statements}, in runs {total:F0} ms, wall {all.Elapsed.TotalMilliseconds:F0} ms");
        return 0;
    }
}
