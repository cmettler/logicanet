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
// Ported to C# for Logicanet from parser_py/parse.py (ParsingException) and common/color.py; changed from the
// original.

using System.Text;

namespace Logicanet.Syntax;

/// <summary>
/// A Logica program that does not parse: the reference's <c>ParsingException</c>.
/// </summary>
/// <remarks>
/// <para><see cref="Exception.Message"/> is the reference's <c>str(e)</c>: the template text with <c>&gt;&gt;</c>
/// and <c>&lt;&lt;</c> turned into the ANSI bold and reset codes. <see cref="RawMessage"/> keeps the markers.</para>
/// <para>Where the reference does not raise a <c>ParsingException</c> but crashes (an <c>AssertionError</c>,
/// <c>IndexError</c>, <c>TypeError</c>, or <c>SyntaxError</c> from <c>ast.literal_eval</c>), Logicanet raises
/// this exception too and names the reference's exception in <see cref="ReferenceCrash"/>.</para>
/// </remarks>
public sealed class LogicaParseException : Exception
{
    internal const string Bold = "\u001b[1m";
    internal const string Reset = "\u001b[0m";
    internal const string Underline = "\u001b[4m";
    internal const string Red = "\u001b[91m";

    /// <summary>A parse error at <paramref name="location"/>; <paramref name="rawMessage"/> may mark text with &gt;&gt; and &lt;&lt;.</summary>
    public LogicaParseException(string rawMessage, SourceSpan location)
        : base(Highlight(rawMessage))
    {
        RawMessage = rawMessage;
        Location = location;
    }

    private LogicaParseException(string rawMessage, SourceSpan location, string referenceCrash)
        : this(rawMessage, location) =>
        ReferenceCrash = referenceCrash;

    /// <summary>The message with the reference's &gt;&gt;highlight&lt;&lt; markers.</summary>
    public string RawMessage { get; }

    /// <summary>Where the error is; its heritage is the statement (or file) it occurred in.</summary>
    public SourceSpan Location { get; }

    /// <summary>
    /// The Python exception type the reference raises here instead of a <c>ParsingException</c>, or null when
    /// it raises a <c>ParsingException</c>.
    /// </summary>
    public string? ReferenceCrash { get; }

    /// <summary>The reference's <c>ShowMessage()</c> output: the location in context, then the message.</summary>
    public string ShowMessage()
    {
        var (before, error, after) = Location.Pieces();
        if (before.Length > 300)
        {
            before = before[^300..];
        }

        if (after.Length > 300)
        {
            after = after[..300];
        }

        if (error.Length == 0)
        {
            error = "<EMPTY>";
        }

        var builder = new StringBuilder();
        builder.Append(Underline).Append("Parsing").Append(Reset).Append(":\n");
        builder.Append(before).Append(Bold).Append(error).Append(Reset).Append(after).Append('\n');
        builder.Append("\n[ ").Append(Red).Append("Error").Append(Reset).Append(" ] ").Append(Message).Append('\n');
        return builder.ToString();
    }

    internal static LogicaParseException Crash(string pythonException, string rawMessage, SourceSpan location) =>
        new LogicaParseException(rawMessage, location, pythonException);

    private static string Highlight(string rawMessage) =>
        rawMessage.Replace(">>", Bold, StringComparison.Ordinal).Replace("<<", Reset, StringComparison.Ordinal);
}
