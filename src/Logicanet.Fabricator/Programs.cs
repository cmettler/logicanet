using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Text;
using Logicanet.Compiler;
using Logicanet.Compiler.Algebra;
using Logicanet.Compiler.Core;
using Logicanet.Compiler.Model;
using Logicanet.Compiler.Queries;
using Logicanet.Compiler.Sql;
using Logicanet.Compiler.Types;
using Logicanet.Syntax;

namespace Logicanet.Fabricator;

/// <summary>A program as the adapter is given it: its text, where its imports are read from, and the user's flags.</summary>
/// <param name="Source">The program's text.</param>
/// <param name="ImportRoot">The directory imports are resolved against.</param>
/// <param name="Flags">The user's flag values (<c>--name=value</c>), sorted by name.</param>
/// <param name="Parser">The parser that reads it: the faithful one (the default) or the grammar parser (U3).</param>
internal sealed record ProgramSource(string Source, string ImportRoot, ImmutableSortedDictionary<string, string> Flags, ParserKind Parser = ParserKind.Faithful)
{
    /// <summary>The flags as one key: what a cache entry and a generated call carry.</summary>
    public string FlagsKey { get; } = string.Join('\n', Flags.Select(static f => f.Key + "=" + f.Value));

    public bool Equals(ProgramSource? other) =>
        other is not null && Source == other.Source && ImportRoot == other.ImportRoot && FlagsKey == other.FlagsKey
        && Parser == other.Parser;

    public override int GetHashCode() => HashCode.Combine(Source, ImportRoot, FlagsKey, Parser);
}

/// <summary>A compiled program: the model, the types and the algebra once, and each goal's plan per
/// materialisation, compiled on first use. Thread-safe: binds run concurrently on several connections and repeat
/// (report 05 §6.7).</summary>
internal sealed class CompiledProgram
{
    private readonly SqlCompiler temporary;
    private readonly SqlCompiler persistent;
    private readonly ConcurrentDictionary<(string Goal, Materialization Materialization), ExecutionPlan> plans = new();

    public CompiledProgram(ProgramSource source, DuckDbCatalog functions)
    {
        ArgumentNullException.ThrowIfNull(source);
        Source = source;
        Catalog = DuckDbCatalog.Recording(functions);
        ParsedFile parsed;
        try
        {
            var options = new ParseOptions { ImportRoots = [""], FileSystem = new PhysicalFileSystem(source.ImportRoot), Parser = source.Parser };
            parsed = LogicaParser.ParseFile(source.Source, options);
        }
        catch (LogicaParseException e)
        {
            // The message without the reference's terminal highlighting, then where: the grammar parser's line and
            // column, and the text.
            string position = e.Line == 0 ? string.Empty
                : e.File == "main" ? $"Line {e.Line}, column {e.Column}: " : $"{e.File}, line {e.Line}, column {e.Column}: ";
            string message = position + e.RawMessage.Replace(">>", string.Empty, StringComparison.Ordinal).Replace("<<", string.Empty, StringComparison.Ordinal);
            string where = e.Location.ToString();
            throw new LogicaException(where.Length == 0 ? message : $"{message}\n  in: {(where.Length > 400 ? where[..400] + "…" : where)}", e);
        }

        try
        {
            ProgramModel model = ProgramModel.Build(CoreLowering.Lower(parsed.Rules), source.Flags, Catalog);
            if (model.Annotations.Engine != "duckdb")
            {
                throw new LogicaException($"The program is written for @Engine(\"{model.Annotations.Engine}\"); Logicanet runs DuckDB programs.");
            }

            ProgramTypes types = ProgramTypes.Infer(model);
            var algebra = new ProgramAlgebra(model, types);
            temporary = new SqlCompiler(model, types, algebra, Materialization.Temporary) { HostExtensions = HostFunctions.Extensions };
            persistent = new SqlCompiler(model, types, algebra, Materialization.Persistent) { HostExtensions = HostFunctions.Extensions };

            // Every rule now, so that every question of DuckDB's functions is asked of the catalog this bind read: a
            // later bind that compiles a goal finds them answered (the rules are kept; their errors wait for a goal).
            foreach (Clause clause in model.Predicates.Values.SelectMany(static p => p.Clauses))
            {
                foreach (QueryContext context in algebra.Queries.ContextsOf(clause))
                {
                    _ = algebra.Queries.Rule(context);
                }
            }
        }
        catch (LogicaCompileException e)
        {
            throw LogicaException.Of(e);
        }
    }

    public ProgramSource Source { get; }

    /// <summary>The functions of the database it was compiled for, with the questions the compiler asked of them.</summary>
    public DuckDbCatalog Catalog { get; }

    /// <summary>The plan of <paramref name="goal"/>; its compile error as a <see cref="LogicaException"/>.</summary>
    public ExecutionPlan Plan(string goal, Materialization materialization)
    {
        ExecutionPlan plan = plans.GetOrAdd((goal, materialization), key =>
            (key.Materialization == Materialization.Temporary ? temporary : persistent).Compile(key.Goal));
        return plan.Error is { } error ? throw LogicaException.Of(error) : plan;
    }
}

/// <summary>
/// The programs compiled so far, by text, import root and flags. A program is compiled for the functions of the
/// database (U2), which a bind reads with <c>duckdb_functions()</c> (about 20 ms): the first bind of a program reads
/// them; a later bind reads them again only where the program asked for more than DuckDB's own functions (a macro, an
/// extension's function, a name DuckDB lacks, such as an external table's), and compiles the program again when the
/// answers changed. Bounded: a long session that compiles many programs drops the cache and starts again rather than
/// growing without end.
/// </summary>
internal static class Programs
{
    private const int Capacity = 64;
    private static readonly ConcurrentDictionary<ProgramSource, Lazy<CompiledProgram>> Cache = new();

    public static CompiledProgram Get(ProgramSource source, Func<DuckDbCatalog> functions)
    {
        if (Cache.Count >= Capacity)
        {
            Cache.Clear();
        }

        DuckDbCatalog? read = null;
        DuckDbCatalog Read() => read ??= functions();
        CompiledProgram compiled = Value(source, Cache.GetOrAdd(source, s => new Lazy<CompiledProgram>(() => new CompiledProgram(s, Read()))));
        if (read is null && compiled.Catalog.DependsOnHost && !compiled.Catalog.Agrees(Read()))
        {
            // The database's functions changed since the program was compiled: compile it again.
            var again = new Lazy<CompiledProgram>(() => new CompiledProgram(source, Read()));
            Cache[source] = again;
            compiled = Value(source, again);
        }

        return compiled;
    }

    private static CompiledProgram Value(ProgramSource source, Lazy<CompiledProgram> entry)
    {
        try
        {
            return entry.Value;
        }
        catch (LogicaException)
        {
            // A program that does not compile is not kept: the next call, perhaps with another import root's files
            // or the database's functions changed, compiles it again.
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
