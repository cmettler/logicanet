using Apache.Arrow;
using Apache.Arrow.Ipc;
using Fabricator.Bridge;
using Logicanet.Compiler.Algebra;
using Logicanet.Compiler.Model;
using Logicanet.Compiler.Sql;

namespace Logicanet.Fabricator;

/// <summary>Rung 7's host on a pinned Fabricator connection: one temporary catalog, one session, its statements in
/// order (report 05 §3.1). The ABI is synchronous: an Arrow stream is read by blocking once, here.</summary>
internal sealed class ConnectionHost(IHostConnection connection) : ISqlHost, IDisposable
{
    public IHostConnection Connection => connection;

    /// <summary>Gives up this handle; the connection lives on while a result stream or a publication holds it
    /// (it is reference-counted: report 05 §3.2).</summary>
    public void Dispose() => connection.Dispose();

    public void Execute(string sql) => connection.ExecuteNonQuery(sql);

    public bool Flag(string sql)
    {
        using IArrowArrayStream stream = connection.Query(sql);
        RecordBatch? batch = stream.ReadNextRecordBatchAsync().AsTask().GetAwaiter().GetResult();
        return batch is { Length: > 0 } && batch.Column(0) is BooleanArray flag && flag.GetValue(0) == true;
    }

    /// <summary>A table's columns as DESCRIBE prints them.</summary>
    public IReadOnlyList<ColumnType> Describe(string table)
    {
        var columns = new List<ColumnType>();
        using IArrowArrayStream stream = connection.Query("DESCRIBE " + table);
        while (stream.ReadNextRecordBatchAsync().AsTask().GetAwaiter().GetResult() is { } batch)
        {
            for (int i = 0; i < batch.Length; i++)
            {
                columns.Add(new ColumnType(Calls.Cell(batch.Column(0), i)!, Calls.Cell(batch.Column(1), i)!));
            }
        }

        return columns;
    }

    /// <summary>A count of one row, read from a query of one BIGINT.</summary>
    public long Count(string sql)
    {
        using IArrowArrayStream stream = connection.Query(sql);
        RecordBatch? batch = stream.ReadNextRecordBatchAsync().AsTask().GetAwaiter().GetResult();
        return batch is { Length: > 0 } && batch.Column(0) is Int64Array count ? count.GetValue(0) ?? 0 : 0;
    }

    /// <summary>A pinned connection of the hosting DuckDB, inheriting the caller's settings and search path.</summary>
    public static ConnectionHost Open(string function)
    {
        IHostQuery host = FabricatorServices.Get<IHostQuery>()
            ?? throw new LogicaException($"{function} needs the hosting DuckDB, which is not available here.");
        return new ConnectionHost(host.OpenConnection(inheritSession: true));
    }
}

/// <summary>The functions of the hosting database (U2, decision of 2026-12-14): <c>duckdb_functions()</c> as a
/// connection of the caller's session sees it, its macros and loaded extensions included (<see cref="Programs"/> says
/// when it is asked).</summary>
internal static class Catalogs
{
    public static DuckDbCatalog Of(string function)
    {
        var rows = new List<(string, string, IReadOnlyList<string>, string?)>();
        using (ConnectionHost host = ConnectionHost.Open(function))
        {
            using IArrowArrayStream stream = host.Connection.Query(
                "SELECT function_name, function_type, array_to_string(parameters, chr(31)), return_type FROM duckdb_functions() "
                + "WHERE function_type IN ('scalar', 'aggregate', 'macro', 'table', 'table_macro')");
            while (stream.ReadNextRecordBatchAsync().AsTask().GetAwaiter().GetResult() is { } batch)
            {
                for (int i = 0; i < batch.Length; i++)
                {
                    string parameters = Calls.Cell(batch.Column(2), i) ?? string.Empty;
                    rows.Add((
                        Calls.Cell(batch.Column(0), i)!,
                        Calls.Cell(batch.Column(1), i)!,
                        parameters.Length == 0 ? [] : parameters.Split('\u001f'),
                        Calls.Cell(batch.Column(3), i)));
                }
            }
        }

        return DuckDbCatalog.FromRows(rows);
    }
}

/// <summary>Plans as statements: the whole plan, or its shape alone.</summary>
internal static class Plans
{
    /// <summary>Runs every statement of the plan with nothing read: each table it creates is created empty
    /// (<c>LIMIT 0</c>), a loop goes through the steps of one round. What is left is the result's shape, cheaply,
    /// from the statements that will compute it.</summary>
    public static void RunShape(ExecutionPlan plan, ConnectionHost host)
    {
        foreach (SqlStatement statement in plan.Setup)
        {
            host.Execute(SqlPrinter.Print(statement));
        }

        foreach (PlanUnit unit in plan.Units)
        {
            switch (unit)
            {
                case TableUnit table:
                    foreach (SqlStatement statement in table.Statements)
                    {
                        Shape(statement, host);
                    }

                    break;
                case LoopUnit loop:
                    foreach (SqlStatement statement in loop.Initial)
                    {
                        Shape(statement, host);
                    }

                    foreach (LoopStep step in loop.Loop.Round)
                    {
                        if (loop.Steps.TryGetValue(step, out StepSql? sql) && sql.Statement is not null)
                        {
                            Shape(sql.Statement, host);
                        }
                    }

                    break;
            }
        }
    }

    private static void Shape(SqlStatement statement, ConnectionHost host)
    {
        switch (statement)
        {
            case SqlCreateTableAs create:
                host.Execute(SqlPrinter.Print(create with { Query = new SqlOrdered(create.Query, null, 0) }));
                break;
            case SqlCopyTo:
                break;
            default:
                host.Execute(SqlPrinter.Print(statement));
                break;
        }
    }
}
