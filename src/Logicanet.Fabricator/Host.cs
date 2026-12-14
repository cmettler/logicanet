using Apache.Arrow;
using Apache.Arrow.Ipc;
using Fabricator.Bridge;
using Logicanet.Compiler.Algebra;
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
