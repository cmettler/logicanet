using Apache.Arrow;
using Apache.Arrow.Ipc;
using Apache.Arrow.Types;
using Fabricator.Bridge;
using Logicanet.Compiler.Sql;
using Logicanet.Syntax;

namespace Logicanet.Fabricator;

/// <summary>
/// <c>SELECT * FROM logica('&lt;program&gt;', 'Pred', flags := {…}, import_root := '…', run := 'execute' | 'bind')</c>
/// and <c>logica_file('path/prog.l', 'Pred', …)</c>: a goal of a Logica program as a relation, without side effects
/// (decision of 2026-12-14). DuckDB replaces the call by the SQL generated here (<c>bind_replace</c>) and optimises it
/// with the statement around it. A plan that is one SELECT is that SELECT; any other is lowered to one SELECT whose loops
/// are recursive CTEs (<c>run := 'statement'</c>, the default where the plan fits), or runs at execution
/// (<c>logica_execute</c>, <c>run := 'execute'</c>, the default's fallback) or at bind (<c>run := 'bind'</c>), with
/// <c>@Ground</c> tables temporary.
/// </summary>
internal sealed class LogicaFunction(bool file) : ISqlTableFunction
{
    public string Name => file ? "logica_file" : "logica";

    public Schema Parameters => Calls.Parameters(file, run: true);

    public string GenerateSql(RecordBatch args)
    {
        LogicaCall call = Calls.Read(args, file, Name);
        ExecutionPlan plan = Programs.Get(call.Program, () => Catalogs.Of(Name)).Plan(call.Predicate, Materialization.Temporary);
        if (plan.IsSingleStatement)
        {
            return SqlPrinter.Print(plan.Result!);
        }

        return call.RunAt switch
        {
            RunAt.Bind => Bind(plan),
            RunAt.Statement => Statement(plan) ?? throw new LogicaException(
                $"{Name}: this plan cannot be one statement (it needs a macro, a sequence, ATTACH or LOAD first, or a loop's column types do not settle); use run := 'execute'."),
            RunAt.Execute => Execute(call),
            _ => Statement(plan) ?? Execute(call),
        };
    }

    // The plan as one SELECT (F2, the default: decision of 2026-12-14): its tables' column types asked of the host, by
    // running its statements with nothing read on a connection of its own. Null where it cannot be one: setup, or a
    // loop's types that do not settle.
    private string? Statement(ExecutionPlan plan)
    {
        if (!OneStatement.Fits(plan))
        {
            return null;
        }

        IReadOnlyDictionary<string, System.Collections.Immutable.ImmutableArray<ColumnType>>? types;
        using (ConnectionHost host = ConnectionHost.Open(Name))
        {
            types = OneStatement.ProbeTypes(plan, host.Execute, host.Describe);
        }

        return types is null ? null : OneStatement.Lower(plan, types);
    }

    // The plan runs when the statement executes: a call of logica_execute with the program as text, so that a view
    // or a prepared statement carries everything it needs.
    private static string Execute(LogicaCall call) =>
        $"SELECT * FROM {LogicaExecuteFunction.FunctionName}({DuckSql.Literal(call.Program.Source)}, "
        + $"{DuckSql.Literal(call.Predicate)}, {DuckSql.Literal(call.Program.ImportRoot)}, "
        + $"{DuckSql.Literal(Calls.FlagsJson(call.Program.Flags))}"
        + (call.Program.Parser == ParserKind.Faithful ? string.Empty : $", {Calls.ParserParameter} := {DuckSql.Literal(Calls.ParserText(call.Program.Parser))}")
        + ")";

    // The plan runs now, on a connection of its own; its result is published and read by the caller's statement.
    // The connection, and with it the loop state, lives until the publication is scanned (it is reference-counted).
    private string Bind(ExecutionPlan plan)
    {
        using ConnectionHost host = ConnectionHost.Open(Name);
        PlanRunner.Run(plan, host);
        string token = host.Connection.Publish(SqlPrinter.Print(plan.Result!));
        return $"SELECT * FROM fabricator_scan({DuckSql.Literal(token)})";
    }
}

/// <summary>
/// <c>SELECT * FROM logica_execute('&lt;program&gt;', 'Pred', '&lt;import root&gt;', '&lt;flags as JSON&gt;'[, parser := 'grammar'])</c>: runs a
/// goal's plan when the statement executes, on a connection of its own, and streams the rows (report 05 §5.2). Its
/// shape is found at bind by running the plan's statements with nothing read (<see cref="Plans.RunShape"/>). The
/// generated SQL of <c>logica</c> calls it; it may be called directly.
/// </summary>
internal sealed class LogicaExecuteFunction : ITableFunction
{
    public const string FunctionName = "logica_execute";

    public string Name => FunctionName;

    public Schema Parameters =>
        new(
            [
                Params.Positional("program", StringType.Default, nullable: false),
                Params.Positional("predicate", StringType.Default, nullable: false),
                Params.Positional("import_root", StringType.Default),
                Params.Positional("flags", StringType.Default),
                Params.Named(Calls.ParserParameter, StringType.Default),
            ],
            null);

    public ITableFunctionBinding Bind(RecordBatch args)
    {
        ArgumentNullException.ThrowIfNull(args);
        string program = Calls.Text(args.Column(0)) ?? throw new LogicaException($"{Name}: the program is NULL.");
        string predicate = Calls.Text(args.Column(1)) ?? throw new LogicaException($"{Name}: the predicate is NULL.");
        string importRoot = Path.GetFullPath(Calls.Text(args.Column(2)) ?? Environment.CurrentDirectory);
        int parserIndex = args.Schema.GetFieldIndex(Calls.ParserParameter);
        string? parser = parserIndex < 0 ? null : Calls.Text(args.Column(parserIndex));
        var source = new ProgramSource(program, importRoot, Calls.FlagsOfJson(Calls.Text(args.Column(3))), Calls.Parser(parser, Name));
        ExecutionPlan plan = Programs.Get(source, () => Catalogs.Of(Name)).Plan(predicate, Materialization.Temporary);
        Schema schema;
        using (ConnectionHost host = ConnectionHost.Open(Name))
        {
            Plans.RunShape(plan, host);
            using IArrowArrayStream shape = host.Connection.Query($"SELECT * FROM ({SqlPrinter.Print(plan.Result!)}) AS shape LIMIT 0");
            schema = shape.Schema;
        }

        return new Binding(plan, schema);
    }

    private sealed class Binding(ExecutionPlan plan, Schema schema) : ITableFunctionBinding
    {
        public Schema OutputSchema => schema;

        public bool SupportsFilterPushdown => false;

        public bool SupportsProjectionPushdown => false;

        // Eager, as Fabricator requires of a plugin: the plan runs here, on the crossing that has the host's ambients;
        // the rows stream later. The connection lives as long as the stream (it is reference-counted).
        public IAsyncEnumerable<RecordBatch> Execute(TableFunctionScan scan, CancellationToken ct = default)
        {
            IArrowArrayStream stream;
            using (ConnectionHost host = ConnectionHost.Open(FunctionName))
            {
                PlanRunner.Run(plan, host);
                stream = host.Connection.Query(SqlPrinter.Print(plan.Result!));
            }

            return new Rows(stream, schema, ct);
        }

        public void Dispose()
        {
        }
    }
}

/// <summary>
/// <c>CALL logica_run('&lt;program&gt;', 'Pred', flags := {…}, import_root := '…')</c> and
/// <c>CALL logica_run_file('path/prog.l', 'Pred', …)</c>: runs a goal's whole plan in the user's database when the
/// statement executes (the user's idea U1, decision of 2026-12-14): <c>@Ground</c> tables are made and kept, <c>COPY</c>
/// runs, the loops' state is dropped. Returns one row per stored relation and one for the goal, with its rows.
/// </summary>
internal sealed class LogicaRunFunction(bool file) : ITableFunction
{
    private static readonly Schema Summary = new(
        [
            new Field("predicate", StringType.Default, false),
            new Field("table", StringType.Default, true),
            new Field("rows", Int64Type.Default, false),
        ],
        null);

    public string Name => file ? "logica_run_file" : "logica_run";

    public Schema Parameters => Calls.Parameters(file, run: false);

    public ITableFunctionBinding Bind(RecordBatch args)
    {
        LogicaCall call = Calls.Read(args, file, Name);
        return new Binding(Programs.Get(call.Program, () => Catalogs.Of(Name)).Plan(call.Predicate, Materialization.Persistent), Name);
    }

    private sealed class Binding(ExecutionPlan plan, string function) : ITableFunctionBinding
    {
        public Schema OutputSchema => Summary;

        public bool SupportsFilterPushdown => false;

        public bool SupportsProjectionPushdown => false;

        public bool SchemaMayChange => true;

        public IAsyncEnumerable<RecordBatch> Execute(TableFunctionScan scan, CancellationToken ct = default)
        {
            var predicates = new StringArray.Builder();
            var tables = new StringArray.Builder();
            var rows = new Int64Array.Builder();
            using (ConnectionHost host = ConnectionHost.Open(function))
            {
                PlanRunner.Run(plan, host);
                foreach (TableUnit unit in plan.Units.OfType<TableUnit>())
                {
                    if (unit.Statements.OfType<SqlCreateTableAs>().FirstOrDefault() is { Temporary: false } create)
                    {
                        predicates.Append(unit.Key);
                        tables.Append(create.Table);
                        rows.Append(host.Count($"SELECT count(*) FROM {create.Table}"));
                    }
                }

                predicates.Append(plan.Goal);
                tables.AppendNull();
                rows.Append(host.Count($"SELECT count(*) FROM ({SqlPrinter.Print(plan.Result!)}) AS goal"));
                foreach (SqlStatement drop in plan.Cleanup)
                {
                    host.Execute(SqlPrinter.Print(drop));
                }
            }

            var batch = new RecordBatch(Summary, [predicates.Build(), tables.Build(), rows.Build()], predicates.Length);
            return new Rows(new BatchStream(batch), Summary, ct);
        }

        public void Dispose()
        {
        }
    }

    // One batch as a stream.
    private sealed class BatchStream(RecordBatch batch) : IArrowArrayStream
    {
        private bool read;

        public Schema Schema => batch.Schema;

        public ValueTask<RecordBatch> ReadNextRecordBatchAsync(CancellationToken cancellationToken = default)
        {
            RecordBatch? next = read ? null : batch;
            read = true;
            return ValueTask.FromResult(next!);
        }

        public void Dispose()
        {
        }
    }
}

/// <summary>A result stream as the rows of a table function, released whether it is read to the end or not (written
/// out rather than an async iterator, whose finally does not run when it is never moved: Fluid's
/// <c>FluidQueryTableFunction.Rows</c>). Each batch is given the declared schema.</summary>
internal sealed class Rows(IArrowArrayStream stream, Schema schema, CancellationToken token) : IAsyncEnumerable<RecordBatch>
{
    public IAsyncEnumerator<RecordBatch> GetAsyncEnumerator(CancellationToken cancellationToken = default) =>
        new Enumerator(stream, schema, token == default ? cancellationToken : token);

    private sealed class Enumerator(IArrowArrayStream stream, Schema schema, CancellationToken token) : IAsyncEnumerator<RecordBatch>
    {
        private bool done;

        public RecordBatch Current { get; private set; } = null!;

        public async ValueTask<bool> MoveNextAsync()
        {
            if (done)
            {
                return false;
            }

            token.ThrowIfCancellationRequested();
            RecordBatch? batch = await stream.ReadNextRecordBatchAsync(token).ConfigureAwait(false);
            if (batch is null)
            {
                done = true;
                return false;
            }

            Current = ReferenceEquals(batch.Schema, schema) ? batch : new RecordBatch(schema, [.. batch.Arrays], batch.Length);
            return true;
        }

        public ValueTask DisposeAsync()
        {
            done = true;
            stream.Dispose();
            return default;
        }
    }
}

/// <summary>The plugin: Logica's functions in DuckDB (report 05 §1.3, §5).</summary>
public sealed class LogicaProvider : IProvider
{
    public string Name => "logica";

    public bool HostsCatalog => false;

    public IEnumerable<ISqlTableFunction> GlobalSqlTableFunctions => [new LogicaFunction(file: false), new LogicaFunction(file: true)];

    public IEnumerable<ITableFunction> GlobalTableFunctions =>
        [new LogicaExecuteFunction(), new LogicaRunFunction(file: false), new LogicaRunFunction(file: true)];

    public IEnumerable<IScalarFunction> GlobalScalarFunctions => HostFunctions.Scalars;

    public IEnumerable<IAggregateFunction> GlobalAggregateFunctions => HostFunctions.Aggregates;

    public string BuildConnectionString(string secretType, IReadOnlyDictionary<string, string> fields, string baseConnString) =>
        throw new NotSupportedException("The logica provider hosts no catalog.");

    public IProviderCatalog OpenCatalog(string connectionString, string optionsJson) =>
        throw new NotSupportedException("The logica provider hosts no catalog.");
}
