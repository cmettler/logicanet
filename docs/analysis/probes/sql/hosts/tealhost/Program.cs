using System.Collections.Specialized;
using System.Numerics;
using HostProbe;
using Teal;

string results = args[0];
DuckLibrary.Load(args[1]);
return PlanRunner.RunAll(results, () => new TealHost(), args.Length > 2 ? args[2] : null);

/// <summary>Teal (C API v2, branch v2.0-cyanoptera) as a test host: one in-memory database per instance.</summary>
sealed class TealHost : ISqlHost
{
    private readonly Database database = Database.Open();
    private readonly Connection connection;

    public TealHost() => connection = database.Connect();

    public string Name => "Teal " + typeof(Database).Assembly.GetName().Version + " on DuckDB " + connection.QueryString("select version()");

    public void Execute(string sql) => connection.Execute(sql);

    public (string[] Columns, List<object?[]> Rows) Query(string sql)
    {
        using Result result = connection.Query(sql);
        string[] columns = result.Schema.Columns.Select(c => c.Name).ToArray();
        var rows = new List<object?[]>();
        foreach (Chunk chunk in result)
        {
            int n = chunk.RowCount, width = chunk.ColumnCount;
            int first = rows.Count;
            for (int r = 0; r < n; r++) rows.Add(new object?[width]);
            for (int c = 0; c < width; c++)
            {
                Teal.Vector vector = chunk[c];
                for (int r = 0; r < n; r++) rows[first + r][c] = Neutral(vector.GetValue(r));
            }
        }
        return (columns, rows);
    }

    private static object? Neutral(DuckValue v)
    {
        if (v.Type == Teal.Native.LogicalTypeId.SqlNull) return null;
        if (v.TryGetValue(out bool b)) return b;
        if (v.TryGetValue(out BigInteger i)) return i;
        if (v.TryGetValue(out double d)) return d;
        if (v.TryGetValue(out Decimal38 m)) return v.ToString();
        if (v.TryGetValue(out string? s)) return s;
        if (v.TryGetValue(out DuckValue[]? children))
        {
            if (v.FullType is StructType st)
            {
                var fields = new OrderedDictionary();
                for (int k = 0; k < children.Length; k++) fields.Add(st.Fields[k].Name, Neutral(children[k]));
                return fields;
            }
            return children.Select(Neutral).ToList();
        }
        return v.ToString();
    }

    public void Dispose()
    {
        connection.Dispose();
        database.Dispose();
    }
}
