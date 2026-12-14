using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using Logicanet.Compiler.Algebra;
using Logicanet.Compiler.Model;
using Logicanet.Compiler.Queries;
using Logicanet.Compiler.Sql;
using Logicanet.Compiler.Types;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Tests;

/// <summary>
/// T1 of the review (docs/deferred.md): every plan Logicanet compiles binds on DuckDB 2.0.1, not only the goals the
/// reference runs (ResultsCorrespondenceTests). Per goal of the results oracle, whatever its outcome there: the tables of
/// the database the plan reads are created empty, with the columns the plan reads and the types its queries give them
/// (INTEGER where nothing constrains a column); then every statement
/// runs once (a loop's initial state and the steps and stop queries of one round; a <c>COPY</c> is only explained, so
/// nothing is written) and the result is read. A plan that loads an extension or attaches a database file is left out,
/// and so are the goals the reference runs as Python plans or with Clingo (out of scope). A statement that fails as the
/// reference's own run of the goal failed is the program's (SQL of its own, another engine's names), not the printer's.
/// </summary>
public sealed partial class PlansBindTests
{
    // Programs whose own SQL does not bind on DuckDB, where the reference fails earlier for a reason Logicanet fixes.
    private static readonly Dictionary<string, string> OwnSql = new(StringComparer.Ordinal)
    {
        ["parse/examples/scripts/AdventOfCode2022/day3/solution.l"] = "SqlExpr(\"char({c})\"): SQLite's char, DuckDB's is chr",
        ["parse/examples/scripts/AdventOfCode2022/day4/solution.l"] = "SqlExpr(\"char(10)\"): SQLite's char, DuckDB's is chr",
    };

    public static TheoryData<string> Programs() => Corpus.Names();

    [Theory]
    [MemberData(nameof(Programs))]
    public void EveryPlanBinds(string name)
    {
        if (ResultsCorrespondenceTests.Reference(name) is not { } expected || OwnSql.ContainsKey(name))
        {
            return;
        }

        ProgramModel model;
        ProgramTypes types;
        try
        {
            model = TypesCorrespondenceTests.Model(name);
            types = ProgramTypes.Infer(model);
        }
        catch (LogicaCompileException)
        {
            return;
        }

        var algebra = new ProgramAlgebra(model, types);
        var compiler = new SqlCompiler(model, types, algebra);
        var failures = new StringBuilder();
        foreach (JsonElement goal in expected.GetProperty("goals").EnumerateArray())
        {
            if (goal.GetProperty("outcome").GetString() is "python_plan" or "needs_clingo")
            {
                continue;
            }

            string? theirs = goal.GetProperty("outcome").GetString() == "run_error" ? goal.GetProperty("message").GetString() : null;
            Bind(failures, model, types, algebra, compiler, goal.GetProperty("goal").GetString()!, theirs);
        }

        Assert.True(failures.Length == 0, failures.ToString());
    }

    private static void Bind(StringBuilder failures, ProgramModel model, ProgramTypes types, ProgramAlgebra algebra, SqlCompiler compiler, string goal, string? theirs)
    {
        ExecutionPlan plan = compiler.Compile(goal);
        if (plan.Error is not null || plan.Result is null || plan.Setup.Any(static s => s is SqlCommand c && (c.Text.StartsWith("LOAD", StringComparison.Ordinal) || c.Text.StartsWith("ATTACH", StringComparison.Ordinal))))
        {
            return;
        }

        string current = string.Empty;
        try
        {
            using var host = new DuckDbHost();
            Plan algebraic = algebra.Plan(goal);
            var externals = algebraic.Statements.Where(static s => s.Kind == StatementKind.External).ToDictionary(static s => s.Key, static s => s.Table!.Name, StringComparer.Ordinal);
            var reads = new ExternalReads(externals);
            foreach (Statement statement in algebraic.Statements)
            {
                foreach (RelationNode node in statement.Ctes.Append(statement.Node).OfType<RelationNode>())
                {
                    reads.Relation(node);
                }
            }

            foreach (var (key, table) in externals)
            {
                foreach (string sql in External(table, reads.Columns.GetValueOrDefault(key) ?? []))
                {
                    current = sql;
                    host.Execute(sql);
                }
            }

            void Run(SqlStatement statement)
            {
                current = SqlPrinter.Print(statement);
                host.Execute(statement is SqlCopyTo ? "EXPLAIN " + current : current);
            }

            foreach (SqlStatement statement in plan.Setup)
            {
                Run(statement);
            }

            foreach (PlanUnit unit in plan.Units)
            {
                switch (unit)
                {
                    case TableUnit table:
                        foreach (SqlStatement statement in table.Statements)
                        {
                            Run(statement);
                        }

                        break;
                    case LoopUnit loop:
                        foreach (SqlStatement statement in loop.Initial)
                        {
                            Run(statement);
                        }

                        foreach (LoopStep step in loop.Loop.Round)
                        {
                            if (loop.Steps.TryGetValue(step, out StepSql? sql))
                            {
                                if (sql.Statement is not null)
                                {
                                    Run(sql.Statement);
                                }

                                if (sql.Stop is not null)
                                {
                                    current = SqlPrinter.Print(sql.Stop);
                                    host.Flag(current);
                                }
                            }
                        }

                        break;
                }
            }

            current = SqlPrinter.Print(plan.Result!);
            host.Query(current);
            foreach (SqlStatement statement in plan.Cleanup)
            {
                Run(statement);
            }
        }
        catch (Exception e) when (e is not Xunit.Sdk.XunitException)
        {
            string ours = e.Message.Split('\n')[0];
            if (theirs is not null && ExceptionClass().Replace(theirs.Split('\n')[0], string.Empty) == ours)
            {
                return; // the reference's run of the goal fails the same way
            }

            failures.AppendLine($"goal {goal}: {ours}\n    {current.Replace("\n", "\n    ", StringComparison.Ordinal)}");
        }
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^\w+Exception: ")]
    private static partial System.Text.RegularExpressions.Regex ExceptionClass();

    // CREATE TABLE for a table the plan reads: its schema or attached catalog first, then the columns it is read with
    // (and one more where it is read as ..r, so that a row without the named fields is not empty).
    private static IEnumerable<string> External(string table, Dictionary<FieldKey, List<LogicaType>> read)
    {
        if (table.StartsWith("`(", StringComparison.Ordinal))
        {
            yield break; // SQL of its own (UnquoteParenthesised): it reads what it names
        }

        string bare = table.Length > 1 && table[0] == '`' && table[^1] == '`' ? table[1..^1] : table;
        string[] parts = bare.Split('.');
        if (parts.Length == 3)
        {
            yield return $"ATTACH ':memory:' AS {SqlPrinter.Name(parts[0])}";
            yield return $"CREATE SCHEMA IF NOT EXISTS {SqlPrinter.Name(parts[0])}.{SqlPrinter.Name(parts[1])}";
        }
        else if (parts.Length == 2)
        {
            yield return $"CREATE SCHEMA IF NOT EXISTS {SqlPrinter.Name(parts[0])}";
        }

        var columns = read
            .Where(static f => f.Key != FieldKey.Rest)
            .OrderBy(static f => f.Key, FieldKeyOrder.Instance)
            .Select(static f => $"{SqlPrinter.Name(SqlCompiler.ColumnName(f.Key))} {TypeText(f.Value)}")
            .ToList();
        if (read.ContainsKey(FieldKey.Rest))
        {
            columns.Add("logicanet_rest INTEGER");
        }

        yield return $"CREATE TABLE IF NOT EXISTS {SqlPrinter.TableName(table)} ({(columns.Count == 0 ? "col0 INTEGER" : string.Join(", ", columns))})";
    }

    // The DuckDB type of a column read with these types: an atom's, a list's, a struct with every field any read names
    // (open records included); where nothing constrains it INTEGER for a column, VARCHAR for a field of a record (the
    // robots' sensor records: a label is compared and searched, a distance compared, which VARCHAR binds).
    private static string TypeText(List<LogicaType> types, bool inRecord = false)
    {
        if (types.OfType<RecordType>().ToList() is { Count: > 0 } records)
        {
            var fields = new Dictionary<FieldKey, List<LogicaType>>();
            foreach (var (key, value) in records.SelectMany(static r => r.Fields))
            {
                if (key != FieldKey.Rest)
                {
                    if (!fields.TryGetValue(key, out List<LogicaType>? list))
                    {
                        list = [];
                        fields[key] = list;
                    }

                    list.Add(value);
                }
            }

            return fields.Count == 0 ? "INTEGER" : "STRUCT(" + string.Join(", ", fields
                .OrderBy(static f => f.Key, FieldKeyOrder.Instance)
                .Select(static f => $"{SqlPrinter.Name(SqlCompiler.ColumnName(f.Key))} {TypeText(f.Value, inRecord: true)}")) + ")";
        }

        if (types.OfType<ListType>().ToList() is { Count: > 0 } lists)
        {
            return TypeText([.. lists.Select(static l => l.Element)], inRecord) + "[]";
        }

        return types.OfType<AtomType>().Select(static a => SqlCompiler.TypeOf(a)).OfType<SqlAtomType>().FirstOrDefault()?.Name
            ?? (inRecord ? "VARCHAR" : "INTEGER");
    }

    // The columns each external table is read with, and the type of the first term that reads each: the queries of the
    // relations, their subqueries included, with a stack of the inputs a column's Up and Table refer to.
    private sealed class ExternalReads(Dictionary<string, string> externals)
    {
        private readonly List<ImmutableArray<Read>> scopes = [];

        public Dictionary<string, Dictionary<FieldKey, List<LogicaType>>> Columns { get; } = new(StringComparer.Ordinal);

        public void Relation(RelationNode node)
        {
            if (node.Body is { } body)
            {
                Query(body);
            }
        }

        private void Query(Operator op)
        {
            switch (op)
            {
                case UnionAll union:
                    foreach (Operator input in union.Inputs)
                    {
                        Query(input);
                    }

                    return;
                case OrderLimit order:
                    Query(order.Input);
                    return;
            }

            var terms = new List<QueryTerm>();
            Operator source = op;
            while (true)
            {
                switch (source)
                {
                    case Project project:
                        terms.AddRange(project.Columns.Select(static c => c.Term));
                        source = project.Input;
                        continue;
                    case GroupBy group:
                        terms.AddRange(group.Columns.Select(static c => c.Term));
                        source = group.Input;
                        continue;
                    case Filter filter:
                        terms.AddRange(filter.Conjuncts);
                        source = filter.Input;
                        continue;
                    case Unnest unnest:
                        terms.Add(unnest.List);
                        source = unnest.Input;
                        continue;
                    case OrderLimit order:
                        source = order.Input;
                        continue;
                }

                break;
            }

            ImmutableArray<Read> inputs = source switch
            {
                Read read => [read],
                Join join => join.Inputs,
                _ => [],
            };
            foreach (Read read in inputs)
            {
                if (externals.ContainsKey(read.Relation.Key))
                {
                    Dictionary<FieldKey, List<LogicaType>> columns = Of(read.Relation.Key);
                    foreach (FieldKey column in read.Columns)
                    {
                        columns.TryAdd(column, []);
                    }
                }
            }

            scopes.Add(inputs);
            foreach (QueryTerm term in terms)
            {
                Term(term);
            }

            scopes.RemoveAt(scopes.Count - 1);
        }

        private Dictionary<FieldKey, List<LogicaType>> Of(string key)
        {
            if (!Columns.TryGetValue(key, out Dictionary<FieldKey, List<LogicaType>>? columns))
            {
                columns = [];
                Columns[key] = columns;
            }

            return columns;
        }

        private void Term(QueryTerm term)
        {
            switch (term)
            {
                case QueryColumn column when column.Up < scopes.Count && column.Table < scopes[^(1 + column.Up)].Length:
                    Read read = scopes[^(1 + column.Up)][column.Table];
                    if (externals.ContainsKey(read.Relation.Key) && column.Type is { } type)
                    {
                        Dictionary<FieldKey, List<LogicaType>> columns = Of(read.Relation.Key);
                        if (!columns.TryGetValue(column.Field, out List<LogicaType>? seen))
                        {
                            seen = [];
                            columns[column.Field] = seen;
                        }

                        seen.Add(type);
                    }

                    break;
                case SubqueryValue subquery:
                    Query(subquery.Body);
                    break;
                case QueryCall call:
                    foreach (var (_, argument) in call.Arguments)
                    {
                        Term(argument);
                    }

                    break;
                case QueryRecord record:
                    foreach (var (_, value) in record.Fields)
                    {
                        Term(value);
                    }

                    break;
                case QueryList list:
                    foreach (QueryTerm element in list.Elements)
                    {
                        Term(element);
                    }

                    break;
                case QueryField { Record: QueryColumn { Field: var rest } row } field when rest == FieldKey.Rest
                    && row.Up < scopes.Count && row.Table < scopes[^(1 + row.Up)].Length
                    && externals.ContainsKey(scopes[^(1 + row.Up)][row.Table].Relation.Key):
                    // r.f of a row read as ..r: a column of its own.
                    Dictionary<FieldKey, List<LogicaType>> rowColumns = Of(scopes[^(1 + row.Up)][row.Table].Relation.Key);
                    if (!rowColumns.TryGetValue(field.Field, out List<LogicaType>? fieldTypes))
                    {
                        fieldTypes = [];
                        rowColumns[field.Field] = fieldTypes;
                    }

                    if (field.Type is { } fieldType)
                    {
                        fieldTypes.Add(fieldType);
                    }

                    break;
                case QueryField field:
                    Term(field.Record);
                    break;
                case QueryIf conditional:
                    foreach (var (condition, value) in conditional.Branches)
                    {
                        Term(condition);
                        Term(value);
                    }

                    Term(conditional.Otherwise);
                    break;
            }
        }
    }
}
