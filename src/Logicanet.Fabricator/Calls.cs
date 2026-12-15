using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Apache.Arrow;
using Apache.Arrow.Types;
using Fabricator.Bridge;
using Logicanet.Syntax;

namespace Logicanet.Fabricator;

/// <summary>How a plan that is more than one SELECT runs when it is read (decisions of 2026-12-14).</summary>
internal enum RunAt
{
    /// <summary>The default: as one statement where the plan fits one, else at execution.</summary>
    Default,

    /// <summary>At execution: the generated SQL calls <c>logica_execute</c>, which runs the plan and streams its rows.
    /// Nothing runs for an <c>EXPLAIN</c>.</summary>
    Execute,

    /// <summary>At bind: the plan runs on a host connection of its own while the call is bound, and its result is
    /// handed back with <c>publish()</c>. Runs for every bind, <c>EXPLAIN</c> included.</summary>
    Bind,

    /// <summary>As one SELECT (F2): each loop a recursive CTE, the stored relations materialised CTEs; its column types
    /// asked of the host at bind. DuckDB runs and optimises it in the calling statement.</summary>
    Statement,
}

/// <summary>One call of a Logica function: the program, the goal, and how to run it.</summary>
internal sealed record LogicaCall(ProgramSource Program, string Predicate, RunAt RunAt);

/// <summary>The parameters of the functions and how their arguments are read.</summary>
internal static class Calls
{
    public const string FlagsParameter = "flags";
    public const string ImportRootParameter = "import_root";
    public const string RunParameter = "run";
    public const string ParserParameter = "parser";

    /// <summary>The parameters of <c>logica</c> (<paramref name="file"/> false) and <c>logica_file</c>: the program or
    /// its path, the predicate, then the named flags, import root, parser and run.</summary>
    public static Schema Parameters(bool file, bool run) =>
        new(
            [
                Params.Positional(file ? "path" : "program", StringType.Default, nullable: false),
                Params.Positional("predicate", StringType.Default, nullable: false),
                Params.Named(FlagsParameter, NullType.Default),
                Params.Named(ImportRootParameter, StringType.Default),
                Params.Named(ParserParameter, StringType.Default),
                .. run ? (Field[])[Params.Named(RunParameter, StringType.Default)] : [],
            ],
            null);

    /// <summary>Reads a call of <c>logica</c> or <c>logica_file</c>; a file is read here, its directory the import
    /// root unless one is given.</summary>
    public static LogicaCall Read(RecordBatch args, bool file, string function)
    {
        ArgumentNullException.ThrowIfNull(args);
        string first = Text(args.Column(0)) ?? throw new LogicaException($"{function}: the {(file ? "path" : "program")} is NULL.");
        string predicate = Text(args.Column(1)) ?? throw new LogicaException($"{function}: the predicate is NULL.");
        string? importRoot = Named(args, ImportRootParameter) is { } root ? Text(root) : null;
        string source = first;
        if (file)
        {
            string path = Path.GetFullPath(first);
            if (!File.Exists(path))
            {
                throw new LogicaException($"{function}: no file {path}.");
            }

            source = Syntax.PhysicalFileSystem.ReadLikePython(path);
            importRoot ??= Path.GetDirectoryName(path);
        }

        ImmutableSortedDictionary<string, string> flags = Named(args, FlagsParameter) is { } f ? Flags(f, function) : ImmutableSortedDictionary<string, string>.Empty;
        RunAt runAt = (Named(args, RunParameter) is { } r ? Text(r) : null) switch
        {
            null => RunAt.Default,
            "execute" => RunAt.Execute,
            "bind" => RunAt.Bind,
            "statement" => RunAt.Statement,
            var other => throw new LogicaException($"{function}: run := '{other}' is not one of 'execute', 'bind', 'statement'."),
        };
        ParserKind parser = Parser(Named(args, ParserParameter) is { } p ? Text(p) : null, function);
        return new LogicaCall(new ProgramSource(source, Path.GetFullPath(importRoot ?? Environment.CurrentDirectory), flags, parser), predicate, runAt);
    }

    /// <summary><c>parser := 'faithful'</c> (the default) or <c>'grammar'</c> (U3, <c>docs/grammar.md</c>).</summary>
    public static ParserKind Parser(string? text, string function) =>
        text switch
        {
            null or "faithful" => ParserKind.Faithful,
            "grammar" => ParserKind.Grammar,
            var other => throw new LogicaException($"{function}: parser := '{other}' is not one of 'faithful', 'grammar'."),
        };

    /// <summary>The text of a parser for <c>parser :=</c>.</summary>
    public static string ParserText(ParserKind parser) => parser == ParserKind.Grammar ? "grammar" : "faithful";

    /// <summary>The flags of a generated call to <c>logica_execute</c>, as JSON text.</summary>
    public static string FlagsJson(ImmutableSortedDictionary<string, string> flags)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            foreach (var (name, value) in flags)
            {
                writer.WriteString(name, value);
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>Flags from the JSON text of <see cref="FlagsJson"/>.</summary>
    public static ImmutableSortedDictionary<string, string> FlagsOfJson(string? json)
    {
        if (string.IsNullOrEmpty(json))
        {
            return ImmutableSortedDictionary<string, string>.Empty;
        }

        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.EnumerateObject().ToImmutableSortedDictionary(static p => p.Name, static p => p.Value.GetString() ?? string.Empty, StringComparer.Ordinal);
    }

    /// <summary>The value of row 0 of a text column; null for NULL.</summary>
    public static string? Text(IArrowArray array) => Cell(array, 0);

    /// <summary>The value of a row of a text column; null for NULL.</summary>
    public static string? Cell(IArrowArray array, int row) =>
        array switch
        {
            _ when array.IsNull(row) => null,
            StringArray s => s.GetString(row),
            LargeStringArray s => s.GetString(row),
            StringViewArray s => s.GetString(row),
            _ => throw new LogicaException($"Expected text, got {array.Data.DataType.Name}."),
        };

    private static IArrowArray? Named(RecordBatch args, string name)
    {
        int index = args.Schema.GetFieldIndex(name);
        return index < 0 || args.Column(index).IsNull(0) ? null : args.Column(index);
    }

    // flags := {name: 'value', …} (a STRUCT) or MAP {'name': 'value'}; values are read as text.
    private static ImmutableSortedDictionary<string, string> Flags(IArrowArray array, string function)
    {
        var flags = ImmutableSortedDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
        switch (array)
        {
            case StructArray record:
            {
                var type = (StructType)record.Data.DataType;
                for (int i = 0; i < type.Fields.Count; i++)
                {
                    flags[type.Fields[i].Name] = Scalar(record.Fields[i], 0) ?? string.Empty;
                }

                break;
            }

            case MapArray map:
            {
                int start = map.ValueOffsets[0];
                int end = map.ValueOffsets[1];
                for (int i = start; i < end; i++)
                {
                    flags[Scalar(map.Keys, i) ?? string.Empty] = Scalar(map.Values, i) ?? string.Empty;
                }

                break;
            }

            default:
                throw new LogicaException($"{function}: flags must be a STRUCT ({{n: '5'}}) or a MAP, not {array.Data.DataType.Name}.");
        }

        return flags.ToImmutable();
    }

    private static string? Scalar(IArrowArray array, int index) =>
        array.IsNull(index) ? null : array switch
        {
            StringArray s => s.GetString(index),
            LargeStringArray s => s.GetString(index),
            StringViewArray s => s.GetString(index),
            BooleanArray b => b.GetValue(index) == true ? "true" : "false",
            Int8Array v => v.GetValue(index)?.ToString(CultureInfo.InvariantCulture),
            Int16Array v => v.GetValue(index)?.ToString(CultureInfo.InvariantCulture),
            Int32Array v => v.GetValue(index)?.ToString(CultureInfo.InvariantCulture),
            Int64Array v => v.GetValue(index)?.ToString(CultureInfo.InvariantCulture),
            DoubleArray v => v.GetValue(index)?.ToString("R", CultureInfo.InvariantCulture),
            _ => throw new LogicaException($"A flag's value must be text, a number or a boolean, not {array.Data.DataType.Name}."),
        };
}
