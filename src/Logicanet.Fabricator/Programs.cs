using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Text;
using Logicanet.Compiler;
using Logicanet.Compiler.Algebra;
using Logicanet.Compiler.Core;
using Logicanet.Compiler.Model;
using Logicanet.Compiler.Sql;
using Logicanet.Compiler.Types;
using Logicanet.Syntax;

namespace Logicanet.Fabricator;

/// <summary>A program as the adapter is given it: its text, where its imports are read from, and the user's flags.</summary>
/// <param name="Source">The program's text.</param>
/// <param name="ImportRoot">The directory imports are resolved against.</param>
/// <param name="Flags">The user's flag values (<c>--name=value</c>), sorted by name.</param>
internal sealed record ProgramSource(string Source, string ImportRoot, ImmutableSortedDictionary<string, string> Flags)
{
    /// <summary>The flags as one key: what a cache entry and a generated call carry.</summary>
    public string FlagsKey { get; } = string.Join('\n', Flags.Select(static f => f.Key + "=" + f.Value));

    public bool Equals(ProgramSource? other) =>
        other is not null && Source == other.Source && ImportRoot == other.ImportRoot && FlagsKey == other.FlagsKey;

    public override int GetHashCode() => HashCode.Combine(Source, ImportRoot, FlagsKey);
}

/// <summary>A compiled program: the model, the types and the algebra once, and each goal's plan per
/// materialisation, compiled on first use. Thread-safe: binds run concurrently on several connections and repeat
/// (report 05 §6.7).</summary>
internal sealed class CompiledProgram
{
    private readonly SqlCompiler temporary;
    private readonly SqlCompiler persistent;
    private readonly ConcurrentDictionary<(string Goal, Materialization Materialization), ExecutionPlan> plans = new();

    public CompiledProgram(ProgramSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        Source = source;
        ParsedFile parsed;
        try
        {
            var options = new ParseOptions { ImportRoots = [""], FileSystem = new PhysicalFileSystem(source.ImportRoot) };
            parsed = LogicaParser.ParseFile(source.Source, options);
        }
        catch (LogicaParseException e)
        {
            // The message without the reference's terminal highlighting, then where.
            string message = e.RawMessage.Replace(">>", string.Empty, StringComparison.Ordinal).Replace("<<", string.Empty, StringComparison.Ordinal);
            string where = e.Location.ToString();
            throw new LogicaException(where.Length == 0 ? message : $"{message}\n  in: {(where.Length > 400 ? where[..400] + "…" : where)}", e);
        }

        try
        {
            ProgramModel model = ProgramModel.Build(CoreLowering.Lower(parsed.Rules), source.Flags);
            if (model.Annotations.Engine != "duckdb")
            {
                throw new LogicaException($"The program is written for @Engine(\"{model.Annotations.Engine}\"); Logicanet runs DuckDB programs.");
            }

            ProgramTypes types = ProgramTypes.Infer(model);
            var algebra = new ProgramAlgebra(model, types);
            temporary = new SqlCompiler(model, types, algebra, Materialization.Temporary);
            persistent = new SqlCompiler(model, types, algebra, Materialization.Persistent);
        }
        catch (LogicaCompileException e)
        {
            throw LogicaException.Of(e);
        }
    }

    public ProgramSource Source { get; }

    /// <summary>The plan of <paramref name="goal"/>; its compile error as a <see cref="LogicaException"/>.</summary>
    public ExecutionPlan Plan(string goal, Materialization materialization)
    {
        ExecutionPlan plan = plans.GetOrAdd((goal, materialization), key =>
            (key.Materialization == Materialization.Temporary ? temporary : persistent).Compile(key.Goal));
        return plan.Error is { } error ? throw LogicaException.Of(error) : plan;
    }
}

/// <summary>The programs compiled so far, by text, import root and flags. Bounded: a long session that compiles many
/// programs drops the cache and starts again rather than growing without end.</summary>
internal static class Programs
{
    private const int Capacity = 64;
    private static readonly ConcurrentDictionary<ProgramSource, Lazy<CompiledProgram>> Cache = new();

    public static CompiledProgram Get(ProgramSource source)
    {
        if (Cache.Count >= Capacity)
        {
            Cache.Clear();
        }

        Lazy<CompiledProgram> entry = Cache.GetOrAdd(source, static s => new Lazy<CompiledProgram>(() => new CompiledProgram(s)));
        try
        {
            return entry.Value;
        }
        catch (LogicaException)
        {
            // A program that does not compile is not kept: the next call, perhaps with another import root's files
            // changed, compiles it again.
            Cache.TryRemove(new KeyValuePair<ProgramSource, Lazy<CompiledProgram>>(source, entry));
            throw;
        }
    }
}

/// <summary>A Logica error as DuckDB shows it: the message, then where in the program.</summary>
public sealed class LogicaException : Exception
{
    public LogicaException()
    {
    }

    public LogicaException(string message)
        : base(message)
    {
    }

    public LogicaException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    internal static LogicaException Of(LogicaCompileException error)
    {
        var text = new StringBuilder(error.Message);
        string where = error.Location.ToString();
        if (where.Length > 0)
        {
            text.Append("\n  in: ").Append(where.Length > 400 ? where[..400] + "…" : where);
        }

        return new LogicaException(text.ToString(), error);
    }
}
