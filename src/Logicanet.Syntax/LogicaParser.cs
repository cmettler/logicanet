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
// Ported to C# for Logicanet from parser_py/parse.py (ParseFile, ParseRule, EnactIncantations); changed from the
// original.

using Logicanet.Syntax.Internal;

namespace Logicanet.Syntax;

/// <summary>
/// The Logica parser: a faithful port of the reference's <c>parser_py/parse.py</c>. Same program text, same syntax
/// tree; <see cref="AstJsonWriter"/> renders it exactly as <c>logica.py &lt;file&gt; parse</c> does.
/// </summary>
/// <remarks>
/// Deliberate differences from the reference: fun mode is per parse, not per process; no Python recursion limit;
/// where the reference crashes with a Python exception, a <see cref="LogicaParseException"/> names it in
/// <see cref="LogicaParseException.ReferenceCrash"/>. The parser holds no shared state and is thread-safe.
/// </remarks>
public static class LogicaParser
{
    /// <summary>The sentence that turns on the reference's experimental operators ("fun mode") when it occurs
    /// anywhere in the main file, comments included.</summary>
    public const string Incantation = "Signa inter verba conjugo, symbolum infixus evoco!";

    /// <summary>Parses a main file and everything it imports.</summary>
    /// <exception cref="LogicaParseException">The program does not parse.</exception>
    public static ParsedFile ParseFile(string text, ParseOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        bool funMode = text.Contains(Incantation, StringComparison.Ordinal);
        var fileParser = new FileParser(new Parser(funMode), options ?? ParseOptions.Default);
        return Guard(() => fileParser.ParseMain(text));
    }

    /// <summary>
    /// Parses one statement that is a rule, without comment removal or any whole-file rewrite (the reference's
    /// <c>ParseRule</c>, which its compiler calls on generated text).
    /// </summary>
    /// <exception cref="LogicaParseException">The rule does not parse.</exception>
    public static Rule ParseRule(string text, bool funMode = false)
    {
        ArgumentNullException.ThrowIfNull(text);
        var parser = new Parser(funMode);
        return Guard(() => parser.ParseRule(new SourceSpan(text)));
    }

    private static T Guard<T>(Func<T> parse)
    {
        try
        {
            return parse();
        }
        catch (InsufficientExecutionStackException)
        {
            throw LogicaParseException.Crash(
                "RecursionError", "The program is nested too deeply to parse.", new SourceSpan(string.Empty));
        }
    }
}
