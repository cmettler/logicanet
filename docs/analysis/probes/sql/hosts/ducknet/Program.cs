using System.Collections;
using DuckDB.NET.Data;
using HostProbe;

string results = args[0];
return PlanRunner.RunAll(results, () => new DuckNetHost(), args.Length > 1 ? args[1] : null);

/// <summary>DuckDB.NET (ADO.NET) as a test host: one in-memory database per instance.</summary>
sealed class DuckNetHost : ISqlHost
{
    private readonly DuckDBConnection connection = new("DataSource=:memory:");

    public DuckNetHost() => connection.Open();

    public string Name
    {
        get
        {
            using var c = connection.CreateCommand();
            c.CommandText = "select version()";
            return "DuckDB.NET.Data " + typeof(DuckDBConnection).Assembly.GetName().Version + " on DuckDB " + c.ExecuteScalar();
        }
    }

    public void Execute(string sql)
    {
        using var c = connection.CreateCommand();
        c.CommandText = sql;
        c.ExecuteNonQuery();
    }

    public (string[] Columns, List<object?[]> Rows) Query(string sql)
    {
        using var c = connection.CreateCommand();
        c.CommandText = sql;
        using var reader = c.ExecuteReader();
        string[] columns = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToArray();
        var rows = new List<object?[]>();
        while (reader.Read())
        {
            var row = new object?[reader.FieldCount];
            for (int i = 0; i < row.Length; i++) row[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            rows.Add(row);
        }
        return (columns, rows);
    }

    public void Dispose() => connection.Dispose();
}
