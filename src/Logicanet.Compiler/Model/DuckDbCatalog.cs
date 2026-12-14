using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Text;

namespace Logicanet.Compiler.Model;

/// <summary>What a DuckDB function is, as <c>duckdb_functions()</c> says (windows and pragmas are left out: Logica
/// has no syntax for them).</summary>
public enum DuckDbFunctionKind
{
    /// <summary>A scalar function: positional arguments only.</summary>
    Scalar,

    /// <summary>An aggregate function: positional arguments only.</summary>
    Aggregate,

    /// <summary>A scalar macro: a parameter may be passed by name (<c>b := 3</c>).</summary>
    Macro,

    /// <summary>A table function: positional arguments, and named parameters (<c>header := true</c>).</summary>
    Table,

    /// <summary>A table macro: called like a table function.</summary>
    TableMacro,
}

/// <summary>A function DuckDB has: its name as DuckDB knows it, its kind, the names of its parameters over all its
/// overloads in first-seen order, and its return type where every overload agrees (else null).</summary>
public sealed record DuckDbFunction(string Name, DuckDbFunctionKind Kind, ImmutableArray<string> Parameters, string? ReturnType)
{
    /// <summary>True for a scalar function, an aggregate or a macro: called in an expression.</summary>
    public bool IsScalar => Kind is DuckDbFunctionKind.Scalar or DuckDbFunctionKind.Aggregate or DuckDbFunctionKind.Macro;

    /// <summary>True when a parameter may be passed by name: a macro, a table function, a table macro.</summary>
    public bool TakesNamedArguments => Kind is DuckDbFunctionKind.Macro or DuckDbFunctionKind.Table or DuckDbFunctionKind.TableMacro;
}

/// <summary>
/// The functions DuckDB has that a Logica program may call (U2, decision of 2026-12-14): the calling database's, which
/// a host asks <c>duckdb_functions()</c> for at bind, or <see cref="BuiltIn"/>, DuckDB 2.0.1's own, for a compile
/// without a host. A program names one by its exact name (<c>levenshtein</c>, a lowercase name) or in Logica's
/// CamelCase (<c>JaroWinklerSimilarity</c> is <c>jaro_winkler_similarity</c>); a predicate of the program and Logica's
/// own functions come first (<see cref="ProgramModel.IsFunction"/>).
/// </summary>
public sealed class DuckDbCatalog
{
    private readonly FrozenDictionary<string, DuckDbFunction> scalars;
    private readonly FrozenDictionary<string, DuckDbFunction> tables;

    // For a recording catalog: every question asked of it and its answer, by kind and DuckDB name.
    private readonly ConcurrentDictionary<(bool Table, string Name), DuckDbFunction?>? asked;

    private DuckDbCatalog(DuckDbCatalog of)
    {
        scalars = of.scalars;
        tables = of.tables;
        asked = new ConcurrentDictionary<(bool, string), DuckDbFunction?>();
    }

    private DuckDbCatalog(IEnumerable<DuckDbFunction> functions)
    {
        var scalar = new Dictionary<string, DuckDbFunction>(StringComparer.Ordinal);
        var table = new Dictionary<string, DuckDbFunction>(StringComparer.Ordinal);
        foreach (DuckDbFunction function in functions)
        {
            Dictionary<string, DuckDbFunction> into = function.IsScalar ? scalar : table;

            // A name of two scalar kinds: the first in the sorted order of FromRows (aggregate, macro, scalar), so that a
            // database's macro that replaces a built-in function (CREATE MACRO levenshtein(...), which DuckDB allows
            // and prefers) is the macro.
            into.TryAdd(function.Name, function);
        }

        scalars = scalar.ToFrozenDictionary(StringComparer.Ordinal);
        tables = table.ToFrozenDictionary(StringComparer.Ordinal);
    }

    /// <summary>DuckDB 2.0.1's functions (the list shipped with the compiler, <c>DuckDbFunctions.tsv</c>, made from
    /// DuckDB.NET's <c>duckdb_functions()</c>; a test keeps it current).</summary>
    public static DuckDbCatalog BuiltIn { get; } = Parse(ReadResource());

    /// <summary>No functions: what DuckDB has is not known.</summary>
    public static DuckDbCatalog Empty { get; } = new DuckDbCatalog([]);

    /// <summary>True when this catalog keeps the questions asked of it (<see cref="Recording"/>).</summary>
    public bool IsRecording => asked is not null;

    /// <summary>
    /// True when what a recording catalog was asked depends on more than DuckDB's own functions (<see cref="BuiltIn"/>):
    /// a name it did not have (a macro may be created under it), or had otherwise than DuckDB 2.0.1 has it (a macro, an
    /// extension's function). A host that compiled a program for its database's functions need not ask them again
    /// while this is false.
    /// </summary>
    public bool DependsOnHost => asked is not null && asked.Any(static q => q.Value is not { } answer || !Same(answer, BuiltIn.Answer(q.Key)));

    /// <summary>The questions a recording catalog was asked: table or not, DuckDB's name, and whether it had one.</summary>
    internal IEnumerable<(bool Table, string Name, bool Found)> Questions =>
        asked is null ? [] : asked.Select(static q => (q.Key.Table, q.Key.Name, q.Value is not null));

    /// <summary>A catalog with the functions of <paramref name="catalog"/> that keeps every question asked of it, for a
    /// host's cache of compiled programs (<see cref="DependsOnHost"/>, <see cref="Agrees"/>).</summary>
    public static DuckDbCatalog Recording(DuckDbCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        return new DuckDbCatalog(catalog);
    }

    /// <summary>True when <paramref name="current"/> answers every question this recording catalog was asked as it did:
    /// a program compiled with it means the same in a database with <paramref name="current"/>'s functions.</summary>
    public bool Agrees(DuckDbCatalog current)
    {
        ArgumentNullException.ThrowIfNull(current);
        return asked is null || asked.All(q => Same(q.Value, current.Answer(q.Key)));
    }

    /// <summary>The scalar functions, aggregates and macros, by DuckDB's name.</summary>
    public IReadOnlyDictionary<string, DuckDbFunction> Scalars => scalars;

    /// <summary>The table functions and table macros, by DuckDB's name.</summary>
    public IReadOnlyDictionary<string, DuckDbFunction> Tables => tables;

    /// <summary>A catalog from the rows of <c>duckdb_functions()</c>: name, type, parameters, return type. Rows of a
    /// window function, a pragma or a name Logica cannot write are left out; the overloads of a name are merged, in an
    /// order that does not depend on the rows' (DuckDB lists overloads in no fixed order).</summary>
    public static DuckDbCatalog FromRows(IEnumerable<(string Name, string Type, IReadOnlyList<string> Parameters, string? ReturnType)> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var merged = new Dictionary<(string, DuckDbFunctionKind), (List<string> Parameters, string? Return, bool Agree)>();
        var order = new List<(string, DuckDbFunctionKind)>();
        var sorted = rows
            .OrderBy(static r => r.Name, StringComparer.Ordinal)
            .ThenBy(static r => r.Type, StringComparer.Ordinal)
            .ThenBy(static r => string.Join(',', r.Parameters), StringComparer.Ordinal)
            .ThenBy(static r => r.ReturnType, StringComparer.Ordinal);
        foreach (var (name, type, parameters, returnType) in sorted)
        {
            if (KindOf(type) is not { } kind || !IsWritable(name))
            {
                continue;
            }

            var key = (name.ToLowerInvariant(), kind);
            if (!merged.TryGetValue(key, out var entry))
            {
                entry = ([], returnType, true);
                order.Add(key);
            }
            else if (!string.Equals(entry.Return, returnType, StringComparison.Ordinal))
            {
                entry.Agree = false;
            }

            foreach (string parameter in parameters)
            {
                if (!entry.Parameters.Contains(parameter, StringComparer.Ordinal))
                {
                    entry.Parameters.Add(parameter);
                }
            }

            merged[key] = entry;
        }

        return new DuckDbCatalog(order.Select(key =>
        {
            var (parameters, returnType, agree) = merged[key];
            return new DuckDbFunction(key.Item1, key.Item2, [.. parameters], agree ? returnType : null);
        }));
    }

    /// <summary>The scalar function, aggregate or macro a call of <paramref name="name"/> names, or null.</summary>
    public DuckDbFunction? Function(string name) => Lookup(false, name);

    /// <summary>The table function or table macro an atom of <paramref name="name"/> names, or null.</summary>
    public DuckDbFunction? Table(string name) => Lookup(true, name);

    private DuckDbFunction? Lookup(bool table, string name)
    {
        if (SqlName(name) is not { } sql)
        {
            return null;
        }

        DuckDbFunction? answer = Answer((table, sql));
        asked?.TryAdd((table, sql), answer);
        return answer;
    }

    private DuckDbFunction? Answer((bool Table, string Name) question) =>
        (question.Table ? tables : scalars).GetValueOrDefault(question.Name);

    private static bool Same(DuckDbFunction? a, DuckDbFunction? b) =>
        a is null || b is null
            ? a is null && b is null
            : a.Name == b.Name && a.Kind == b.Kind && a.ReturnType == b.ReturnType && a.Parameters.SequenceEqual(b.Parameters);

    /// <summary>
    /// The DuckDB name a Logica name stands for: a name that starts in lowercase is DuckDB's name itself (DuckDB's
    /// names are case-insensitive); a capitalized one is CamelCase, a word per capital, digits with the word before
    /// (<c>JaroWinklerSimilarity</c> is <c>jaro_winkler_similarity</c>, <c>Log10</c> is <c>log10</c>,
    /// <c>ToBase64</c> is <c>to_base64</c>); null for a name that is neither.
    /// </summary>
    public static string? SqlName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name.Length == 0 || !IsWritable(name.ToLowerInvariant()))
        {
            return null;
        }

        if (!char.IsAsciiLetterUpper(name[0]))
        {
            return name.ToLowerInvariant();
        }

        var snake = new StringBuilder(name.Length + 8);
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            if (c == '_')
            {
                // CamelCase has no underscores: Jaro_Winkler is not a CamelCase name.
                return null;
            }

            if (char.IsAsciiLetterUpper(c) && i > 0
                && (char.IsAsciiLetterLower(name[i - 1]) || char.IsAsciiDigit(name[i - 1])
                    || (i + 1 < name.Length && char.IsAsciiLetterLower(name[i + 1]))))
            {
                snake.Append('_');
            }

            snake.Append(char.ToLowerInvariant(c));
        }

        return snake.ToString();
    }

    /// <summary>The Logica type DuckDB's return type is, where it is one Logica has: a number, a string, a
    /// boolean; null otherwise.</summary>
    public static string? LogicaType(string? duckDbType) =>
        duckDbType switch
        {
            null => null,
            "TINYINT" or "SMALLINT" or "INTEGER" or "BIGINT" or "HUGEINT" or "UTINYINT" or "USMALLINT" or "UINTEGER"
                or "UBIGINT" or "UHUGEINT" or "FLOAT" or "DOUBLE" => "Num",
            _ when duckDbType.StartsWith("DECIMAL", StringComparison.Ordinal) => "Num",
            "VARCHAR" => "Str",
            "BOOLEAN" => "Bool",
            _ => null,
        };

    /// <summary>The catalog as the shipped list's text: a line per function, its name, kind, parameters and return
    /// type separated by tabs, sorted.</summary>
    public string ToText()
    {
        var text = new StringBuilder();
        foreach (DuckDbFunction f in scalars.Values.Concat(tables.Values)
            .OrderBy(static f => f.Name, StringComparer.Ordinal).ThenBy(static f => f.Kind))
        {
            text.Append(f.Name).Append('\t').Append(KindName(f.Kind)).Append('\t')
                .Append(string.Join(',', f.Parameters)).Append('\t').Append(f.ReturnType).Append('\n');
        }

        return text.ToString();
    }

    /// <summary>A catalog from the shipped list's text (<see cref="ToText"/>).</summary>
    public static DuckDbCatalog Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var functions = new List<DuckDbFunction>();
        foreach (string line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] parts = line.TrimEnd('\r').Split('\t');
            functions.Add(new DuckDbFunction(
                parts[0],
                KindOf(parts[1]) ?? throw new FormatException($"Unknown kind {parts[1]} of {parts[0]}."),
                parts[2].Length == 0 ? [] : [.. parts[2].Split(',')],
                parts.Length > 3 && parts[3].Length > 0 ? parts[3] : null));
        }

        return new DuckDbCatalog(functions);
    }

    private static DuckDbFunctionKind? KindOf(string type) =>
        type switch
        {
            "scalar" => DuckDbFunctionKind.Scalar,
            "aggregate" => DuckDbFunctionKind.Aggregate,
            "macro" => DuckDbFunctionKind.Macro,
            "table" => DuckDbFunctionKind.Table,
            "table_macro" => DuckDbFunctionKind.TableMacro,
            _ => null,
        };

    private static string KindName(DuckDbFunctionKind kind) =>
        kind switch
        {
            DuckDbFunctionKind.Scalar => "scalar",
            DuckDbFunctionKind.Aggregate => "aggregate",
            DuckDbFunctionKind.Macro => "macro",
            DuckDbFunctionKind.Table => "table",
            _ => "table_macro",
        };

    // A name a Logica program can write as a call: letters, digits and underscores, not a leading digit; DuckDB's
    // internal functions (__internal_…) are left out.
    private static bool IsWritable(string name) =>
        name.Length > 0 && !name.StartsWith("__", StringComparison.Ordinal) && !char.IsAsciiDigit(name[0])
        && name.All(static c => char.IsAsciiLetterOrDigit(c) || c == '_');

    private static string ReadResource()
    {
        using Stream? stream = typeof(DuckDbCatalog).Assembly.GetManifestResourceStream("Logicanet.Compiler.Model.DuckDbFunctions.tsv");
        if (stream is null)
        {
            return string.Empty;
        }

        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
