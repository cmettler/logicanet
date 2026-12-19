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
// Ported to C# for Logicanet from compiler/expr_translate.py and compiler/dialects.py (DuckDB); changed from the
// original.

using System.Collections.Frozen;

namespace Logicanet.Compiler.Sql;

/// <summary>
/// The templates: <c>{0}</c>, <c>{1}</c> are arguments, <c>{*}</c> all of them joined. The reference's BigQuery table
/// with DuckDB's overrides, then the fixes of report 11 §7 (decisions of 2026-12-14) and the short list of BigQuery
/// names mapped to DuckDB (D7).
/// </summary>
internal static partial class Functions
{
    /// <summary>The reference's own table (<c>QL.BUILT_IN_FUNCTIONS</c>): its names take one argument, or two for
    /// <see cref="TwoArguments"/> (<c>BuiltInFunctionArityRange</c>).</summary>
    internal static FrozenDictionary<string, string> BuiltIn { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        // Casting (the DuckDB dialect overrides ToFloat64 and ToString).
        ["ToFloat64"] = "CAST({*} AS DOUBLE)",
        ["ToInt64"] = "CAST({*} AS INT64)",
        ["ToUInt64"] = "CAST({*} AS UINT64)",
        ["ToString"] = "CAST({*} AS TEXT)",

        // Aggregation.
        ["1"] = "MIN({*})",
        ["Aggr"] = "{*}",
        ["Agg+"] = "SUM({*})",
        ["Agg++"] = "list_reduce(list({*}), lambda a, b: a || b)", // S9: 2.0.1 has no arrow lambda.
        ["Container"] = "{*}",
        ["Count"] = "COUNT(DISTINCT {0})",
        ["ExactCount"] = "COUNT(DISTINCT {*})",
        ["List"] = "ARRAY_AGG({*})",
        ["Median"] = "quantile_disc({*}, 0.5)", // S2: a value of the data, as BigQuery's APPROX_QUANTILES (decision D6).
        ["SomeValue"] = "any_value({*})", // S5

        // Other functions.
        ["!"] = "NOT {*}",
        ["-"] = "- {*}",
        ["Concat"] = "ARRAY_CONCAT({0}, {1})",
        ["Constraint"] = "{*}",
        ["DateAddDay"] = "(CAST({0} AS DATE) + CAST({1} AS INTEGER))", // S3: a DATE (decision D6).
        ["DateDiffDay"] = "date_diff('day', CAST({1} AS DATE), CAST({0} AS DATE))", // S4
        ["Element"] = "array_extract({0},  CAST({1}+1 AS BIGINT))",
        ["IsNull"] = "({*} IS NULL)",
        ["Join"] = "ARRAY_TO_STRING({0}, {1})",
        ["Like"] = "({0} LIKE {1})",
        ["Range"] = "Range(CAST({0} AS BIGINT))", // S15: a number of a list literal is a DOUBLE.
        ["RangeOf"] = "range(len({0}))", // S6
        ["Set"] = "ARRAY_AGG(DISTINCT {0} ORDER BY {0})",
        ["Size"] = "LEN({0})",
        ["Sort"] = "list_sort({0})", // S1
        // S8: a TIMESTAMP, its argument cast as DateAddDay's, so that it binds where the argument's type is not
        // known (a loop's untyped state column is NULL, S21; a string literal).
        ["TimestampAddDays"] = "(CAST({0} AS TIMESTAMP) + to_days(CAST({1} AS INTEGER)))",
        ["Unique"] = "list_sort(list_distinct({0}))", // S7
        ["ValueOfUnnested"] = "{*}", // its argument is the unnesting's element already
        ["MagicalEntangle"] = "(CASE WHEN {1} = 0 THEN {0} ELSE NULL END)",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>The reference's built-ins of two arguments.</summary>
    internal static FrozenSet<string> TwoArguments { get; } = new[]
    {
        "RegexpExtract", "Like", "ParseTimestamp", "FormatTimestamp", "TimestampAddDays", "Split", "Element", "Concat",
        "DateAddDay", "DateDiffDay", "Join", "MagicalEntangle",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>The DuckDB dialect's functions that are not in the reference's own table; their arity is the bulk
    /// table's.</summary>
    internal static FrozenDictionary<string, string> Dialect { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["StringAgg"] = "GROUP_CONCAT({*})",
        ["Format"] = "Printf({*})",
        ["Least"] = "LEAST({*})",
        ["Greatest"] = "GREATEST({*})",
        ["CurrentTimestamp"] = "GET_CURRENT_TIMESTAMP()",
        ["TimeAdd"] = "{0} + to_microseconds(cast(1000000 * {1} as int64))",
        ["Rand"] = "RANDOM({*})",
        ["Log"] = "LN({*})",

        // D7: BigQuery's names that DuckDB has under another name or argument order.
        ["LogicalOr"] = "bool_or({*})",
        ["LogicalAnd"] = "bool_and({*})",
        ["RegexpContains"] = "regexp_matches({0}, {1})",
        ["Div"] = "(({0}) // ({1}))",
        ["ToJsonString"] = "CAST(to_json({0}) AS VARCHAR)",
        ["JsonExtractScalar"] = "json_extract_string({0}, {1})",
        ["ParseTimestamp"] = "strptime({1}, {0})",
        ["FormatTimestamp"] = "strftime({1}, {0})",
        ["DateTrunc"] = "date_trunc({1}, {0})",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>The infix operators (<c>BUILT_IN_INFIX_OPERATORS</c> with DuckDB's): <c>{0}</c> is the left operand,
    /// <c>{1}</c> the right; the reference wraps every one in parentheses.</summary>
    internal static FrozenDictionary<string, string> Infix { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["=="] = "({0} = {1})",
        ["<="] = "({0} <= {1})",
        ["<"] = "({0} < {1})",
        [">="] = "({0} >= {1})",
        [">"] = "({0} > {1})",
        ["/"] = "(({0}) / ({1}))",
        ["+"] = "(({0}) + ({1}))",
        ["-"] = "(({0}) - ({1}))",
        ["*"] = "(({0}) * ({1}))",
        ["^"] = "(POW({0}, {1}))",
        ["!="] = "({0} != {1})",
        ["++"] = "(({0}) || ({1}))",
        ["in"] = "(list_contains({1}, {0}))",
        ["is"] = "({0} IS {1})",
        ["is not"] = "({0} IS NOT {1})",
        ["||"] = "({0} OR {1})",
        ["&&"] = "({0} AND {1})",
        ["%"] = "(({0}) % ({1}))",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>The analytic functions and their aggregate: <c>Agg(x) OVER (PARTITION BY {1} ORDER BY {2} ROWS
    /// BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW)</c>, for a window <c>{3} PRECEDING</c>. The reference prints
    /// <c>PARTITION BY</c> and <c>ORDER BY</c> also for an empty list, a syntax error; Logicanet leaves them out.</summary>
    internal static FrozenDictionary<string, string> Analytic { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["CumulativeSum"] = "SUM",
        ["CumulativeMax"] = "MAX",
        ["CumulativeMin"] = "MIN",
        ["WindowSum"] = "SUM",
        ["WindowMax"] = "MAX",
        ["WindowMin"] = "MIN",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>DbspNet's spelling of DuckDB's meaning where DbspNet reads a template otherwise (step 5 of report 13):
    /// DuckDB's <c>/</c> is a DOUBLE also of integers, where DbspNet's divides integers as integers; DbspNet has no
    /// <c>INT64</c> and spells <c>pow</c> <c>POWER</c>; DuckDB reads <c>true = NOT x</c>, where DbspNet's parser, as
    /// PostgreSQL's, binds NOT below <c>=</c> and wants it in parentheses.</summary>
    internal static FrozenDictionary<string, string> DbspNet { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["!"] = "(NOT {*})",
        ["ToInt64"] = "CAST({*} AS BIGINT)",
        ["/"] = "((CAST({0} AS DOUBLE)) / ({1}))",
        ["^"] = "(POWER({0}, {1}))",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>The functions a DbspNet program cannot have, and why: a program gives the same rows for the same
    /// input (decision of 2026-12-17).</summary>
    internal static FrozenDictionary<string, string> DbspNetRefused { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Rand"] = "Rand is volatile; a DbspNet program gives the same rows for the same input and has no random numbers.",
        ["CurrentTimestamp"] = "CurrentTimestamp is volatile; a DbspNet program gives the same rows for the same input and has no clock.",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>Why a DbspNet program cannot have <c>SqlExpr(template, …)</c>, or null: a template that calls DuckDB's
    /// hash, its file reader or a sequence, as the DuckDB library's Fingerprint, ReadFile and UniqueNumber do.</summary>
    internal static string? DbspNetRefusedSqlExpr(string template) =>
        CallsFunction(template, "hash")
            ? "Fingerprint and the functions built on it (NaturalHash, UniformHash, NormalHash) are DuckDB's hash function, whose values DbspNet does not compute."
        : CallsFunction(template, "read_text")
            ? "ReadFile reads a file with DuckDB's read_text; a DbspNet program reads only its tables."
        : CallsFunction(template, "nextval")
            ? "UniqueNumber draws from a DuckDB sequence: it is volatile, and a DbspNet program gives the same rows for the same input."
        : null;

    private static bool CallsFunction(string template, string function) =>
        System.Text.RegularExpressions.Regex.IsMatch(template, @"(?<![\w.])" + function + @"\s*\(", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>DuckDB's functions (called by name, U2) a DbspNet program cannot have, and why: the volatile ones, the
    /// clock (DbspNet's own <c>NOW()</c> is a logical clock, another value) and <c>hash</c>, whose values are
    /// DuckDB's.</summary>
    internal static string? DbspNetRefusedDuckDbFunction(string name) => name.ToLowerInvariant() switch
    {
        "random" or "setseed" or "uuid" or "uuidv4" or "uuidv7" or "gen_random_uuid" or "nextval" or "currval" or "setval"
            or "current_query" or "current_query_id" or "current_transaction_id" or "current_connection_id" or "txid_current"
            or "sleep_ms" =>
            $"DuckDB's {name} is volatile; a DbspNet program gives the same rows for the same input.",
        "now" or "current_timestamp" or "get_current_timestamp" or "transaction_timestamp" or "current_date" or "today"
            or "current_time" or "get_current_time" or "current_localtime" or "current_localtimestamp" or "localtime"
            or "localtimestamp" =>
            $"DuckDB's {name} reads the clock; a DbspNet program gives the same rows for the same input.",
        "hash" => "DuckDB's hash gives DuckDB's values, which DbspNet does not compute.",
        _ => null,
    };

    /// <summary>The template of an infix operator for <paramref name="target"/>.</summary>
    internal static string? InfixFor(string name, SqlTarget target) =>
        target == SqlTarget.DbspNet && DbspNet.TryGetValue(name, out string? dbsp) && Infix.ContainsKey(name) ? dbsp
        : Infix.TryGetValue(name, out string? infix) ? infix
        : null;

    /// <summary>The template of a function and its arity for <paramref name="target"/>, or null for a name that is no
    /// function of DuckDB.</summary>
    internal static (string Template, int Min, int Max)? Function(string name, SqlTarget target) =>
        Function(name) is { } function && target == SqlTarget.DbspNet && !Infix.ContainsKey(name) && DbspNet.TryGetValue(name, out string? dbsp)
            ? (dbsp, function.Min, function.Max)
            : Function(name);

    /// <summary>The template of a function and its arity, or null for a name that is no function of DuckDB.</summary>
    internal static (string Template, int Min, int Max)? Function(string name)
    {
        if (BuiltIn.TryGetValue(name, out string? template))
        {
            int arity = TwoArguments.Contains(name) ? 2 : 1;
            return (template, arity, arity);
        }

        if (BulkFunctions.TryGetValue(name, out Bulk bulk))
        {
            if (Dialect.TryGetValue(name, out string? dialect))
            {
                return (dialect, bulk.Min, bulk.Max);
            }

            return bulk.InDuckDb ? (bulk.Sql + "({*})", bulk.Min, bulk.Max) : null;
        }

        return null;
    }

    /// <summary>True for a name of the reference's catalogue that DuckDB lacks (a compile error: decision D7).</summary>
    internal static bool IsUnsupported(string name) =>
        BulkFunctions.TryGetValue(name, out Bulk bulk) && !bulk.InDuckDb && !Dialect.ContainsKey(name);
}
