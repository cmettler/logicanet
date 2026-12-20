using System.Collections.Immutable;

namespace Logicanet.Compiler.Sql;

/// <summary>
/// An expression of rung 7's DuckDB syntax tree (report 11 §6.2). The tree holds what the reference prints and no
/// more: functions and operators are the reference's templates (<see cref="SqlTemplate"/>), so their parentheses and
/// argument order are its own; names are quoted by the printer.
/// </summary>
public abstract record SqlExpression;

/// <summary>Text printed as it is: a number as written (DuckDB types it: report 11 §1.1), <c>true</c>, <c>null</c>.</summary>
public sealed record SqlRaw(string Text) : SqlExpression;

/// <summary>A string literal; printed <c>E'…'</c> with backslashes doubled, as the reference prints it.</summary>
public sealed record SqlString(string Value) : SqlExpression;

/// <summary><c>alias.column</c>; without a column the row of the alias as a record.</summary>
public sealed record SqlColumn(string Alias, string? Column) : SqlExpression
{
    /// <summary>For the row (<see cref="Column"/> null): columns it leaves out, printed <c>EXCLUDE</c>; as a value the
    /// row is then <c>struct_pack(*COLUMNS(t.* EXCLUDE (…)))</c>, since DuckDB has no function that removes a field
    /// from a struct.</summary>
    public ImmutableArray<string> Except { get; init; } = [];

    /// <summary>For the row as a value: its fields, when rung 4 knows them (in the order rung 7 types a record, the
    /// excepted ones left out), so a target without DuckDB's name for a table's row can spell it out
    /// (<c>struct_pack(a := t.a, …)</c> for DbspNet).</summary>
    public ImmutableArray<string> Fields { get; init; } = [];
}

/// <summary>A function or operator by template: <c>{0}</c>, <c>{1}</c> are the arguments, <c>{*}</c> all of them
/// joined by commas.</summary>
public sealed record SqlTemplate(string Template, ImmutableArray<SqlExpression> Arguments) : SqlExpression;

/// <summary>A call of a DuckDB function, aggregate or macro (U2): <c>function(a, b, name := c)</c>.</summary>
public sealed record SqlCall(string Function, ImmutableArray<SqlExpression> Arguments, ImmutableArray<KeyValuePair<string, SqlExpression>> Named) : SqlExpression;

/// <summary><c>SqlExpr(template, {args})</c>: text with the arguments' SQL in its holes.</summary>
public sealed record SqlText(ImmutableArray<object> Parts) : SqlExpression;

/// <summary>A list literal, cast to its element type (<c>[1, 2]::double[]</c>) when it has one.</summary>
public sealed record SqlList(ImmutableArray<SqlExpression> Elements, SqlType? ElementType) : SqlExpression;

/// <summary>A record literal <c>{f: e, …}</c>.</summary>
public sealed record SqlStruct(ImmutableArray<KeyValuePair<string, SqlExpression>> Fields) : SqlExpression;

/// <summary>A field of a record, <c>(r).f</c>.</summary>
public sealed record SqlField(SqlExpression Record, string Name) : SqlExpression;

/// <summary><c>CASE WHEN … THEN … ELSE … END</c>.</summary>
public sealed record SqlCase(ImmutableArray<KeyValuePair<SqlExpression, SqlExpression>> Branches, SqlExpression Otherwise) : SqlExpression;

/// <summary><c>(e::T)</c>, or <c>TRY_CAST(e AS T)</c>.</summary>
public sealed record SqlCast(SqlExpression Operand, SqlType Type, bool Try) : SqlExpression;

/// <summary>A scalar subquery in parentheses.</summary>
public sealed record SqlScalarQuery(SqlQuery Query) : SqlExpression;

/// <summary>A DuckDB type.</summary>
public abstract record SqlType;

/// <summary><c>double</c>, <c>text</c>, <c>bool</c>, <c>timestamp</c>, or a type written in the program.</summary>
public sealed record SqlAtomType(string Name) : SqlType;

/// <summary><c>T[]</c>.</summary>
public sealed record SqlListType(SqlType Element) : SqlType;

/// <summary><c>STRUCT(f T, …)</c>: record types are printed in place (decision of 2026-12-14, D2).</summary>
public sealed record SqlStructType(ImmutableArray<KeyValuePair<string, SqlType>> Fields) : SqlType;

/// <summary>True when two tables hold the same rows as bags (fixpoint detection): <c>NOT EXISTS ((SELECT * FROM a
/// EXCEPT ALL SELECT * FROM b) UNION ALL (SELECT * FROM b EXCEPT ALL SELECT * FROM a))</c>; empty equals empty.</summary>
public sealed record SqlSameBag(string Left, string Right) : SqlExpression;

/// <summary>A query.</summary>
public abstract record SqlQuery;

/// <summary><c>SELECT items FROM sources WHERE conditions GROUP BY positions</c>.</summary>
public sealed record SqlSelect(
    ImmutableArray<SqlItem> Items,
    ImmutableArray<SqlSource> From,
    ImmutableArray<SqlExpression> Where,
    ImmutableArray<int> GroupBy) : SqlQuery;

/// <summary>An item of a select list: <c>e AS name</c>, or <c>alias.*</c> when <paramref name="Name"/> is null and the
/// value is a <see cref="SqlColumn"/> without a column.</summary>
public sealed record SqlItem(SqlExpression Value, string? Name);

/// <summary>The bag union of queries, by column name (<c>UNION ALL BY NAME</c>: report 10, R11 fixed).</summary>
public sealed record SqlUnionAll(ImmutableArray<SqlQuery> Branches) : SqlQuery;

/// <summary>A query ordered and limited: <c>@OrderBy</c> as written, <c>@Limit</c>.</summary>
public sealed record SqlOrdered(SqlQuery Input, string? OrderBy, long? Limit) : SqlQuery;

/// <summary>A recursive CTE's definition (F1, the least fixpoint): <c>name(columns) [USING KEY (key)] AS (anchor UNION
/// (step))</c>; only the value of a CTE of a <see cref="SqlWith"/>, which is then <c>WITH RECURSIVE</c>.
/// <paramref name="Key"/> holds the key columns and aggregates as printed (<c>tag</c>, <c>min("d__v")</c>); empty for a
/// plain semi-naive <c>UNION</c>.</summary>
public sealed record SqlRecursive(ImmutableArray<string> Columns, ImmutableArray<string> Key, SqlQuery Anchor, SqlQuery Step) : SqlQuery;

/// <summary><c>WITH name AS (query), … body</c>.</summary>
public sealed record SqlWith(ImmutableArray<KeyValuePair<string, SqlQuery>> Ctes, SqlQuery Body) : SqlQuery;

/// <summary>An item of FROM.</summary>
public abstract record SqlSource(string Alias);

/// <summary>A table: a CTE, a stored or temporary table, or a table of the database; <paramref name="Table"/> is
/// printed as it is (a name the printer has quoted already).</summary>
public sealed record SqlTableSource(string Table, string Alias) : SqlSource(Alias);

/// <summary>A query in parentheses: an inline relation (<c>@NoWith</c>).</summary>
public sealed record SqlDerived(SqlQuery Query, string Alias) : SqlSource(Alias);

/// <summary><c>(select unnest(list) as unnested_pod) as alias</c>: the element is <c>alias.unnested_pod</c>.</summary>
public sealed record SqlUnnestSource(SqlExpression List, string Alias) : SqlSource(Alias);

/// <summary>A call of a DuckDB table function or table macro (U2): <c>function(a, b, name := c) AS alias</c>; its
/// arguments may use the items of FROM before it (DuckDB's lateral call).</summary>
public sealed record SqlFunctionSource(string Function, ImmutableArray<SqlExpression> Arguments, ImmutableArray<KeyValuePair<string, SqlExpression>> Named, string Alias)
    : SqlSource(Alias);

/// <summary>A statement.</summary>
public abstract record SqlStatement;

/// <summary>A query whose rows are read.</summary>
public sealed record SqlQueryStatement(SqlQuery Query) : SqlStatement;

/// <summary><c>CREATE [OR REPLACE] [TEMP] TABLE table AS query</c>.</summary>
public sealed record SqlCreateTableAs(string Table, SqlQuery Query, bool Replace, bool Temporary) : SqlStatement;

/// <summary><c>COPY table TO 'file'</c>.</summary>
public sealed record SqlCopyTo(string Table, string File) : SqlStatement;

/// <summary><c>DROP TABLE IF EXISTS table</c>.</summary>
public sealed record SqlDropTable(string Table) : SqlStatement;

/// <summary>A statement of the setup, printed as it is: <c>create schema</c>, <c>create sequence</c>,
/// <c>set threads</c>, <c>LOAD</c>, <c>ATTACH</c>, a macro.</summary>
public sealed record SqlCommand(string Text) : SqlStatement;
