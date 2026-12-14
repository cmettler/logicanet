// Copyright 2020 Google LLC
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//      http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.
//
// Ported to C# for Logicanet from compiler/expr_translate.py (QL.ConvertToSql), compiler/rule_translate.py
// (RuleStructure.AsSql), compiler/universe.py (PredicateSql, GenerateWithClauses, TranslateTableAttachedToFile,
// Annotations.Preamble) and compiler/dialect_libraries/recursion_library.py (the loop's tables); changed from the
// original.

using System.Collections.Immutable;
using System.Globalization;
using Logicanet.Compiler.Algebra;
using Logicanet.Compiler.Model;
using Logicanet.Compiler.Queries;
using Logicanet.Compiler.Types;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Sql;

/// <summary>What a plan leaves in the database (decision of 2026-12-14 on the Fabricator adapter, the user's idea U1).</summary>
public enum Materialization
{
    /// <summary>A stored relation (<c>@Ground</c>) is a table of the database, kept, and copied to its file: what
    /// <c>CALL logica_run(…)</c> does.</summary>
    Persistent,

    /// <summary>A stored relation is a temporary table of the plan's connection, dropped with the loop state, and
    /// nothing is copied to a file: what reading with <c>logica(…)</c> does.</summary>
    Temporary,
}

/// <summary>
/// Rung 7: the plan of a goal (rung 6) as DuckDB SQL and an <see cref="ExecutionPlan"/> (report 11 §6.4). Printing
/// follows the reference where it changes results (number literals as written, list literals cast to their element
/// type, the decoration of an aggregation subquery, the sample literals of a loop's empty state) and fixes it where it
/// is broken on DuckDB (report 11 §7).
/// </summary>
public sealed class SqlCompiler
{
    private readonly ProgramModel model;
    private readonly ProgramTypes types;
    private readonly ProgramAlgebra algebra;
    private readonly Materialization materialization;
    private HashSet<string>? storedTables;

    /// <summary>The compiler of a program; <paramref name="materialization"/> says what its plans leave behind.</summary>
    public SqlCompiler(ProgramModel model, ProgramTypes types, ProgramAlgebra algebra, Materialization materialization = Materialization.Persistent)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(algebra);
        this.model = model;
        this.types = types;
        this.algebra = algebra;
        this.materialization = materialization;
    }

    /// <summary>The execution plan of a goal, or its first error.</summary>
    public ExecutionPlan Compile(string goal)
    {
        ArgumentNullException.ThrowIfNull(goal);
        Plan plan = algebra.Plan(goal);
        if (plan.Error is not null)
        {
            return new ExecutionPlan(goal, plan.Error, plan.IsTypeError, [], [], null, []);
        }

        try
        {
            return new Builder(this, plan).Build();
        }
        catch (LogicaCompileException e)
        {
            return new ExecutionPlan(goal, e, false, [], [], null, []);
        }
    }

    /// <summary>A field of Logica as a column of SQL: a position <c>n</c> is <c>coln</c>; a name written as a string
    /// (<c>{"Q": x}</c>) is the string, as DuckDB reads the reference's bare <c>"Q"</c>.</summary>
    internal static string ColumnName(FieldKey field) =>
        field.IsIndex ? "col" + field.Index.ToString(CultureInfo.InvariantCulture)
        : field.Name.Length >= 2 && field.Name[0] == '"' && field.Name[^1] == '"' ? field.Name[1..^1]
        : field.Name;

    // The DuckDB type of a Logica type (PsqlType, records in place: decision D2).
    internal static SqlType? TypeOf(LogicaType? type) =>
        type switch
        {
            AtomType { Name: "Num" } => new SqlAtomType("double"),
            AtomType { Name: "Str" } => new SqlAtomType("text"),
            AtomType { Name: "Bool" } => new SqlAtomType("bool"),
            AtomType { Name: "Time" } => new SqlAtomType("timestamp"),
            ListType list when TypeOf(list.Element) is { } element => new SqlListType(element),
            RecordType record when record.Fields.Length > 0 && record.Fields.All(static f => TypeOf(f.Value) is not null) =>
                new SqlStructType([.. record.Fields.OrderBy(static f => f.Key, FieldKeyOrder.Instance)
                    .Select(static f => new KeyValuePair<string, SqlType>(ColumnName(f.Key), TypeOf(f.Value)!))]),
            _ => null,
        };

    // SqlLiteralForType: a value of the type, for the typed empty state of a loop and TypeRepr.
    internal static SqlExpression Sample(LogicaType? type) =>
        type switch
        {
            AtomType { Name: "Num" } => new SqlRaw("0"),
            AtomType { Name: "Str" } => new SqlString("a"),
            AtomType { Name: "Bool" } => new SqlRaw("true"),
            AtomType { Name: "Time" } => new SqlRaw("CAST('2000-01-01' AS TIMESTAMP)"),
            ListType list => new SqlList([Sample(list.Element)], null),
            RecordType record when record.Fields.Length > 0 => new SqlStruct([.. record.Fields.OrderBy(static f => f.Key, FieldKeyOrder.Instance)
                .Select(static f => new KeyValuePair<string, SqlExpression>(ColumnName(f.Key), Sample(f.Value)))]),
            _ => new SqlRaw("NULL"),
        };

    // One plan.
    private sealed class Builder(SqlCompiler compiler, Plan plan)
    {
        private readonly List<PlanUnit> units = [];
        private readonly List<string> temporaries = [];
        private readonly List<SqlStatement> macros = [];
        private readonly Dictionary<string, FunctionQuery> functions = new(StringComparer.Ordinal);
        private readonly HashSet<string> defining = new(StringComparer.Ordinal);

        public SqlCompiler Compiler => compiler;

        public ProgramAlgebra Algebra => compiler.algebra;

        public ExecutionPlan Build()
        {
            SqlQuery? result = null;
            if (compiler.model.Annotations.CompileAsUdf.Contains(plan.Goal, StringComparer.Ordinal))
            {
                // A function as the goal: its definition (decision D8: a DuckDB macro) is the plan.
                Macro(plan.Goal);
                return new ExecutionPlan(plan.Goal, null, false, Setup(null), [], null, []);
            }

            var loops = new Dictionary<Fixpoint, (int Index, Dictionary<LoopStep, StepSql> Steps)>(ReferenceEqualityComparer.Instance);
            foreach (Statement statement in plan.Statements)
            {
                switch (statement.Kind)
                {
                    case StatementKind.External:
                        break;
                    case StatementKind.Table:
                        units.Add(new TableUnit(statement.Key, Stored(statement.Node!, statement.Table!, statement.Ctes)));
                        break;
                    case StatementKind.Goal:
                        result = Goal(statement);
                        break;
                    case StatementKind.Step:
                        Fixpoint loop = statement.Loop!;
                        LoopStep step = statement.Step!;
                        if (!loop.Round.Contains(step))
                        {
                            string table = Temporary(step.Writes);
                            units.Add(new TableUnit(statement.Key, [new SqlCreateTableAs(table, WithCtes(statement.Ctes, Body(statement.Node!)), true, true)]));
                            break;
                        }

                        if (!loops.TryGetValue(loop, out var entry))
                        {
                            entry = (units.Count, new Dictionary<LoopStep, StepSql>(ReferenceEqualityComparer.Instance));
                            loops[loop] = entry;
                            units.Add(null!);
                        }

                        entry.Steps[step] = Step(loop, step, statement);
                        break;
                }
            }

            foreach (var (loop, (index, steps)) in loops)
            {
                units[index] = new LoopUnit(loop.Key, loop, Initial(loop), steps.ToImmutableDictionary(ReferenceEqualityComparer.Instance));
            }

            return new ExecutionPlan(
                plan.Goal,
                null,
                false,
                Setup(result),
                [.. units],
                result,
                [.. temporaries.Distinct(StringComparer.Ordinal).Select(static t => (SqlStatement)new SqlDropTable(t))]);
        }

        // The goal's query; a goal with @Ground is stored first and read from its table (decision D3).
        private SqlQuery Goal(Statement statement)
        {
            RelationNode node = statement.Node!;
            SqlQuery query = WithCtes(statement.Ctes, Body(node));
            if (statement.Table is not { } table)
            {
                return query;
            }

            units.Add(new TableUnit(statement.Key, Stored(node, table, statement.Ctes)));
            var read = new SqlSelect([new SqlItem(new SqlColumn("stored", null), null)], [new SqlTableSource(StoredName(table), "stored")], [], []);
            return node.Body is OrderLimit { Order.Length: > 0 } ordered ? new SqlOrdered(read, OrderText(ordered.Order), null) : read;
        }

        // CREATE [OR REPLACE] TABLE name AS ...; COPY name TO 'file'. Temporary: a temporary table, no copy.
        private ImmutableArray<SqlStatement> Stored(RelationNode node, StoredTable table, ImmutableArray<RelationNode> ctes)
        {
            string name = StoredName(table);
            var statements = ImmutableArray.CreateBuilder<SqlStatement>();
            if (compiler.materialization == Materialization.Temporary)
            {
                temporaries.Add(name);
                statements.Add(new SqlCreateTableAs(name, WithCtes(ctes, Body(node)), true, true));
                return statements.ToImmutable();
            }

            statements.Add(new SqlCreateTableAs(name, WithCtes(ctes, Body(node)), table.Overwrite, false));
            if (table.CopyTo is { } file)
            {
                statements.Add(new SqlCopyTo(name, file));
            }

            return statements.ToImmutable();
        }

        // The name of a stored relation's table: as @Ground names it, or a temporary table named after it.
        public string StoredName(StoredTable table) =>
            compiler.materialization == Materialization.Temporary
                ? SqlPrinter.Name("logicanet_stored_" + table.Name.Trim('`').Replace('.', '_'))
                : SqlPrinter.TableName(table.Name);

        // A table of the database the plan reads; when it is the table of one of the program's own stored relations
        // (@Ground(D, "logica_home.T") reads what @Ground(T) wrote) and those are temporary, that temporary table.
        public string? StoredTableRead(string name)
        {
            if (compiler.materialization != Materialization.Temporary)
            {
                return null;
            }

            var stored = compiler.storedTables ??= [.. compiler.model.Annotations.All("@Ground")
                .Select(a => Algebra.Node(new PredicateRelation(a.Subject)))
                .Where(static n => n is { Placement: Placement.Stored, Table: not null })
                .Select(static n => n!.Table!.Name.Trim('`'))];
            return stored.Contains(name.Trim('`'), StringComparer.OrdinalIgnoreCase) ? StoredName(new StoredTable(name, true, null)) : null;
        }

        // The SQL of a step of a loop's round: the statement that replaces its table, and the query of the stop.
        private StepSql Step(Fixpoint loop, LoopStep step, Statement statement)
        {
            switch (step.Kind)
            {
                case StepKind.Snapshot:
                {
                    string before = Temporary(step.Writes);
                    string state = Temporary(new StateRelation(step.Member));
                    var copy = new SqlSelect([new SqlItem(new SqlColumn("state", null), null)], [new SqlTableSource(state, "state")], [], []);
                    return new StepSql(new SqlCreateTableAs(before, copy, true, true), null);
                }

                case StepKind.Compare:
                {
                    // Every member equals its snapshot as a bag; two empty tables are equal (decision D1).
                    var tests = loop.Members.Select(m =>
                    {
                        string before = Temporary(new SnapshotRelation(m));
                        string state = Temporary(new StateRelation(m));
                        return $"NOT EXISTS ((SELECT * FROM {before} EXCEPT ALL SELECT * FROM {state}) UNION ALL "
                            + $"(SELECT * FROM {state} EXCEPT ALL SELECT * FROM {before}))";
                    });
                    return new StepSql(null, new SqlSelect([new SqlItem(new SqlRaw(string.Join(" AND ", tests)), "stop")], [], [], []));
                }

                default:
                {
                    string table = Temporary(step.Writes);
                    var create = new SqlCreateTableAs(table, WithCtes(statement.Ctes, Body(statement.Node!)), true, true);
                    SqlQuery? stop = step.WritesStop
                        ? new SqlSelect([new SqlItem(new SqlRaw("count(*) > 0"), "stop")], [new SqlTableSource(table, "stop_relation")], [], [])
                        : null;
                    return new StepSql(create, stop);
                }
            }
        }

        // The typed empty state of every member of a diamond, before its first round (the reference's portal: report
        // 11 §2.7); the flat style starts from its levels.
        private ImmutableArray<SqlStatement> Initial(Fixpoint loop)
        {
            if (loop.Component.Style != RecursionStyle.Diamond)
            {
                return [];
            }

            var statements = ImmutableArray.CreateBuilder<SqlStatement>();
            foreach (string member in loop.Members)
            {
                RelationNode state = Algebra.Node(new StateRelation(member))!;
                PredicateSignature? signature = compiler.types.Signatures.GetValueOrDefault(member);
                var items = state.Columns.Select(c => new SqlItem(Sample(signature?[c]), ColumnName(c))).ToImmutableArray();
                statements.Add(new SqlCreateTableAs(Temporary(new StateRelation(member)), new SqlSelect(items, [], [new SqlRaw("false")], []), true, true));
            }

            return statements.ToImmutable();
        }

        // What the units need first (Annotations.Preamble, only what is used: S19 fixed).
        private ImmutableArray<SqlStatement> Setup(SqlQuery? result)
        {
            var setup = ImmutableArray.CreateBuilder<SqlStatement>();
            Annotations annotations = compiler.model.Annotations;
            foreach (var (alias, path) in annotations.AttachedDatabases)
            {
                setup.Add(new SqlCommand($"DETACH DATABASE IF EXISTS {SqlPrinter.Name(alias)}"));
                string type = path.EndsWith(".sqlite", StringComparison.Ordinal) ? " (TYPE SQLITE)" : string.Empty;
                setup.Add(new SqlCommand($"ATTACH DATABASE '{path.Replace("'", "''", StringComparison.Ordinal)}' AS {SqlPrinter.Name(alias)}{type}"));
            }

            string dataset = annotations.Dataset;
            bool attached = annotations.AttachedDatabases.Any(a => string.Equals(a.Key, dataset, StringComparison.OrdinalIgnoreCase));
            var printed = units.SelectMany(static u => u switch
            {
                TableUnit t => t.Statements.Select(SqlPrinter.Print),
                LoopUnit l => l.Initial.Select(SqlPrinter.Print).Concat(l.Steps.Values.SelectMany(static s =>
                    new[] { s.Statement is null ? string.Empty : SqlPrinter.Print(s.Statement), s.Stop is null ? string.Empty : SqlPrinter.Print(s.Stop) })),
                _ => [],
            }).Append(result is null ? string.Empty : SqlPrinter.Print(result)).ToList();
            // The dataset's schema, its parts quoted one by one as in a table's name (`memory.logica`: a catalog and a
            // schema; the reference creates logica_home only, found binding every plan, T1 of the review).
            string schema = SqlPrinter.TableName(dataset);
            bool stores = units.OfType<TableUnit>().SelectMany(static u => u.Statements).OfType<SqlCreateTableAs>()
                .Any(c => !c.Temporary && c.Table.StartsWith(schema + ".", StringComparison.OrdinalIgnoreCase));
            if (stores && !attached)
            {
                setup.Add(new SqlCommand($"CREATE SCHEMA IF NOT EXISTS {schema}"));
            }

            if (printed.Any(static s => s.Contains("eternal_logical_sequence", StringComparison.Ordinal)))
            {
                setup.Add(new SqlCommand("CREATE SEQUENCE IF NOT EXISTS eternal_logical_sequence"));
            }

            if (annotations.Get("@Engine", "duckdb")?.Arguments["threads"] is IntegerValue threads)
            {
                setup.Add(new SqlCommand($"SET threads TO {threads.Value.ToString(CultureInfo.InvariantCulture)}"));
            }

            foreach (string extension in annotations.Extensions)
            {
                string file = extension.EndsWith(".duckdb_extension", StringComparison.Ordinal) ? extension : extension + ".duckdb_extension";
                setup.Add(new SqlCommand($"LOAD '{file.Replace("'", "''", StringComparison.Ordinal)}'"));
            }

            setup.AddRange(macros);
            return setup.ToImmutable();
        }

        // A function compiled with @CompileAsUdf as a temporary macro (decision D8), defined after the functions it
        // calls; its parameters in head order.
        public FunctionQuery Macro(string name)
        {
            if (functions.TryGetValue(name, out FunctionQuery? done))
            {
                return done;
            }

            if (!defining.Add(name))
            {
                throw new LogicaCompileException($"Function {name} calls itself, which a macro cannot.", default);
            }

            FunctionQuery function = Algebra.Queries.Function(name);
            if (function.Error is { } error)
            {
                throw error;
            }

            // The value as rung 6 lowers a rule's terms: an aggregation in it is a subquery (G(x, y) --> List{…}).
            SqlExpression body = new QueryBuilder(this, function.Parameters.ToHashSet(StringComparer.Ordinal))
                .Scalar(Lowering.LowerTerm(function.Value!, Algebra.Substitute));
            macros.Add(new SqlCommand(
                $"CREATE OR REPLACE TEMP MACRO {SqlPrinter.Name(name)}({string.Join(", ", function.Parameters.Select(SqlPrinter.Name))}) AS ({SqlPrinter.Print(body)})"));
            defining.Remove(name);
            functions[name] = function;
            return function;
        }

        private string Temporary(RelationRef table)
        {
            string name = SqlPrinter.Name(table switch
            {
                StateRelation s => "logicanet_state_" + s.Member,
                LevelRelation l => "logicanet_level_" + l.Member + "_" + l.Level.ToString(CultureInfo.InvariantCulture),
                SnapshotRelation s => "logicanet_before_" + s.Member,
                _ => throw new InvalidOperationException($"No table for {table.Key}."),
            });
            temporaries.Add(name);
            return name;
        }

        // The table a loop's relation is read from: a level of flat recursion may live in another level's table.
        private string TableOf(RelationRef relation)
        {
            if (relation is LevelRelation level && Algebra.FixpointOf(level.Member) is { } loop
                && loop.Steps.FirstOrDefault(s => s.Relation == relation) is { } step)
            {
                return Temporary(step.Writes);
            }

            return Temporary(relation);
        }

        private SqlQuery WithCtes(ImmutableArray<RelationNode> ctes, SqlQuery body) =>
            ctes.IsEmpty
                ? body
                : new SqlWith([.. ctes.Select(c => new KeyValuePair<string, SqlQuery>(CteName(c.Ref), Body(c)))], body);

        private static string CteName(RelationRef relation) =>
            relation switch
            {
                HelperRelation h => h.Helper + "__" + h.Key[(h.Key.LastIndexOf(',') + 1)..^1],
                LevelRelation l => l.Member + "__level" + l.Level.ToString(CultureInfo.InvariantCulture),
                _ => relation.Key,
            };

        // A relation's query, with aliases of its own.
        private SqlQuery Body(RelationNode node) =>
            node.Body is { } body
                ? new QueryBuilder(this).Query(body)
                : throw new LogicaCompileException($"Relation {node.Ref.Key} has no query.", default);

        private static string OrderText(ImmutableArray<OrderKey> order) =>
            string.Join(", ", order.Select(static k => k.Direction is null ? k.Column : k.Column + " " + k.Direction));

        // The queries of one relation: aliases unique across its subqueries, so that a correlated column always names
        // the table it means, and different from the names of the columns they read (DuckDB compares names without
        // case and takes `Sensor.sensor` in a correlated subquery for the column sensor of a table in scope when an
        // alias is called Sensor: found binding every plan, T1 of the review).
        private sealed class QueryBuilder(Builder builder, IReadOnlySet<string>? parameters = null)
        {
            private readonly HashSet<string> aliases = new(StringComparer.OrdinalIgnoreCase);
            private readonly List<Scope> scopes = [];

            private SqlCompiler Compiler => builder.Compiler;

            // A term outside any query: a macro's body.
            public SqlExpression Scalar(QueryTerm term) => Expression(term);

            public SqlQuery Query(Operator op)
            {
                if (scopes.Count == 0)
                {
                    ReserveColumns(op);
                }

                return Relation(op);
            }

            private void ReserveColumns(Operator op)
            {
                switch (op)
                {
                    case Read read:
                        aliases.UnionWith(read.Columns.Where(static c => c != FieldKey.Rest).Select(ColumnName));
                        break;
                    case Join join:
                        join.Inputs.ToList().ForEach(ReserveColumns);
                        break;
                    case Unnest unnest:
                        ReserveColumns(unnest.Input);
                        ReserveColumns(unnest.List);
                        break;
                    case Filter filter:
                        ReserveColumns(filter.Input);
                        filter.Conjuncts.ToList().ForEach(ReserveColumns);
                        break;
                    case Project project:
                        ReserveColumns(project.Input);
                        project.Columns.ToList().ForEach(c => ReserveColumns(c.Term));
                        break;
                    case GroupBy group:
                        ReserveColumns(group.Input);
                        group.Columns.ToList().ForEach(c => ReserveColumns(c.Term));
                        break;
                    case UnionAll union:
                        union.Inputs.ToList().ForEach(ReserveColumns);
                        break;
                    case OrderLimit ordered:
                        ReserveColumns(ordered.Input);
                        break;
                }
            }

            private void ReserveColumns(QueryTerm term)
            {
                switch (term)
                {
                    case SubqueryValue subquery:
                        ReserveColumns(subquery.Body);
                        break;
                    case QueryCall call:
                        call.Arguments.ToList().ForEach(a => ReserveColumns(a.Value));
                        break;
                    case QueryRecord record:
                        record.Fields.ToList().ForEach(f => ReserveColumns(f.Value));
                        break;
                    case QueryList list:
                        list.Elements.ToList().ForEach(ReserveColumns);
                        break;
                    case QueryField field:
                        ReserveColumns(field.Record);
                        break;
                    case QueryIf conditional:
                        conditional.Branches.ToList().ForEach(b =>
                        {
                            ReserveColumns(b.Key);
                            ReserveColumns(b.Value);
                        });
                        ReserveColumns(conditional.Otherwise);
                        break;
                }
            }

            private SqlQuery Relation(Operator op) =>
                op switch
                {
                    UnionAll union => new SqlUnionAll([.. union.Inputs.Select(Relation)]),
                    OrderLimit ordered => new SqlOrdered(Relation(ordered.Input), ordered.Order.IsEmpty ? null : OrderText(ordered.Order), ordered.Limit),
                    Project or GroupBy => Rule(op),
                    EmptyRelation empty => new SqlSelect(
                        empty.Columns.IsEmpty
                            ? [new SqlItem(new SqlRaw("NULL"), "logica_value")]
                            : [.. empty.Columns.Select(static c => new SqlItem(new SqlRaw("NULL"), ColumnName(c)))],
                        [],
                        [new SqlRaw("false")],
                        []),
                    _ => throw new LogicaCompileException($"Unexpected operator {op.GetType().Name} at the top of a query.", default),
                };

            // AsSql: the select list, the tables and unnestings, the constraints, the group keys by position.
            private SqlSelect Rule(Operator rule)
            {
                (Operator input, ImmutableArray<SelectColumn> columns, bool grouped) = rule switch
                {
                    Project p => (p.Input, p.Columns, false),
                    GroupBy g => (g.Input, g.Columns, true),
                    _ => throw new InvalidOperationException(),
                };
                ImmutableArray<QueryTerm> conditions = [];
                if (input is Filter filter)
                {
                    conditions = filter.Conjuncts;
                    input = filter.Input;
                }

                var unnests = new List<Unnest>();
                while (input is Unnest unnest)
                {
                    unnests.Insert(0, unnest);
                    input = unnest.Input;
                }

                ImmutableArray<Read> reads = input switch
                {
                    Unit => [],
                    Read read => [read],
                    Join join => join.Inputs,
                    _ => throw new InvalidOperationException($"Unexpected source {input.GetType().Name}."),
                };

                var scope = new Scope([.. reads.Select(r => Alias(BaseName(r.Relation)))], []);
                foreach (Unnest unnest in unnests)
                {
                    scope.Unnests[unnest.Index] = Alias("u");
                }

                scopes.Add(scope);
                try
                {
                    var sources = new List<SqlSource>();
                    for (int i = 0; i < reads.Length; i++)
                    {
                        sources.Add(Source(reads[i].Relation, scope.Tables[i]));
                    }

                    var items = new List<SqlItem>();
                    var keys = new List<int>();
                    foreach (SelectColumn column in columns)
                    {
                        if (column.Field == FieldKey.Rest)
                        {
                            items.AddRange(Star(column.Term));
                            continue;
                        }

                        items.Add(new SqlItem(Expression(column.Term), ColumnName(column.Field)));
                        if (grouped && !column.IsAggregated)
                        {
                            keys.Add(items.Count);
                        }
                    }

                    foreach (Unnest unnest in unnests)
                    {
                        sources.Add(new SqlUnnestSource(Expression(unnest.List), scope.Unnests[unnest.Index]));
                    }

                    var where = conditions.Select(Expression).ToImmutableArray();
                    return new SqlSelect([.. items], [.. sources], where, [.. keys]);
                }
                finally
                {
                    scopes.RemoveAt(scopes.Count - 1);
                }
            }

            // '*' of a head: the row of a table as its columns; a record literal's fields (S20 fixed).
            private IEnumerable<SqlItem> Star(QueryTerm term) =>
                term switch
                {
                    QueryColumn { Field: var f } c when f == FieldKey.Rest => [new SqlItem(new SqlColumn(Table(c), null) { Except = c.Except }, null)],
                    QueryRecord record => record.Fields.Select(f => new SqlItem(Expression(f.Value), ColumnName(f.Key))),
                    _ => [new SqlItem(new SqlColumn(AliasOfStar(term), null), null)],
                };

            private string AliasOfStar(QueryTerm term)
            {
                string alias = Alias("rest");
                throw new LogicaCompileException($"A head's ..rest is not a row or a record ({term.GetType().Name}); alias {alias}.", default);
            }

            private string Alias(string name)
            {
                string alias = name;
                for (int k = 2; !aliases.Add(alias); k++)
                {
                    alias = name + "_" + k.ToString(CultureInfo.InvariantCulture);
                }

                return alias;
            }

            private static string BaseName(RelationRef relation) =>
                relation switch
                {
                    PredicateRelation p => p.Predicate,
                    FinalRelation f => f.Member,
                    StateRelation s => s.Member,
                    LevelRelation l => l.Member,
                    HelperRelation h => h.Helper,
                    _ => "t",
                };

            // TranslateTable: a read by the placement of what it reads.
            private SqlSource Source(RelationRef relation, string alias)
            {
                RelationNode node = builder.Algebra.Node(relation)!;
                return node.Placement switch
                {
                    Placement.Shared => new SqlTableSource(SqlPrinter.Name(CteName(relation)), alias),
                    Placement.Expanded => new SqlDerived(new QueryBuilder(builder).Query(node.Body!), alias),
                    Placement.Stored => new SqlTableSource(builder.StoredName(node.Table!), alias),
                    Placement.External => builder.StoredTableRead(node.Table!.Name) is { } stored
                        ? new SqlTableSource(stored, alias)
                        : External(node.Table!.Name, alias),
                    _ => new SqlTableSource(builder.TableOf(relation), alias),
                };
            }

            // A table of the database: `(…)` is SQL, without the backticks and the parentheses (UnquoteParenthesised):
            // `((SELECT …))` a subquery, `("file.csv")` a file DuckDB reads; a name is quoted as needed.
            private static SqlSource External(string name, string alias) =>
                name.Length > 4 && name.StartsWith("`(", StringComparison.Ordinal) && name.EndsWith(")`", StringComparison.Ordinal)
                    ? new SqlTableSource(name[2..^2], alias)
                    : new SqlTableSource(SqlPrinter.TableName(name), alias);

            private string Table(QueryColumn column) => scopes[^(1 + column.Up)].Tables[column.Table];

            private SqlExpression Expression(QueryTerm term)
            {
                switch (term)
                {
                    case QueryColumn column:
                        return column.Field == FieldKey.Rest
                            ? new SqlColumn(Table(column), null) { Except = column.Except }
                            : new SqlColumn(Table(column), ColumnName(column.Field));
                    case QueryUnnest unnest:
                        return new SqlColumn(scopes[^(1 + unnest.Up)].Unnests[unnest.Index], "unnested_pod");
                    case QueryLiteral literal:
                        return literal.Kind switch
                        {
                            "num" => new SqlRaw(literal.Text),
                            "str" => new SqlString(literal.Text),
                            "bool" => new SqlRaw(literal.Text),
                            "null" => new SqlRaw("null"),
                            "pred" => new SqlRaw("'predicate_name:" + literal.Text.Replace("'", "''", StringComparison.Ordinal) + "'"),
                            _ => throw new InvalidOperationException($"Unexpected literal {literal.Kind}."),
                        };
                    case QueryList list:
                        return new SqlList([.. list.Elements.Select(Expression)], list.Type is ListType { Element: var element } ? TypeOf(element) : null);
                    case QueryRecord record:
                        if (record.Fields.IsEmpty)
                        {
                            throw new LogicaCompileException("An empty record has no value in DuckDB.", default);
                        }

                        return new SqlStruct([.. record.Fields.Select(f => new KeyValuePair<string, SqlExpression>(ColumnName(f.Key), Expression(f.Value)))]);
                    case QueryField field:
                        return Field(field);
                    case QueryIf conditional:
                        return new SqlCase(
                            [.. conditional.Branches.Select(b => new KeyValuePair<SqlExpression, SqlExpression>(Expression(b.Key), Expression(b.Value)))],
                            Expression(conditional.Otherwise));
                    case SubqueryValue subquery:
                        return new SqlScalarQuery(Query(subquery.Body));
                    case QueryCall call:
                        return Call(call);
                    case QueryVariable variable when parameters?.Contains(variable.Name) == true:
                        return new SqlRaw(SqlPrinter.Name(variable.Name));
                    case QueryVariable variable:
                        throw new LogicaCompileException($"Variable {variable.Name} has no value.", default);
                    default:
                        throw new InvalidOperationException($"Unexpected term {term.GetType().Name}.");
                }
            }

            // A field of a record literal is its value; of an `if` of record literals the `if` of the fields
            // (SubIfStruct); else r.f.
            private SqlExpression Field(QueryField field)
            {
                string name = ColumnName(field.Field);
                if (field.Record is QueryRecord record && record.Fields.FirstOrDefault(f => f.Key == field.Field) is { Value: { } value })
                {
                    return Expression(value);
                }

                if (field.Record is QueryIf { Otherwise: QueryRecord otherwise } conditional
                    && conditional.Branches.All(static b => b.Value is QueryRecord))
                {
                    QueryTerm Of(QueryRecord r) =>
                        r.Fields.FirstOrDefault(f => f.Key == field.Field).Value
                        ?? throw new LogicaCompileException($"Expected field {name} missing in a record inside if statement.", default);
                    return new SqlCase(
                        [.. conditional.Branches.Select(b => new KeyValuePair<SqlExpression, SqlExpression>(Expression(b.Key), Expression(Of((QueryRecord)b.Value))))],
                        Expression(Of(otherwise)));
                }

                return new SqlField(Expression(field.Record), name);
            }

            // ConvertToSql of a call, in the reference's order of cases.
            private SqlExpression Call(QueryCall call)
            {
                string name = call.Function;
                var arguments = call.Arguments;
                QueryTerm? Argument(int index) => arguments.FirstOrDefault(a => a.Key == FieldKey.Of(index)).Value;

                if (Functions.Analytic.TryGetValue(name, out string? analytic))
                {
                    int expected = name.StartsWith("Window", StringComparison.Ordinal) ? 4 : 3;
                    if (arguments.Length != expected)
                    {
                        throw new LogicaCompileException($"Function {name} must have {expected} arguments.", default);
                    }

                    SqlExpression ListArgument(QueryTerm? term) =>
                        term is QueryList list
                            ? new SqlText([.. list.Elements.SelectMany((e, i) => i == 0 ? new object[] { Expression(e) } : [", ", Expression(e)])])
                            : throw new LogicaCompileException("Analytic list argument must resolve to list literal.", default);
                    var parts = new List<SqlExpression> { Expression(Argument(0)!), ListArgument(Argument(1)), ListArgument(Argument(2)) };
                    if (expected == 4)
                    {
                        parts.Add(Expression(Argument(3)!));
                    }

                    return new SqlTemplate(analytic, [.. parts]);
                }

                switch (name)
                {
                    case "SqlExpr":
                        return SqlExpr(call);
                    case "TypeRepr":
                        return call.Type is null
                            ? throw new LogicaCompileException("TypeRepr has no resolved type.", default)
                            : Sample(call.Type);
                    case "Cast" or "TryCast":
                        return Cast(call, name == "TryCast");
                    case "FlagValue":
                        return FlagValue(call);
                }

                if (Functions.Function(name) is { } function && !(name == "-" && arguments.Length == 2))
                {
                    if (arguments.Length < function.Min || arguments.Length > function.Max)
                    {
                        string max = function.Max == int.MaxValue ? "inf" : function.Max.ToString(CultureInfo.InvariantCulture);
                        throw new LogicaCompileException(
                            $"Built-in function {name} takes ({function.Min}, {max}) arguments, but {arguments.Length} arguments were given.", default);
                    }

                    return new SqlTemplate(function.Template, [.. Enumerable.Range(0, arguments.Length).Select(i => Expression(Argument(i)
                        ?? throw new LogicaCompileException($"Built-in function {name} takes positional arguments.", default)))]);
                }

                if (Functions.IsUnsupported(name))
                {
                    throw new LogicaCompileException($"Function {name} is not supported by DuckDB dialect.", default);
                }

                if (Compiler.model.Annotations.CompileAsUdf.Contains(name, StringComparer.Ordinal))
                {
                    FunctionQuery macro = builder.Macro(name);
                    var values = macro.Keys.Select(k => arguments.FirstOrDefault(a => ColumnName(a.Key) == k).Value).ToList();
                    if (values.Any(static v => v is null) || arguments.Length != macro.Keys.Length)
                    {
                        string signature = $"{name}({string.Join(", ", macro.Keys.Select(static k => "{" + k + "}"))})";
                        throw new LogicaCompileException($"Function {name} call is inconsistent with its signature {signature}.", default);
                    }

                    return new SqlTemplate(SqlPrinter.Name(name) + "({*})", [.. values.Select(v => Expression(v!))]);
                }

                if (Functions.Infix.TryGetValue(name, out string? infix))
                {
                    QueryTerm left = arguments.First(static a => a.Key == FieldKey.Left).Value;
                    QueryTerm right = arguments.First(static a => a.Key == FieldKey.Right).Value;
                    return new SqlTemplate(infix, [Expression(left), Expression(right)]);
                }

                throw new LogicaCompileException($"Unsupported supposedly built-in function: {name}.", default);
            }

            // SqlExpr(template, {args}): Python's str.format with named holes; {{ and }} are braces.
            private SqlText SqlExpr(QueryCall call)
            {
                string template = ((QueryLiteral)call.Arguments.First(static a => a.Key == FieldKey.Of(0)).Value).Text;
                if (template.StartsWith("PrintToConsole(", StringComparison.Ordinal))
                {
                    // The library's PrintToConsole calls a function DuckDB does not have (S10): an error until a host
                    // offers one (decision D9).
                    throw new LogicaCompileException("PrintToConsole needs a host that offers it; DuckDB has no such function.", default);
                }

                var record = (QueryRecord)call.Arguments.First(static a => a.Key == FieldKey.Of(1)).Value;
                var parts = new List<object>();
                var literal = new System.Text.StringBuilder();
                for (int i = 0; i < template.Length; i++)
                {
                    char c = template[i];
                    if ((c == '{' || c == '}') && i + 1 < template.Length && template[i + 1] == c)
                    {
                        literal.Append(c);
                        i++;
                        continue;
                    }

                    if (c == '{' && template.IndexOf('}', i) is var end and > 0)
                    {
                        string hole = template[(i + 1)..end];
                        FieldKey key = int.TryParse(hole, NumberStyles.None, CultureInfo.InvariantCulture, out int position) ? FieldKey.Of(position) : FieldKey.Of(hole);
                        QueryTerm value = record.Fields.FirstOrDefault(f => f.Key == key).Value
                            ?? throw new LogicaCompileException($"SqlExpr's template names {hole}, which its arguments lack.", default);
                        parts.Add(literal.ToString());
                        literal.Clear();
                        parts.Add(Expression(value));
                        i = end;
                        continue;
                    }

                    literal.Append(c);
                }

                parts.Add(literal.ToString());
                return new SqlText([.. parts]);
            }

            // Cast(x, "T"), TryCast(x, "T"); with a record literal, a cast to its type.
            private SqlExpression Cast(QueryCall call, bool isTry)
            {
                QueryTerm? value = call.Arguments.FirstOrDefault(static a => a.Key == FieldKey.Of(0)).Value;
                QueryTerm? target = call.Arguments.FirstOrDefault(static a => a.Key == FieldKey.Of(1)).Value;
                if (call.Arguments.Length == 2 && value is not null && target is QueryRecord)
                {
                    SqlType type = TypeOf(target.Type)
                        ?? throw new LogicaCompileException("Type is needed, but not determined for a record of Cast. Please give hints with ~ operator!", default);
                    return new SqlCast(Expression(value), type, isTry);
                }

                if (call.Arguments.Length != 2 || value is null || target is not QueryLiteral { Kind: "str" } literal)
                {
                    throw new LogicaCompileException("Cast must have 2 arguments and the second argument must be a string literal.", default);
                }

                return new SqlText([isTry ? "TRY_CAST(" : "CAST(", Expression(value), " AS " + literal.Text + ")"]);
            }

            private SqlString FlagValue(QueryCall call)
            {
                if (call.Arguments.Length != 1 || call.Arguments[0].Value is not QueryLiteral { Kind: "str" } literal)
                {
                    throw new LogicaCompileException("FlagValue argument must be a string literal.", default);
                }

                if (!Compiler.model.Annotations.FlagValues.TryGetValue(literal.Text, out AnnotationValue? value))
                {
                    throw new LogicaCompileException($"Unspecified flag: {literal.Text}", default);
                }

                return new SqlString(value is StringValue s ? s.Value : value.ToString() ?? string.Empty);
            }

            private sealed record Scope(string[] Tables, Dictionary<int, string> Unnests);
        }
    }
}
