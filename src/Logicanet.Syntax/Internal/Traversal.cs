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
// Ported to C# for Logicanet from parser_py/parse.py (Traverse); changed from the original.

using System.Buffers;

namespace Logicanet.Syntax.Internal;

/// <summary>What a step of <see cref="Traversal"/> reports, the reference's <c>status</c>.</summary>
internal enum TraversalStatus : byte
{
    /// <summary><c>'OK'</c>.</summary>
    Ok,

    /// <summary><c>'Unmatched'</c>: a closing bracket that matches nothing. The traversal ends.</summary>
    Unmatched,

    /// <summary><c>'EOL in string'</c>: a newline inside <c>"..."</c>. The same index is then reported again as OK.</summary>
    EndOfLineInString,
}

/// <summary>
/// The reference's <c>Traverse</c> generator: walks the text and reports, for every character that is not part
/// of a comment, the stack of open brackets, strings and comments after it.
/// </summary>
/// <remarks>
/// <para>States: <c>( { [</c> brackets, <c>"</c> and <c>'</c> strings, <c>\</c> an escape inside <c>'...'</c>,
/// <c>`</c> a backtick name, <c>3</c> a <c>"""</c> string, <c>#</c> a line comment, <c>/</c> a block comment.</para>
/// <para>Reproduced exactly, quirks included: a character escaped inside <c>'...'</c> is still tracked as a
/// bracket; the three quotes of <c>"""</c> are reported at three consecutive indices; comment characters are not
/// reported, but the newline ending a <c>#</c> comment is.</para>
/// <para>The stack lives in a caller-supplied buffer and grows into a pooled array if it overflows: no allocation
/// per step. Dispose returns the pooled array.</para>
/// </remarks>
internal ref struct Traversal
{
    /// <summary>Size of the stack buffer callers stackalloc; deeper nesting rents from the pool.</summary>
    public const int InlineDepth = 32;

    private readonly ReadOnlySpan<char> text;
    private Span<char> stack;
    private char[]? rented;
    private int depth;
    private int position;
    private int owedTripleQuote;
    private bool owedOkAtSameIndex;
    private bool stopped;

    public Traversal(ReadOnlySpan<char> text, Span<char> buffer)
    {
        this.text = text;
        stack = buffer;
        rented = null;
        depth = 0;
        position = -1;
        owedTripleQuote = 0;
        owedOkAtSameIndex = false;
        stopped = false;
        Index = -1;
        Status = TraversalStatus.Ok;
    }

    /// <summary>The index of the character reported by the last <see cref="MoveNext"/>.</summary>
    public int Index { get; private set; }

    /// <summary>The status of the last step.</summary>
    public TraversalStatus Status { get; private set; }

    /// <summary>The reference's <c>not state</c>: nothing is open.</summary>
    public readonly bool IsTopLevel => depth == 0;

    /// <summary>The reference's <c>state == c</c>: exactly one thing is open, and it is <paramref name="c"/>.</summary>
    public readonly bool StateIs(char c) => depth == 1 && stack[0] == c;

    /// <summary>The reference's <c>state[0]</c>: the outermost open thing. Only meaningful when something is open.</summary>
    public readonly char Outermost => stack[0];

    /// <summary>The reference's <c>len(state)</c>: how many things are open.</summary>
    public readonly int Depth => depth;

    /// <summary>The reference's <c>state[-1]</c>: the innermost open thing, or <c>'\0'</c> when nothing is.</summary>
    public readonly char Top => depth == 0 ? '\0' : stack[depth - 1];

    public bool MoveNext()
    {
        if (owedOkAtSameIndex)
        {
            owedOkAtSameIndex = false;
            Status = TraversalStatus.Ok;
            return true;
        }

        if (owedTripleQuote > 0)
        {
            owedTripleQuote--;
            Index++;
            Status = TraversalStatus.Ok;
            return true;
        }

        if (stopped)
        {
            return false;
        }

        while (position + 1 < text.Length)
        {
            position++;
            char c = text[position];
            bool trackParenthesis = true;
            char state = depth == 0 ? '\0' : stack[depth - 1];
            switch (state)
            {
                case '#':
                    trackParenthesis = false;
                    if (c != '\n')
                    {
                        // Comments are invisible to the compiler.
                        continue;
                    }

                    depth--;
                    break;
                case '"':
                    trackParenthesis = false;
                    if (c == '\n')
                    {
                        Index = position;
                        Status = TraversalStatus.EndOfLineInString;
                        owedOkAtSameIndex = true;
                        return true;
                    }

                    if (c == '"')
                    {
                        depth--;
                    }

                    break;
                case '\'':
                    trackParenthesis = false;
                    if (c == '\'')
                    {
                        depth--;
                    }

                    if (c == '\\')
                    {
                        Push('\\');
                    }

                    break;
                case '\\':
                    // The character is screened, whatever it is; brackets are still tracked (as in the reference).
                    depth--;
                    break;
                case '`':
                    trackParenthesis = false;
                    if (c == '`')
                    {
                        depth--;
                    }

                    break;
                case '3':
                    trackParenthesis = false;
                    if (IsAt(position, "\"\"\""))
                    {
                        depth--;
                        return TripleQuote();
                    }

                    break;
                case '/':
                    if (IsAt(position, "*/"))
                    {
                        depth--;
                        position++;
                    }

                    // Comments are invisible to the compiler.
                    continue;
                default:
                    if (c == '#')
                    {
                        Push('#');
                        continue;
                    }

                    if (IsAt(position, "\"\"\""))
                    {
                        Push('3');
                        return TripleQuote();
                    }

                    if (c is '"' or '\'' or '`')
                    {
                        Push(c);
                    }
                    else if (IsAt(position, "/*"))
                    {
                        Push('/');
                        position++;
                        continue;
                    }

                    break;
            }

            if (trackParenthesis)
            {
                if (c is '(' or '{' or '[')
                {
                    Push(c);
                }
                else if (c is ')' or '}' or ']')
                {
                    char open = c switch { ')' => '(', '}' => '{', _ => '[' };
                    if (depth > 0 && stack[depth - 1] == open)
                    {
                        depth--;
                    }
                    else
                    {
                        Index = position;
                        Status = TraversalStatus.Unmatched;
                        stopped = true;
                        return true;
                    }
                }
            }

            Index = position;
            Status = TraversalStatus.Ok;
            return true;
        }

        return false;
    }

    public void Dispose()
    {
        if (rented is not null)
        {
            ArrayPool<char>.Shared.Return(rented);
            rented = null;
        }
    }

    // The three quotes of """ are reported at three consecutive indices with the same state.
    private bool TripleQuote()
    {
        Index = position;
        Status = TraversalStatus.Ok;
        owedTripleQuote = 2;
        position += 2;
        return true;
    }

    private readonly bool IsAt(int index, string token) => text[index..].StartsWith(token, StringComparison.Ordinal);

    private void Push(char c)
    {
        if (depth == stack.Length)
        {
            char[] larger = ArrayPool<char>.Shared.Rent(Math.Max(InlineDepth, stack.Length * 2));
            stack.CopyTo(larger);
            if (rented is not null)
            {
                ArrayPool<char>.Shared.Return(rented);
            }

            rented = larger;
            stack = larger;
        }

        stack[depth++] = c;
    }
}
