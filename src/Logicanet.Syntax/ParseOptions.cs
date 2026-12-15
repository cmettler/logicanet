using System.Collections.Immutable;
using System.Text;

namespace Logicanet.Syntax;

/// <summary>How <see cref="LogicaParser.ParseFile"/> resolves imports.</summary>
public sealed class ParseOptions
{
    /// <summary>The defaults: imports relative to the file system's base directory, as the reference with no
    /// <c>LOGICAPATH</c> resolves them relative to the current directory.</summary>
    public static ParseOptions Default { get; } = new ParseOptions();

    /// <summary>
    /// Where <c>import a.b.P</c> looks for <c>a/b.l</c>. One root behaves like the reference's string import root,
    /// several like its list (the first existing file wins; the error lists every path considered).
    /// </summary>
    public ImmutableArray<string> ImportRoots { get; init; } = [""];

    /// <summary>Where imported files are read from.</summary>
    public ILogicaFileSystem FileSystem { get; init; } = PhysicalFileSystem.CurrentDirectory;

    /// <summary>Which parser reads the program; the faithful one by default.</summary>
    public ParserKind Parser { get; init; } = ParserKind.Faithful;
}

/// <summary>The two parsers of <see cref="LogicaParser"/>.</summary>
public enum ParserKind
{
    /// <summary>
    /// The port of the reference's parser: the same trees and the same errors, quirks included (<c>docs/parser.md</c>).
    /// </summary>
    Faithful,

    /// <summary>
    /// A tokenizer with a Pratt parser (<c>docs/grammar.md</c>): the faithful parser's trees on the programs it
    /// accepts, a few programs more that the reference rejects only because it splits text, and errors in its own
    /// words with their line and column.
    /// </summary>
    Grammar,
}

/// <summary>The files a parse may import.</summary>
public interface ILogicaFileSystem
{
    /// <summary>True if <paramref name="path"/> (as built from an import root) names a file.</summary>
    public bool FileExists(string path);

    /// <summary>
    /// The text of the file as the reference reads it with <c>open(path).read()</c> in UTF-8 mode: UTF-8, a byte
    /// order mark kept as U+FEFF, and <c>\r\n</c> and <c>\r</c> turned into <c>\n</c>.
    /// </summary>
    public string ReadAllText(string path);
}

/// <summary>Files on disk; relative paths are resolved against a base directory.</summary>
/// <param name="baseDirectory">The directory relative import paths start from; null for the current directory.</param>
public sealed class PhysicalFileSystem(string? baseDirectory = null) : ILogicaFileSystem
{
    private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>Paths relative to the process's current directory.</summary>
    public static PhysicalFileSystem CurrentDirectory { get; } = new PhysicalFileSystem();

    /// <inheritdoc/>
    public bool FileExists(string path) => File.Exists(Resolve(path));

    /// <inheritdoc/>
    public string ReadAllText(string path) => ReadLikePython(Resolve(path));

    /// <summary>Reads a file as the reference's <c>open(path).read()</c> does in UTF-8 mode.</summary>
    public static string ReadLikePython(string path)
    {
        string text;
        using (var reader = new StreamReader(path, StrictUtf8, detectEncodingFromByteOrderMarks: false))
        {
            text = reader.ReadToEnd();
        }

        return NormalizeNewlines(text);
    }

    /// <summary>Python's universal newlines: <c>\r\n</c> and <c>\r</c> become <c>\n</c>.</summary>
    public static string NormalizeNewlines(string text) =>
        text.Contains('\r') ? text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n') : text;

    private string Resolve(string path) =>
        baseDirectory is null || Path.IsPathRooted(path) ? path : Path.Combine(baseDirectory, path);
}
