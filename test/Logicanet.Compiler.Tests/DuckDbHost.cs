using System.Text.Json;
using DuckDB.NET.Data;
using Logicanet.Compiler.Sql;

namespace Logicanet.Compiler.Tests;

/// <summary>
/// The tests' DuckDB (2.0.1, through DuckDB.NET): one in-memory database per instance. Besides the core's two calls it
/// reads a query's header, column types (as DESCRIBE prints them) and rows; each value comes back as DuckDB's JSON, so
/// that lists with NULLs, structs and wide integers need no value model of the provider.
/// </summary>
internal sealed class DuckDbHost : ISqlHost, IDisposable
{
    private readonly DuckDBConnection connection = new("DataSource=:memory:");

    public DuckDbHost(string? directory = null)
    {
        connection.Open();

        // A query that runs away fails here instead of filling memory and the disk (no spilling to .tmp).
        Execute("SET memory_limit = '2GB'");
        Execute("SET temp_directory = ''");
        if (directory is not null)
        {
            Execute($"SET file_search_path = '{directory.Replace("'", "''", StringComparison.Ordinal)}'");
        }
    }

    public void Execute(string sql)
    {
        using DuckDBCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    public bool Flag(string sql)
    {
        using DuckDBCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar() is true;
    }

    /// <summary>The header, the column types and the rows of a query; every cell is DuckDB's JSON of the value.</summary>
    public (string[] Header, string[] Types, List<JsonElement[]> Rows) Query(string sql)
    {
        var header = new List<string>();
        var types = new List<string>();
        using (DuckDBCommand describe = connection.CreateCommand())
        {
            describe.CommandText = "DESCRIBE " + sql;
            using var reader = describe.ExecuteReader();
            while (reader.Read())
            {
                header.Add(reader.GetString(0));
                types.Add(reader.GetString(1));
            }
        }

        string cells = string.Join(", ", header.Select((h, i) =>
            $"CAST(to_json({(types[i] == "JSON" ? $"CAST(result.{Quote(h)} AS VARCHAR)" : $"result.{Quote(h)}")}) AS VARCHAR) AS c{i}"));
        var rows = new List<JsonElement[]>();
        using (DuckDBCommand command = connection.CreateCommand())
        {
            command.CommandText = $"SELECT {cells} FROM ({sql}) AS result";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var row = new JsonElement[header.Count];
                for (int i = 0; i < row.Length; i++)
                {
                    row[i] = reader.IsDBNull(i) ? default : JsonDocument.Parse(reader.GetString(i)).RootElement.Clone();
                }

                rows.Add(row);
            }
        }

        return ([.. header], [.. types], rows);
    }

    /// <summary>A table's columns as DESCRIBE prints them.</summary>
    public List<ColumnType> Describe(string table)
    {
        using DuckDBCommand command = connection.CreateCommand();
        command.CommandText = "DESCRIBE " + table;
        using var reader = command.ExecuteReader();
        var columns = new List<ColumnType>();
        while (reader.Read())
        {
            columns.Add(new ColumnType(reader.GetString(0), reader.GetString(1)));
        }

        return columns;
    }

    /// <summary>A query's result columns as DESCRIBE prints them.</summary>
    public List<ColumnType> DescribeQuery(string sql) => Describe("(" + sql + ")");

    /// <summary>The first column of a query's rows, as text (NULL as null).</summary>
    public List<string?> Lines(string sql)
    {
        using DuckDBCommand command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        var lines = new List<string?>();
        while (reader.Read())
        {
            lines.Add(reader.IsDBNull(0) ? null : reader.GetString(0));
        }

        return lines;
    }

    /// <summary>The rows of a query over <c>duckdb_functions()</c> (name, type, parameters, return type), for a
    /// catalog of DuckDB's functions.</summary>
    public List<(string Name, string Type, IReadOnlyList<string> Parameters, string? ReturnType)> FunctionRows(string sql)
    {
        using DuckDBCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT function_name, function_type, array_to_string(parameters, chr(31)), return_type FROM ({sql})";
        using var reader = command.ExecuteReader();
        var rows = new List<(string, string, IReadOnlyList<string>, string?)>();
        while (reader.Read())
        {
            string parameters = reader.IsDBNull(2) ? string.Empty : reader.GetString(2);
            rows.Add((
                reader.GetString(0),
                reader.GetString(1),
                parameters.Length == 0 ? [] : parameters.Split('\u001f'),
                reader.IsDBNull(3) ? null : reader.GetString(3)));
        }

        return rows;
    }

    public void Dispose() => connection.Dispose();

    private static string Quote(string name) => "\"" + name.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
}
