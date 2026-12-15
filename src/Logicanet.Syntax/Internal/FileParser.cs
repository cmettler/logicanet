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
// Ported to C# for Logicanet from parser_py/parse.py (SplitImport, ParseImport, ParseFile); changed from the
// original.

using System.Collections.Immutable;
using static Logicanet.Syntax.Internal.Splitting;

namespace Logicanet.Syntax.Internal;

/// <summary>
/// One parse of a main file and everything it imports: the reference's <c>ParseFile</c>, with its
/// <c>parsed_imports</c> dictionary (insertion-ordered: the order imports are first met is the order their rules
/// follow main's).
/// </summary>
internal sealed class FileParser(IStatementParser parser, ParseOptions options)
{
    private const string MainFile = "main";

    private readonly OrderedDictionary<string, ParsedFile?> parsedImports = new(StringComparer.Ordinal);

    public ParsedFile ParseMain(string text) => ParseFile(text, MainFile, []);

    // The grammar parser reports where an error is; the faithful parser's messages are the reference's.
    private readonly bool positions = parser is Grammar.GrammarParser;

    private ParsedFile ParseFile(string text, string fileName, ImmutableArray<string> importChain)
    {
        List<int>? offsets = positions ? new List<int>(text.Length) : null;
        SourceSpan s;
        List<SourceSpan> statements;
        try
        {
            s = new SourceSpan(RemoveComments(new SourceSpan(text), offsets));
        }
        catch (LogicaParseException e) when (positions && e.File is null)
        {
            throw Locate(e, fileName, text, e.Location.Start);
        }

        try
        {
            statements = Split(s, ";");
        }
        catch (LogicaParseException e) when (positions && e.File is null)
        {
            throw Locate(e, fileName, text, Original(offsets!, text, e.Location.Start));
        }

        importChain = importChain.Add(fileName);
        var rules = new List<Rule>();
        var importedPredicates = new List<ImportedPredicate>();
        var predicatesCreatedByImport = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (SourceSpan statement in statements)
        {
            if (statement.IsEmpty)
            {
                continue;
            }

            try
            {
                ParseStatement(statement, importChain, rules, importedPredicates, predicatesCreatedByImport);
            }
            catch (LogicaParseException e) when (positions && e.File is null)
            {
                // An error in the statement's own text is located; one in text the parser made up, at the statement.
                int offset = statement.Start
                    + (e.Location.Heritage.Length == statement.Length && e.Location.Heritage == statement.ToString() ? e.Location.Start : 0);
                throw Locate(e, fileName, text, Original(offsets!, text, offset));
            }
        }

        return Assemble(fileName, rules, importedPredicates, predicatesCreatedByImport);
    }

    private void ParseStatement(
        SourceSpan statement,
        ImmutableArray<string> importChain,
        List<Rule> rules,
        List<ImportedPredicate> importedPredicates,
        Dictionary<string, HashSet<string>> predicatesCreatedByImport)
    {
        if (statement.StartsWith("import "))
        {
            SourceSpan importText = statement["import ".Length..];
            var (file, predicate, synonym) = SplitImport(importText);
            ParseImport(file, importChain);
            importedPredicates.Add(new ImportedPredicate(file, predicate, synonym));
            if (!predicatesCreatedByImport.ContainsKey(file))
            {
                ImmutableArray<Rule> importedRules = parsedImports[file]!.Rules;
                predicatesCreatedByImport[file] =
                    new HashSet<string>([.. Definitions.Defined(importedRules), .. Definitions.Made(importedRules)], StringComparer.Ordinal);
            }

            return;
        }

        // Each statement is its own heritage.
        var statementText = new SourceSpan(statement.ToString());
        Rule? rule = null;
        if (parser.ParseFunctionRule(statementText) is { } annotationAndRule)
        {
            rules.Add(annotationAndRule.Annotation);
            rule = annotationAndRule.Rule;
        }

        rule ??= parser.ParseFunctorRule(statementText);
        if (rule is null)
        {
            (List<Rule> annotations, rule) = Denotations.Annotations(parser.ParseRule(statementText));
            rules.AddRange(annotations);
        }

        rules.Add(rule);
        parser.EndStatement();
    }

    private ParsedFile Assemble(
        string fileName,
        List<Rule> rules,
        List<ImportedPredicate> importedPredicates,
        Dictionary<string, HashSet<string>> predicatesCreatedByImport)
    {
        // Eliminate explicit disjunctions via DNF reduction.
        rules = DisjunctiveNormalForm.Rewrite(rules);
        // Multi-body aggregation. (The reference's third rewrite, AggergationsAsExpressions, is built into
        // Aggregation: aggregations are created in their expression form.)
        rules = MultiBodyAggregation.Rewrite(rules);

        string prefix = fileName == MainFile ? "" : PredicatesPrefix(fileName);

        // Renaming predicates, adding the file prefix to them.
        if (fileName != MainFile)
        {
            foreach (string predicate in Definitions.Defined(rules).Union(Definitions.Made(rules), StringComparer.Ordinal))
            {
                if (predicate[0] != '@' && predicate != "++?")
                {
                    rules = new PredicateRenamer(predicate, prefix + predicate).Rename(rules);
                }
            }
        }

        foreach (ImportedPredicate imported in importedPredicates)
        {
            string importPrefix = parsedImports[imported.File]!.PredicatesPrefix;
            if (importPrefix.Length == 0)
            {
                throw LogicaParseException.Crash(
                    "AssertionError", $"Empty import prefix: {imported.File}", new SourceSpan(imported.File));
            }

            string importedAs = string.IsNullOrEmpty(imported.Synonym) ? imported.PredicateName : imported.Synonym;
            var renamer = new PredicateRenamer(importedAs, importPrefix + imported.PredicateName);
            rules = renamer.Rename(rules);
            if (!predicatesCreatedByImport[imported.File].Contains(importPrefix + imported.PredicateName))
            {
                throw new LogicaParseException(
                    $"Predicate {imported.PredicateName} from file {imported.File} is imported by {fileName}, but is not defined.",
                    new SourceSpan(imported.File + " -> " + imported.PredicateName));
            }

            if (renamer.Count == 0)
            {
                throw new LogicaParseException(
                    $"Predicate {imported.PredicateName} from file {imported.File} is imported by {fileName}, but not used.",
                    new SourceSpan(imported.File + " -> " + importedAs));
            }
        }

        // The main file assembles all the rules together.
        if (fileName == MainFile)
        {
            var defined = new HashSet<string>(Definitions.Defined(rules), StringComparer.Ordinal);
            foreach (ParsedFile? imported in parsedImports.Values)
            {
                List<string> newPredicates = Definitions.Defined(imported!.Rules);
                List<string> overridden = newPredicates.FindAll(defined.Contains);
                if (overridden.Exists(static p => p[0] != '@'))
                {
                    throw new LogicaParseException(
                        $"Predicate from file {imported.FileName} is overridden by some importer.",
                        new SourceSpan("{" + string.Join(", ", overridden.ConvertAll(PythonText.Repr)) + "}"));
                }

                defined.UnionWith(newPredicates);
                rules.AddRange(imported.Rules);
            }
        }

        return new ParsedFile([.. rules], [.. importedPredicates], prefix, fileName);
    }

    // The offset in the file of an offset in its text without comments.
    private static int Original(List<int> offsets, string text, int offset) =>
        offset < offsets.Count ? offsets[offset] : offsets.Count == 0 ? 0 : Math.Min(text.Length, offsets[^1] + 1);

    private static LogicaParseException Locate(LogicaParseException e, string fileName, string text, int offset)
    {
        offset = Math.Clamp(offset, 0, text.Length);
        int lineStart = offset == 0 ? 0 : text.LastIndexOf('\n', offset - 1) + 1;
        int line = 1 + text.AsSpan(0, lineStart).Count('\n');
        return e.At(fileName, line, offset - lineStart + 1);
    }

    /// <summary><c>path.to.file.Predicate [as Synonym]</c>: the file path, the predicate and the synonym.</summary>
    private static (string File, string Predicate, string? Synonym) SplitImport(SourceSpan importText)
    {
        List<SourceSpan> pathSynonym = Split(importText, " as ");
        if (pathSynonym.Count > 2)
        {
            // The reference formats this message with a '%' that has no placeholder and raises TypeError.
            throw LogicaParseException.Crash("TypeError", "Too many \"as\":", importText);
        }

        string? synonym = pathSynonym.Count == 2 ? pathSynonym[1].ToString() : null;
        string[] importParts = pathSynonym[0].ToString().Split('.');
        string predicate = importParts[^1];
        if (predicate.Length == 0)
        {
            throw LogicaParseException.Crash("IndexError", "string index out of range", importText);
        }

        if (!PythonText.IsUpperInvariantFirst(predicate))
        {
            throw LogicaParseException.Crash("AssertionError", $"One import per predicate please. Violator: {importText}", importText);
        }

        return (string.Join('.', importParts[..^1]), predicate, synonym);
    }

    private void ParseImport(string file, ImmutableArray<string> importChain)
    {
        if (parsedImports.TryGetValue(file, out ParsedFile? parsed))
        {
            if (parsed is null)
            {
                throw new LogicaParseException(
                    $"Circular imports are not allowed: {string.Join("->", importChain.Add(file))}.", new SourceSpan(file));
            }

            return;
        }

        parsedImports[file] = null;
        string relativePath = file.Replace('.', '/') + ".l";
        string? path = null;
        if (options.ImportRoots.Length == 1)
        {
            string candidate = JoinPath(options.ImportRoots[0], relativePath);
            if (!options.FileSystem.FileExists(candidate))
            {
                throw new LogicaParseException($"Imported file not found: {candidate}.", ImportLocation(file));
            }

            path = candidate;
        }
        else
        {
            var considered = new List<string>(options.ImportRoots.Length);
            foreach (string root in options.ImportRoots)
            {
                string candidate = JoinPath(root, relativePath);
                considered.Add(candidate);
                if (options.FileSystem.FileExists(candidate))
                {
                    path = candidate;
                    break;
                }
            }

            if (path is null)
            {
                throw new LogicaParseException(
                    $"Imported file not found. Considered: \n- {string.Join("\n- ", considered)}.", ImportLocation(file));
            }
        }

        parsedImports[file] = ParseFile(options.FileSystem.ReadAllText(path), file, importChain);
    }

    // The reference points at "X." in the synthetic text "import X.<PREDICATE>".
    private static SourceSpan ImportLocation(string file)
    {
        string text = "import " + file + ".<PREDICATE>";
        return new SourceSpan(text, 7, text.Length - 11 - 7);
    }

    // os.path.join, always with '/' so that messages do not depend on the platform.
    private static string JoinPath(string root, string relative) =>
        root.Length == 0 || relative.StartsWith('/') ? relative
        : root.EndsWith('/') || root.EndsWith('\\') ? root + relative
        : root + "/" + relative;

    // A prefix unique among the imports parsed so far: the last path component, capitalised, plus '_'.
    private string PredicatesPrefix(string fileName)
    {
        var existing = new HashSet<string>(StringComparer.Ordinal);
        foreach (ParsedFile? parsed in parsedImports.Values)
        {
            if (parsed is not null && !existing.Add(parsed.PredicatesPrefix))
            {
                throw LogicaParseException.Crash(
                    "AssertionError", $"Duplicate import prefix {parsed.PredicatesPrefix}.", new SourceSpan(fileName));
            }
        }

        string prefix = PythonText.Capitalize(fileName.Split('.')[^1]) + "_";
        if (existing.Contains(prefix))
        {
            // The reference means to prepend earlier path components here, but its assertion always fails.
            throw LogicaParseException.Crash(
                "AssertionError",
                $"It looks like some of import paths are equal modulo symbols _ and /. This confuses me: {prefix}",
                new SourceSpan(fileName));
        }

        return prefix;
    }
}
