using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Globalization;
using System.Text;

namespace Logicanet.Compiler.Sql;

/// <summary>The SQL a tree is printed for.</summary>
public enum SqlTarget
{
    /// <summary>DuckDB 2.0.1: rung 7's plans.</summary>
    DuckDb,

    /// <summary>DbspNet's SQL (step 5 of report 13, <c>Logicanet.Compiler.Dbsp</c>): DuckDB's meaning, spelled where
    /// DbspNet lacks DuckDB's form: unions by position, group keys as expressions, plain strings, string keys of record
    /// literals, DbspNet's keywords quoted.</summary>
    DbspNet,
}

/// <summary>
/// Prints rung 7's syntax tree as DuckDB SQL (report 11 §6.3): names quoted when they are not plain identifiers or are
/// keywords of DuckDB (S13, S14 fixed), numbers as written, strings as the reference's <c>E'…'</c>, record types in
/// place, one item per line.
/// </summary>
public sealed class SqlPrinter
{
    // DuckDB 2.0.1's keywords that are not unreserved (duckdb_keywords(): reserved, column_name, type_function).
    private static readonly FrozenSet<string> Keywords = (
        "all analyse analyze and anti any array as asc asof asymmetric at authorization between bigint binary bit boolean "
        + "both by case cast char character check coalesce collate collation column columns concurrently constraint "
        + "create cross dec decimal default deferrable desc describe distinct do else end except exists extract false "
        + "fetch float for foreign freeze from full generated glob group grouping grouping_id having ilike in initially "
        + "inner inout int integer intersect interval into is isnull join lambda lateral leading left like limit map "
        + "national natural nchar none not notnull null nullif numeric offset on only or order out outer overlaps overlay "
        + "pivot pivot_longer pivot_wider placing position positional precision primary qualify real references "
        + "returning right row select semi setof show similar smallint some struct substring summarize symmetric table "
        + "tablesample then time timestamp to trailing treat trim true try_cast tuple union unique unpack unpivot using "
        + "values varchar variadic verbose when where window with xmlattributes xmlconcat xmlelement xmlexists "
        + "xmlforest xmlnamespaces xmlparse xmlpi xmlroot xmlserialize xmltable")
        .Split(' ').ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    // DbspNet's keywords (its lexer's): a column of that name is quoted there, where DuckDB reads it bare.
    private static readonly FrozenSet<string> DbspNetKeywords = (
        "select from where group by having as window with recursive create table view inner left right full outer "
        + "cross join on using union all intersect except order limit offset fetch first next row rows only asc desc "
        + "nulls last and or not is null true false in between distinct exists cast coalesce case when then else end "
        + "primary key lateness int integer bigint tinyint smallint real double precision decimal numeric varchar char "
        + "text boolean bool date time timestamp interval extract")
        .Split(' ').ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    // DuckDB's names of types that DbspNet spells otherwise (a type written in a program is DuckDB's; INT8 is BIGINT).
    private static readonly FrozenDictionary<string, string> DbspNetTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["int64"] = "BIGINT", ["int8"] = "BIGINT", ["long"] = "BIGINT",
        ["int32"] = "INTEGER", ["int4"] = "INTEGER", ["signed"] = "INTEGER",
        ["int16"] = "SMALLINT", ["int2"] = "SMALLINT", ["short"] = "SMALLINT",
        ["int1"] = "TINYINT",
        ["float64"] = "DOUBLE", ["float8"] = "DOUBLE",
        ["float32"] = "REAL", ["float4"] = "REAL", ["float"] = "REAL",
        ["string"] = "VARCHAR", ["bpchar"] = "VARCHAR",
        ["logical"] = "BOOLEAN",
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private readonly StringBuilder text = new();
    private readonly SqlTarget target;
    private int indent;

    private SqlPrinter(SqlTarget target = SqlTarget.DuckDb) => this.target = target;

    /// <summary>The keywords of DbspNet's lexer the printer quotes for it (kept equal to DbspNet's by a test).</summary>
    public static IReadOnlySet<string> DbspNetKeywordSet => DbspNetKeywords;

    /// <summary>The SQL of a statement.</summary>
    public static string Print(SqlStatement statement) => Print(statement, SqlTarget.DuckDb);

    /// <summary>The SQL of a statement, for <paramref name="target"/>.</summary>
    public static string Print(SqlStatement statement, SqlTarget target)
    {
        ArgumentNullException.ThrowIfNull(statement);
        var printer = new SqlPrinter(target);
        printer.Statement(statement);
        return printer.text.ToString();
    }

    /// <summary>The SQL of a query.</summary>
    public static string Print(SqlQuery query) => Print(query, SqlTarget.DuckDb);

    /// <summary>The SQL of a query, for <paramref name="target"/>.</summary>
    public static string Print(SqlQuery query, SqlTarget target)
    {
        ArgumentNullException.ThrowIfNull(query);
        var printer = new SqlPrinter(target);
        printer.Query(query);
        return printer.text.ToString();
    }

    /// <summary>The SQL of an expression.</summary>
    public static string Print(SqlExpression expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        var printer = new SqlPrinter();
        printer.Expression(expression);
        return printer.text.ToString();
    }

    /// <summary>A name as DuckDB reads it: quoted when it is not a plain identifier or is a keyword.</summary>
    public static string Name(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return IsPlain(name) && !Keywords.Contains(name) ? name : "\"" + name.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    /// <summary>A table's name as written in the program (<c>schema.table</c>, possibly back-quoted: R18 fixed), each
    /// part quoted as needed.</summary>
    public static string TableName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        string bare = name.Length > 1 && name[0] == '`' && name[^1] == '`' ? name[1..^1] : name;
        return string.Join('.', bare.Split('.').Select(Name));
    }

    /// <summary>A string literal as the reference prints it on DuckDB (<c>StrLiteral</c>).</summary>
    public static string StringLiteral(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return "E'" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "''", StringComparison.Ordinal)
            .Replace("\t", "\\t", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal) + "'";
    }

    /// <summary>A name as <paramref name="target"/> reads it: for DbspNet also quoted when it is one of DbspNet's
    /// keywords (<c>first</c>, <c>key</c>, <c>date</c>, …), which DuckDB reads as names.</summary>
    public static string Name(string name, SqlTarget target)
    {
        ArgumentNullException.ThrowIfNull(name);
        return target == SqlTarget.DbspNet && IsPlain(name) && !Keywords.Contains(name) && DbspNetKeywords.Contains(name)
            ? "\"" + name + "\""
            : Name(name);
    }

    // A column or alias as the target reads it.
    private string N(string name) => Name(name, target);

    // A string literal as the target reads it: DbspNet's are SQL's, the characters as they are.
    private string Str(string value) =>
        target == SqlTarget.DbspNet ? "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'" : StringLiteral(value);

    private static bool IsPlain(string name) =>
        name.Length > 0 && (char.IsAsciiLetter(name[0]) || name[0] == '_') && name.All(static c => char.IsAsciiLetterOrDigit(c) || c == '_');

    private void NewLine() => text.Append('\n').Append(' ', indent * 2);

    private void Exclude(ImmutableArray<string> columns)
    {
        if (!columns.IsEmpty)
        {
            text.Append(" EXCLUDE (").AppendJoin(", ", columns.Select(N)).Append(')');
        }
    }

    private void Statement(SqlStatement statement)
    {
        switch (statement)
        {
            case SqlQueryStatement q:
                Query(q.Query);
                break;
            case SqlCreateTableAs c:
                text.Append(c.Replace ? "CREATE OR REPLACE " : "CREATE ").Append(c.Temporary ? "TEMP TABLE " : "TABLE ")
                    .Append(c.Table).Append(" AS");
                NewLine();
                Query(c.Query);
                break;
            case SqlCopyTo copy:
                text.Append("COPY ").Append(copy.Table).Append(" TO '").Append(copy.File.Replace("'", "''", StringComparison.Ordinal)).Append('\'');
                break;
            case SqlDropTable drop:
                text.Append("DROP TABLE IF EXISTS ").Append(drop.Table);
                break;
            case SqlCommand command:
                text.Append(command.Text);
                break;
            default:
                throw new ArgumentException($"Unexpected statement {statement.GetType().Name}.", nameof(statement));
        }
    }

    private void Query(SqlQuery query)
    {
        switch (query)
        {
            case SqlSelect select:
                Select(select);
                break;
            case SqlUnionAll union when target == SqlTarget.DbspNet:
                UnionByPosition(union);
                break;
            case SqlUnionAll union:
                for (int i = 0; i < union.Branches.Length; i++)
                {
                    if (i > 0)
                    {
                        NewLine();
                        text.Append("UNION ALL BY NAME");
                        NewLine();
                    }

                    Nested(union.Branches[i]);
                }

                break;
            case SqlOrdered ordered:
                if (ordered.Input is SqlSelect)
                {
                    Query(ordered.Input);
                }
                else
                {
                    text.Append("SELECT * FROM ");
                    Nested(ordered.Input);
                    text.Append(" AS ordered_relation");
                }

                if (ordered.OrderBy is not null)
                {
                    NewLine();
                    text.Append("ORDER BY ").Append(target == SqlTarget.DbspNet ? NullsLast(ordered.OrderBy) : ordered.OrderBy);
                }

                if (ordered.Limit is { } limit)
                {
                    NewLine();
                    text.Append("LIMIT ").Append(limit.ToString(CultureInfo.InvariantCulture));
                }

                break;
            case SqlWith with:
                if (with.Ctes.Length > 0)
                {
                    text.Append(with.Ctes.Any(static c => c.Value is SqlRecursive) ? "WITH RECURSIVE " : "WITH ");
                    for (int i = 0; i < with.Ctes.Length; i++)
                    {
                        if (i > 0)
                        {
                            text.Append(',');
                            NewLine();
                        }

                        WriteCte(with.Ctes[i].Key, with.Ctes[i].Value);
                    }

                    NewLine();
                }

                Query(with.Body);
                break;
            default:
                throw new ArgumentException($"Unexpected query {query.GetType().Name}.", nameof(query));
        }
    }

    /// <summary>One CTE of a WITH list: <c>name AS (query)</c>, or a recursive CTE's header and body.</summary>
    public static string Cte(string name, SqlQuery query)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(query);
        var printer = new SqlPrinter();
        printer.WriteCte(name, query);
        return printer.text.ToString();
    }

    private void WriteCte(string name, SqlQuery query)
    {
        if (query is SqlRecursive recursive)
        {
            text.Append(Name(name)).Append('(').AppendJoin(", ", recursive.Columns.Select(N)).Append(')');
            if (!recursive.Key.IsEmpty)
            {
                text.Append(" USING KEY (").AppendJoin(", ", recursive.Key).Append(')');
            }

            text.Append(" AS (");
            indent++;
            NewLine();
            Query(recursive.Anchor);
            NewLine();
            text.Append("UNION");
            NewLine();
            Nested(recursive.Step);
            indent--;
            NewLine();
            text.Append(')');
            return;
        }

        text.Append(Name(name)).Append(" AS ");
        Nested(query);
    }

    // A query in parentheses, indented.
    private void Nested(SqlQuery query)
    {
        text.Append('(');
        indent++;
        NewLine();
        Query(query);
        indent--;
        NewLine();
        text.Append(')');
    }

    private void Select(SqlSelect select)
    {
        text.Append("SELECT");
        indent++;
        for (int i = 0; i < select.Items.Length; i++)
        {
            NewLine();
            SqlItem item = select.Items[i];
            if (item.Name is null && item.Value is SqlColumn { Column: null } star)
            {
                text.Append(N(star.Alias)).Append(".*");
                Exclude(star.Except);
            }
            else
            {
                Expression(item.Value);
                text.Append(" AS ").Append(N(item.Name ?? "value"));
            }

            if (i < select.Items.Length - 1)
            {
                text.Append(',');
            }
        }

        indent--;
        if (select.From.Length > 0)
        {
            NewLine();
            text.Append("FROM");
            indent++;
            for (int i = 0; i < select.From.Length; i++)
            {
                NewLine();
                Source(select.From[i]);
                if (i < select.From.Length - 1)
                {
                    text.Append(',');
                }
            }

            indent--;
        }

        if (select.Where.Length > 0)
        {
            NewLine();
            text.Append("WHERE");
            indent++;
            for (int i = 0; i < select.Where.Length; i++)
            {
                NewLine();
                Expression(select.Where[i]);
                if (i < select.Where.Length - 1)
                {
                    text.Append(" AND");
                }
            }

            indent--;
        }

        if (select.GroupBy.Length > 0 && target == SqlTarget.DbspNet)
        {
            // DbspNet groups by expressions only (a number there is a constant key): the items' values.
            NewLine();
            text.Append("GROUP BY ");
            for (int i = 0; i < select.GroupBy.Length; i++)
            {
                text.Append(i > 0 ? ", " : string.Empty);
                SqlItem key = select.Items[select.GroupBy[i] - 1];
                if (key.Name is null && key.Value is SqlColumn { Column: null })
                {
                    throw new LogicaCompileException("A group key that is a whole row has no DbspNet spelling.", default);
                }

                Expression(key.Value);
            }
        }
        else if (select.GroupBy.Length > 0)
        {
            NewLine();
            text.Append("GROUP BY ").AppendJoin(", ", select.GroupBy.Select(static p => p.ToString(CultureInfo.InvariantCulture)));
        }
    }

    // UNION ALL BY NAME for DbspNet, which unites by position: every branch's columns in the order of the first branch
    // whose names are known; a SELECT branch with its items in that order, any other branch selected from by name.
    private void UnionByPosition(SqlUnionAll union)
    {
        ImmutableArray<SqlQuery> branches = [.. union.Branches.SelectMany(Flatten)];
        string[]? order = branches.Select(Names).FirstOrDefault(static n => n is not null);
        for (int i = 0; i < branches.Length; i++)
        {
            if (i > 0)
            {
                NewLine();
                text.Append("UNION ALL");
                NewLine();
            }

            SqlQuery branch = branches[i];
            if (order is null || Names(branch) is { } names && names.SequenceEqual(order, StringComparer.Ordinal))
            {
                Branch(branch);
            }
            else if (branch is SqlSelect select && Names(select) is { } own
                && own.Order(StringComparer.Ordinal).SequenceEqual(order.Order(StringComparer.Ordinal), StringComparer.Ordinal))
            {
                Select(select with { Items = [.. order.Select(n => select.Items.First(item => item.Name == n))] });
            }
            else
            {
                Select(new SqlSelect([.. order.Select(n => new SqlItem(new SqlColumn("logicanet_branch", n), n))], [new SqlDerived(branch, "logicanet_branch")], [], []));
            }
        }

        static IEnumerable<SqlQuery> Flatten(SqlQuery query) =>
            query is SqlUnionAll inner ? inner.Branches.SelectMany(Flatten) : [query];
    }

    // A branch of a union by position: a SELECT as it is, anything else selected from.
    private void Branch(SqlQuery branch)
    {
        if (branch is SqlSelect select)
        {
            Select(select);
        }
        else
        {
            text.Append("SELECT * FROM ");
            Nested(branch);
            text.Append(" AS logicanet_branch");
        }
    }

    // The column names of a query when they are known from its text: a SELECT without a whole row, or what it wraps.
    private static string[]? Names(SqlQuery query) =>
        query switch
        {
            SqlSelect select when select.Items.All(static i => i.Name is not null) => [.. select.Items.Select(static i => i.Name!)],
            SqlUnionAll union => union.Branches.Select(Names).FirstOrDefault(static n => n is not null),
            SqlOrdered ordered => Names(ordered.Input),
            SqlWith with => Names(with.Body),
            _ => null,
        };

    // @OrderBy's keys for DbspNet: a key's column quoted as DbspNet needs, and DuckDB's NULLS LAST spelled out (DbspNet
    // puts NULLs first under DESC, as PostgreSQL does).
    private string NullsLast(string order) =>
        string.Join(", ", order.Split(", ").Select(key =>
        {
            int space = key.IndexOf(' ', StringComparison.Ordinal);
            string column = space < 0 ? key : key[..space];
            string rest = space < 0 ? string.Empty : key[space..];
            return (IsPlain(column) ? N(column) : column) + rest
                + (rest.Contains("nulls", StringComparison.OrdinalIgnoreCase) ? string.Empty : " NULLS LAST");
        }));

    // A call's arguments: the positional ones, then name := value.
    private void Arguments(ImmutableArray<SqlExpression> positional, ImmutableArray<KeyValuePair<string, SqlExpression>> named)
    {
        bool first = true;
        foreach (SqlExpression argument in positional)
        {
            text.Append(first ? string.Empty : ", ");
            Expression(argument);
            first = false;
        }

        foreach (var (name, value) in named)
        {
            text.Append(first ? string.Empty : ", ").Append(Name(name)).Append(" := ");
            Expression(value);
            first = false;
        }
    }

    private void Source(SqlSource source)
    {
        switch (source)
        {
            case SqlTableSource table:
                text.Append(table.Table).Append(" AS ").Append(N(table.Alias));
                break;
            case SqlDerived derived:
                Nested(derived.Query);
                text.Append(" AS ").Append(N(derived.Alias));
                break;
            case SqlUnnestSource unnest:
                text.Append("(select unnest(");
                Expression(unnest.List);
                text.Append(") as unnested_pod) as ").Append(N(unnest.Alias));
                break;
            case SqlFunctionSource function:
                text.Append(Name(function.Function)).Append('(');
                Arguments(function.Arguments, function.Named);
                text.Append(") AS ").Append(N(function.Alias));
                break;
            default:
                throw new ArgumentException($"Unexpected source {source.GetType().Name}.", nameof(source));
        }
    }

    private void Expression(SqlExpression expression)
    {
        switch (expression)
        {
            case SqlRaw raw:
                text.Append(raw.Text);
                break;
            case SqlString s:
                text.Append(Str(s.Value));
                break;
            case SqlColumn { Column: null } row when target == SqlTarget.DbspNet:
                // DuckDB reads a table's name as its row, a STRUCT of its columns (and *COLUMNS for a row less some of
                // them); DbspNet has neither, so the fields are spelled out.
                if (row.Fields.IsEmpty)
                {
                    throw new LogicaCompileException("A row read as a value whose fields are not known has no DbspNet spelling.", default);
                }

                text.Append("struct_pack(");
                for (int i = 0; i < row.Fields.Length; i++)
                {
                    text.Append(i > 0 ? ", " : string.Empty).Append(N(row.Fields[i])).Append(" := ").Append(N(row.Alias)).Append('.').Append(N(row.Fields[i]));
                }

                text.Append(')');
                break;
            case SqlColumn { Column: null, Except.IsEmpty: false } row:
                text.Append("struct_pack(*COLUMNS(").Append(N(row.Alias)).Append(".*");
                Exclude(row.Except);
                text.Append("))");
                break;
            case SqlColumn column:
                text.Append(N(column.Alias));
                if (column.Column is not null)
                {
                    text.Append('.').Append(N(column.Column));
                }

                break;
            case SqlTemplate template:
                Template(template);
                break;
            case SqlCall call:
                text.Append(Name(call.Function)).Append('(');
                Arguments(call.Arguments, call.Named);
                text.Append(')');
                break;
            case SqlSameBag same:
                text.Append("NOT EXISTS ((SELECT * FROM ").Append(same.Left).Append(" EXCEPT ALL SELECT * FROM ").Append(same.Right)
                    .Append(") UNION ALL (SELECT * FROM ").Append(same.Right).Append(" EXCEPT ALL SELECT * FROM ").Append(same.Left).Append("))");
                break;
            case SqlText sqlText:
                foreach (object part in sqlText.Parts)
                {
                    if (part is SqlExpression e)
                    {
                        Expression(e);
                    }
                    else
                    {
                        text.Append((string)part);
                    }
                }

                break;
            case SqlList list:
                text.Append('[');
                for (int i = 0; i < list.Elements.Length; i++)
                {
                    if (i > 0)
                    {
                        text.Append(", ");
                    }

                    Expression(list.Elements[i]);
                }

                text.Append(']');
                if (list.ElementType is not null)
                {
                    text.Append("::");
                    Type(list.ElementType);
                    text.Append("[]");
                }

                break;
            case SqlStruct record:
                text.Append('{');
                for (int i = 0; i < record.Fields.Length; i++)
                {
                    if (i > 0)
                    {
                        text.Append(", ");
                    }

                    text.Append(target == SqlTarget.DbspNet ? Str(record.Fields[i].Key) : Name(record.Fields[i].Key)).Append(": ");
                    Expression(record.Fields[i].Value);
                }

                text.Append('}');
                break;
            case SqlField field:
                if (field.Record is SqlColumn or SqlField)
                {
                    Expression(field.Record);
                }
                else
                {
                    text.Append('(');
                    Expression(field.Record);
                    text.Append(')');
                }

                text.Append('.').Append(N(field.Name));
                break;
            case SqlCase conditional:
                text.Append("CASE");
                foreach (var branch in conditional.Branches)
                {
                    text.Append(" WHEN ");
                    Expression(branch.Key);
                    text.Append(" THEN ");
                    Expression(branch.Value);
                }

                text.Append(" ELSE ");
                Expression(conditional.Otherwise);
                text.Append(" END");
                break;
            case SqlCast cast:
                if (cast.Try)
                {
                    text.Append("TRY_CAST(");
                    Expression(cast.Operand);
                    text.Append(" AS ");
                    Type(cast.Type);
                    text.Append(')');
                }
                else
                {
                    text.Append('(');
                    Expression(cast.Operand);
                    text.Append("::");
                    Type(cast.Type);
                    text.Append(')');
                }

                break;
            case SqlScalarQuery scalar:
                Nested(scalar.Query);
                break;
            default:
                throw new ArgumentException($"Unexpected expression {expression.GetType().Name}.", nameof(expression));
        }
    }

    // {0}, {1}: an argument; {*}: all of them, joined by ", ".
    private void Template(SqlTemplate template)
    {
        string t = template.Template;
        for (int i = 0; i < t.Length; i++)
        {
            if (t[i] == '{' && t.IndexOf('}', i) is var end and > 0)
            {
                string hole = t[(i + 1)..end];
                if (hole == "*")
                {
                    for (int a = 0; a < template.Arguments.Length; a++)
                    {
                        if (a > 0)
                        {
                            text.Append(", ");
                        }

                        Expression(template.Arguments[a]);
                    }

                    i = end;
                    continue;
                }

                if (int.TryParse(hole, NumberStyles.None, CultureInfo.InvariantCulture, out int index))
                {
                    Expression(template.Arguments[index]);
                    i = end;
                    continue;
                }
            }

            text.Append(t[i]);
        }
    }

    private void Type(SqlType type)
    {
        switch (type)
        {
            case SqlAtomType atom:
                text.Append(target == SqlTarget.DbspNet && DbspNetTypes.TryGetValue(atom.Name, out string? dbsp) ? dbsp : atom.Name);
                break;
            case SqlListType list:
                Type(list.Element);
                text.Append("[]");
                break;
            case SqlStructType record:
                text.Append("STRUCT(");
                for (int i = 0; i < record.Fields.Length; i++)
                {
                    if (i > 0)
                    {
                        text.Append(", ");
                    }

                    text.Append(N(record.Fields[i].Key)).Append(' ');
                    Type(record.Fields[i].Value);
                }

                text.Append(')');
                break;
            default:
                throw new ArgumentException($"Unexpected type {type.GetType().Name}.", nameof(type));
        }
    }
}
