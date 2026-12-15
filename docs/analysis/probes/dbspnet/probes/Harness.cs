// Probe harness: a DbspNet program plus a mirror of its tables, and a comparison of the program's
// integrated output with an oracle computed from the mirror after every step.
using DbspNet.Core.Algebra;
using DbspNet.Core.Collections;
using DbspNet.Sql.Compiler;

namespace Probes;

/// <summary>One probe's verdict: accepted (compiled), correct (every checked step equal to the oracle).</summary>
public sealed record Result(string Case, string Accepted, string Correct, string Note);

/// <summary>A multiset mirror of the input tables, by row.</summary>
public sealed class Mirror
{
    private readonly Dictionary<string, Dictionary<string, (long[] Row, long Count)>> _tables = new();

    public void Add(string table, long[] row, long weight)
    {
        if (!_tables.TryGetValue(table, out var t))
        {
            _tables[table] = t = new();
        }

        var key = string.Join(",", row);
        var count = (t.TryGetValue(key, out var e) ? e.Count : 0) + weight;
        if (count == 0)
        {
            t.Remove(key);
        }
        else
        {
            t[key] = (row, count);
        }
    }

    public bool Contains(string table, long[] row) =>
        _tables.TryGetValue(table, out var t) && t.TryGetValue(string.Join(",", row), out var e) && e.Count > 0;

    /// <summary>The table as a set (rows of positive multiplicity).</summary>
    public List<long[]> Set(string table) =>
        _tables.TryGetValue(table, out var t) ? t.Values.Where(v => v.Count > 0).Select(v => v.Row).ToList() : [];

    public HashSet<(long, long)> Pairs(string table) => Set(table).Select(r => (r[0], r[1])).ToHashSet();
}

/// <summary>A compiled program, its mirror, and the step-by-step comparison.</summary>
public sealed class Run
{
    public Run(CompiledProgram program, string view)
    {
        Program = program;
        View = view;
    }

    public CompiledProgram Program { get; }

    public string View { get; }

    public Mirror Mirror { get; } = new();

    public int Ticks { get; private set; }

    public int Mismatches { get; private set; }

    public string? FirstMismatch { get; private set; }

    public void Insert(string table, params long[] row) => Push(table, row, 1);

    public void Delete(string table, params long[] row) => Push(table, row, -1);

    public void Push(string table, long[] row, long weight)
    {
        Program.Table(table).Push([(row.Select(v => (object?)v).ToArray(), weight)]);
        Mirror.Add(table, row, weight);
    }

    /// <summary>Insert when absent, delete when present: the engine sees clean +1 / -1 transitions.</summary>
    public void Toggle(string table, params long[] row)
    {
        if (Mirror.Contains(table, row))
        {
            Delete(table, row);
        }
        else
        {
            Insert(table, row);
        }
    }

    /// <summary>The integrated output: row text to weight.</summary>
    public Dictionary<string, long> Output()
    {
        var result = new Dictionary<string, long>();
        foreach (var (row, w) in Program.Outputs[View].CurrentView)
        {
            result[string.Join(",", row.Select(v => v?.ToString() ?? "NULL"))] = w.Value;
        }

        return result;
    }

    /// <summary>Step, then compare the integrated output with <paramref name="expected"/> (a set).</summary>
    public bool StepAndCheck(IEnumerable<string> expected, string label = "")
    {
        Program.Step();
        Ticks++;
        var exp = expected.ToHashSet();
        var act = Output();
        var missing = exp.Where(r => !act.ContainsKey(r)).OrderBy(r => r).ToList();
        var extra = act.Where(kv => !exp.Contains(kv.Key)).Select(kv => $"{kv.Key}(w={kv.Value})").OrderBy(r => r).ToList();
        var badWeight = act.Where(kv => exp.Contains(kv.Key) && kv.Value != 1).Select(kv => $"{kv.Key}(w={kv.Value})").ToList();
        if (missing.Count == 0 && extra.Count == 0 && badWeight.Count == 0)
        {
            return true;
        }

        Mismatches++;
        FirstMismatch ??=
            $"tick {Ticks}{(label.Length > 0 ? " (" + label + ")" : "")}: missing [{string.Join(" ", missing.Take(8))}]"
            + $"{(missing.Count > 8 ? $" (+{missing.Count - 8})" : "")}, extra [{string.Join(" ", extra.Take(8))}]"
            + $"{(extra.Count > 8 ? $" (+{extra.Count - 8})" : "")}, wrong weight [{string.Join(" ", badWeight.Take(8))}]";
        return false;
    }
}

public static class Oracle
{
    /// <summary>Transitive closure of a set of edges (naive fixpoint).</summary>
    public static HashSet<(long, long)> Closure(HashSet<(long, long)> edges)
    {
        var tc = new HashSet<(long, long)>(edges);
        var byFrom = edges.GroupBy(e => e.Item1).ToDictionary(g => g.Key, g => g.Select(e => e.Item2).ToList());
        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var (a, b) in tc.ToList())
            {
                if (byFrom.TryGetValue(b, out var next))
                {
                    foreach (var c in next)
                    {
                        changed |= tc.Add((a, c));
                    }
                }
            }
        }

        return tc;
    }

    public static IEnumerable<string> Text(IEnumerable<(long, long)> pairs) => pairs.Select(p => $"{p.Item1},{p.Item2}");
}
