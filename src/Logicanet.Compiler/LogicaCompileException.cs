using Logicanet.Syntax;

namespace Logicanet.Compiler;

/// <summary>A program that parses but does not compile: the reference's <c>RuleCompileException</c>.</summary>
/// <param name="message">What is wrong.</param>
/// <param name="location">Where: a node's source text, or the rule's.</param>
public sealed class LogicaCompileException(string message, SourceSpan location) : Exception(message)
{
    /// <summary>Where the error is.</summary>
    public SourceSpan Location { get; } = location;
}
