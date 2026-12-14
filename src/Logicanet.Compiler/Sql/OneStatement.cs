using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Logicanet.Compiler.Algebra;

namespace Logicanet.Compiler.Sql;

/// <summary>A column of a table as DuckDB describes it: its name and its type's text.</summary>
public sealed record ColumnType(string Name, string Type);

/// <summary>
/// F2 of the review (docs/deferred.md): a plan of several statements as one SELECT, so that a host that can run only
/// one (Fabricator's <c>bind_replace</c>) needs no loop of its own. Each loop is one recursive CTE whose single row
/// (<c>USING KEY</c> on a constant: only the latest is kept) carries the round, the latch, the last stop value and
/// every table the loop writes as a <c>LIST</c> of <c>STRUCT</c>s; one iteration is one round of the loop, its steps
/// nested CTEs that read the newest version of every table (Gauss–Seidel), the latch and the overshoot those of
/// <see cref="Fixpoint.Run"/>. Stored relations and the levels before a loop are materialised CTEs. Report 03 §3.2
/// wrote this form by hand; here it is the lowering.
/// <para>A recursive CTE fixes its column types in its anchor, where the host loop lets every round retype its table
/// (INTEGER, then HUGEINT after a <c>SUM</c>). The types are DuckDB's: <see cref="ProbeTypes"/> asks a host for them,
/// running the plan's statements with nothing read and each loop's round until its tables' types stop changing.</para>
/// </summary>
public static class OneStatement
{
    private const int TypeRounds = 16;

    /// <summary>True when the plan can be one statement: no setup (macros, sequences, ATTACH, LOAD) and nothing stored
    /// for good (a plan of <see cref="Materialization.Temporary"/>).</summary>
    public static bool Fits(ExecutionPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return plan.Error is null && plan.Result is not null && plan.Setup.IsEmpty
            && plan.Units.OfType<TableUnit>().SelectMany(static u => u.Statements).All(static s => s is SqlCreateTableAs { Temporary: true });
    }

    /// <summary>The columns of every table the plan writes, as DuckDB types them; for a loop's tables the types its
    /// rounds settle on. <paramref name="execute"/> runs a statement and <paramref name="describe"/> describes a
    /// table, on a host whose temporary tables these statements may create. Null when a loop's types do not settle.</summary>
    public static IReadOnlyDictionary<string, ImmutableArray<ColumnType>>? ProbeTypes(
        ExecutionPlan plan, Action<string> execute, Func<string, IReadOnlyList<ColumnType>> describe)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(execute);
        ArgumentNullException.ThrowIfNull(describe);
        if (!Fits(plan))
        {
            throw new InvalidOperationException("The plan does not fit one statement.");
        }

        var types = new Dictionary<string, ImmutableArray<ColumnType>>(StringComparer.Ordinal);
        void Create(SqlCreateTableAs create)
        {
            execute(SqlPrinter.Print(create with { Query = new SqlOrdered(create.Query, null, 0) }));
            types[create.Table] = [.. describe(create.Table)];
        }

        foreach (PlanUnit unit in plan.Units)
        {
            switch (unit)
            {
                case TableUnit table:
                    table.Statements.OfType<SqlCreateTableAs>().ToList().ForEach(Create);
                    break;
                case LoopUnit loop:
                {
                    loop.Initial.OfType<SqlCreateTableAs>().ToList().ForEach(Create);
                    var writes = Writes(loop);
                    bool settled = false;
                    for (int round = 0; round < TypeRounds && !settled; round++)
                    {
                        var before = writes.ToDictionary(static t => t, t => types.GetValueOrDefault(t), StringComparer.Ordinal);
                        foreach (LoopStep step in loop.Loop.Round)
                        {
                            if (loop.Steps.TryGetValue(step, out StepSql? sql) && sql.Statement is SqlCreateTableAs create)
                            {
                                Create(create);
                            }
                        }

                        settled = writes.All(t => !before[t].IsDefault && before[t].SequenceEqual(types[t]));
                    }

                    if (!settled)
                    {
                        return null;
                    }

                    break;
                }
            }
        }

        return types;
    }

    /// <summary>The plan as one SELECT, given the columns of its tables (<see cref="ProbeTypes"/>).</summary>
    public static string Lower(ExecutionPlan plan, IReadOnlyDictionary<string, ImmutableArray<ColumnType>> types)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(types);
        if (!Fits(plan))
        {
            throw new InvalidOperationException("The plan does not fit one statement.");
        }

        var writer = new Writer(types);
        foreach (PlanUnit unit in plan.Units)
        {
            switch (unit)
            {
                case TableUnit table:
                    foreach (SqlCreateTableAs create in table.Statements.OfType<SqlCreateTableAs>())
                    {
                        writer.Materialise(create.Table, create.Query);
                    }

                    break;
                case LoopUnit loop:
                    writer.Loop(loop);
                    break;
            }
        }

        return writer.Finish(plan.Result!);
    }

    // The tables a loop's round writes, in the order first written; its initial tables first.
    private static List<string> Writes(LoopUnit loop)
    {
        var tables = new List<string>();
        foreach (SqlCreateTableAs create in loop.Initial.OfType<SqlCreateTableAs>())
        {
            if (!tables.Contains(create.Table, StringComparer.Ordinal))
            {
                tables.Add(create.Table);
            }
        }

        foreach (LoopStep step in loop.Loop.Round)
        {
            if (loop.Steps.TryGetValue(step, out StepSql? sql) && sql.Statement is SqlCreateTableAs create && !tables.Contains(create.Table, StringComparer.Ordinal))
            {
                tables.Add(create.Table);
            }
        }

        return tables;
    }

    private sealed class Writer(IReadOnlyDictionary<string, ImmutableArray<ColumnType>> types)
    {
        private readonly List<string> ctes = [];
        private readonly Dictionary<string, string> current = new(StringComparer.Ordinal);
        private int counter;

        public void Materialise(string table, SqlQuery query)
        {
            string name = Fresh();
            ctes.Add($"{name} AS MATERIALIZED ({SqlPrinter.Print(Rename(query, current))})");
            current[table] = name;
        }

        // The result after the CTEs; its own CTEs join theirs, since a WITH cannot follow a WITH.
        public string Finish(SqlQuery result)
        {
            if (ctes.Count == 0)
            {
                return SqlPrinter.Print(result);
            }

            SqlQuery body = Rename(result, current);
            if (body is SqlWith with)
            {
                ctes.AddRange(with.Ctes.Select(static c => SqlPrinter.Cte(c.Key, c.Value)));
                body = with.Body;
            }

            return "WITH RECURSIVE\n" + string.Join(",\n", ctes) + "\n" + SqlPrinter.Print(body);
        }

        // A loop as one recursive CTE; afterwards each of its tables a CTE over the loop's last row.
        public void Loop(LoopUnit loop)
        {
            List<string> tables = Writes(loop);
            var initial = new HashSet<string>(loop.Initial.OfType<SqlCreateTableAs>().Select(static c => c.Table), StringComparer.Ordinal);
            string name = Fresh();
            Fixpoint fixpoint = loop.Loop;
            long repetitions = Math.Max(fixpoint.Repetitions, 1);
            bool stops = fixpoint.Stop is not NoStop;
            string Column(int i) => "t" + i.ToString(CultureInfo.InvariantCulture);
            var columns = tables.Select((_, i) => Column(i)).ToList();

            // The anchor: round 0, no latch, no stop seen; each table empty when the loop creates it, else what it held.
            var anchor = new StringBuilder("SELECT 0 AS k, 0 AS r, CAST(NULL AS INTEGER) AS latch, false AS stop_rows, false AS done");
            for (int i = 0; i < tables.Count; i++)
            {
                string table = tables[i];
                anchor.Append(", ").Append(initial.Contains(table) || !current.TryGetValue(table, out string? before)
                    ? Empty(table)
                    : List(table, before)).Append(" AS ").Append(Column(i));
            }

            // The step: the previous row, its tables, then the round's steps in order, each reading the newest versions.
            var step = new StringBuilder("WITH prev AS (SELECT * FROM ").Append(name).Append(')');
            var versions = new Dictionary<string, string>(current, StringComparer.Ordinal);
            for (int i = 0; i < tables.Count; i++)
            {
                string previous = Fresh();
                step.Append(",\n").Append(previous).Append(" AS (SELECT s.* FROM (SELECT unnest(prev.").Append(Column(i)).Append(") AS s FROM prev) AS u)");
                versions[tables[i]] = previous;
            }

            string flag = "(SELECT stop_rows FROM prev)";
            var latches = new List<string>();
            for (int k = 0; k < fixpoint.Round.Length; k++)
            {
                if (!loop.Steps.TryGetValue(fixpoint.Round[k], out StepSql? sql))
                {
                    continue;
                }

                string runs = $"(SELECT prev.latch IS NULL OR {k} < prev.latch FROM prev)";
                if (sql.Statement is SqlCreateTableAs create)
                {
                    string next = Fresh();
                    step.Append(",\n").Append(next).Append(" AS (SELECT * FROM (").Append(SqlPrinter.Print(Rename(create.Query, versions)))
                        .Append(") AS q WHERE ").Append(runs).Append(" UNION ALL BY NAME SELECT * FROM ").Append(versions[create.Table])
                        .Append(" WHERE NOT ").Append(runs).Append(')');
                    versions[create.Table] = next;
                }

                if (sql.Stop is { } stop)
                {
                    string value = Fresh();
                    step.Append(",\n").Append(value).Append(" AS (SELECT CASE WHEN ").Append(runs).Append(" THEN (")
                        .Append(SqlPrinter.Print(Rename(stop, versions))).Append(") ELSE ").Append(flag).Append(" END AS v)");
                    flag = $"(SELECT v FROM {value})";
                }

                if (stops)
                {
                    // Fixpoint.Run: after this step of round r' the loop latches when r' is below the bound, a multiple of
                    // the cadence, and the last stop value says stop.
                    latches.Add($"WHEN prev.r + 1 < {repetitions} AND (prev.r + 1) % {fixpoint.StopCadence} = 0 AND {flag} THEN {k}");
                }
            }

            string latch = latches.Count == 0 ? "CAST(NULL AS INTEGER)" : "CASE " + string.Join(' ', latches) + " ELSE NULL END";
            step.Append("\nSELECT 0 AS k, prev.r + 1 AS r, CASE WHEN prev.latch IS NULL THEN ").Append(latch).Append(" ELSE prev.latch END AS latch, ")
                .Append(flag).Append(" AS stop_rows, ")
                .Append($"CASE WHEN prev.latch IS NOT NULL THEN true WHEN prev.r + 1 >= {repetitions} THEN true ")
                .Append($"WHEN ({latch}) = 0 THEN true ELSE false END AS done");
            for (int i = 0; i < tables.Count; i++)
            {
                step.Append(", ").Append(List(tables[i], versions[tables[i]])).Append(" AS ").Append(Column(i));
            }

            step.Append("\nFROM prev WHERE NOT prev.done");
            ctes.Add($"{name}(k, r, latch, stop_rows, done, {string.Join(", ", columns)}) USING KEY (k) AS (\n{anchor}\nUNION\n({step}))");
            for (int i = 0; i < tables.Count; i++)
            {
                string after = Fresh();
                ctes.Add($"{after} AS MATERIALIZED (SELECT s.* FROM (SELECT unnest({Column(i)}) AS s FROM {name}) AS u)");
                current[tables[i]] = after;
            }
        }

        private string Fresh() => "logicanet_cte_" + (++counter).ToString(CultureInfo.InvariantCulture);

        private string Type(string table) =>
            "STRUCT(" + string.Join(", ", types[table].Select(static c => SqlPrinter.Name(c.Name) + " " + c.Type)) + ")[]";

        private string Empty(string table) => $"CAST([] AS {Type(table)})";

        private string List(string table, string source) =>
            $"CAST(coalesce((SELECT list(struct_pack({string.Join(", ", types[table].Select(static c => $"{SqlPrinter.Name(c.Name)} := x.{SqlPrinter.Name(c.Name)}"))})) FROM {source} AS x), []) AS {Type(table)})";
    }

    // The tables a query reads, renamed to the CTEs that hold them now.
    private static SqlQuery Rename(SqlQuery query, IReadOnlyDictionary<string, string> names) =>
        query switch
        {
            SqlSelect select => select with
            {
                Items = [.. select.Items.Select(i => i with { Value = Rename(i.Value, names) })],
                From = [.. select.From.Select(s => Rename(s, names))],
                Where = [.. select.Where.Select(w => Rename(w, names))],
            },
            SqlUnionAll union => union with { Branches = [.. union.Branches.Select(b => Rename(b, names))] },
            SqlOrdered ordered => ordered with { Input = Rename(ordered.Input, names) },
            SqlWith with => with with
            {
                Ctes = [.. with.Ctes.Select(c => new KeyValuePair<string, SqlQuery>(c.Key, Rename(c.Value, names)))],
                Body = Rename(with.Body, names),
            },
            _ => query,
        };

    private static SqlSource Rename(SqlSource source, IReadOnlyDictionary<string, string> names) =>
        source switch
        {
            SqlTableSource table when names.TryGetValue(table.Table, out string? name) => table with { Table = name },
            SqlDerived derived => derived with { Query = Rename(derived.Query, names) },
            SqlUnnestSource unnest => unnest with { List = Rename(unnest.List, names) },
            SqlFunctionSource function => function with
            {
                Arguments = [.. function.Arguments.Select(a => Rename(a, names))],
                Named = [.. function.Named.Select(n => new KeyValuePair<string, SqlExpression>(n.Key, Rename(n.Value, names)))],
            },
            _ => source,
        };

    private static SqlExpression Rename(SqlExpression expression, IReadOnlyDictionary<string, string> names) =>
        expression switch
        {
            SqlScalarQuery scalar => scalar with { Query = Rename(scalar.Query, names) },
            SqlSameBag same => new SqlSameBag(names.GetValueOrDefault(same.Left, same.Left), names.GetValueOrDefault(same.Right, same.Right)),
            SqlTemplate template => template with { Arguments = [.. template.Arguments.Select(a => Rename(a, names))] },
            SqlText text => text with { Parts = [.. text.Parts.Select(p => p is SqlExpression e ? Rename(e, names) : p)] },
            SqlList list => list with { Elements = [.. list.Elements.Select(e => Rename(e, names))] },
            SqlStruct record => record with { Fields = [.. record.Fields.Select(f => new KeyValuePair<string, SqlExpression>(f.Key, Rename(f.Value, names)))] },
            SqlField field => field with { Record = Rename(field.Record, names) },
            SqlCase conditional => conditional with
            {
                Branches = [.. conditional.Branches.Select(b => new KeyValuePair<SqlExpression, SqlExpression>(Rename(b.Key, names), Rename(b.Value, names)))],
                Otherwise = Rename(conditional.Otherwise, names),
            },
            SqlCast cast => cast with { Operand = Rename(cast.Operand, names) },
            SqlCall call => call with
            {
                Arguments = [.. call.Arguments.Select(a => Rename(a, names))],
                Named = [.. call.Named.Select(n => new KeyValuePair<string, SqlExpression>(n.Key, Rename(n.Value, names)))],
            },
            _ => expression,
        };
}
