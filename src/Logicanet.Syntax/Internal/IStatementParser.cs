namespace Logicanet.Syntax.Internal;

/// <summary>
/// What <see cref="FileParser"/> asks of a parser for one statement (the text between two <c>;</c>, comments
/// removed). Two implement it: <see cref="Parser"/>, the faithful cascade, and
/// <see cref="Grammar.GrammarParser"/>, the tokenizer with a Pratt parser.
/// </summary>
internal interface IStatementParser
{
    /// <summary>The reference's fun mode: extra infix operators.</summary>
    public bool FunMode { get; }

    /// <summary><c>F(x) --&gt; e</c>, as <c>@CompileAsUdf(F)</c> and <c>F(x) = e</c>; null if the statement is not one.</summary>
    public (Rule Annotation, Rule Rule)? ParseFunctionRule(SourceSpan s);

    /// <summary><c>P := F(A: B)</c>, as a rule with head <c>@Make(P, F, {A: B})</c>; null if the statement is not one.</summary>
    public Rule? ParseFunctorRule(SourceSpan s);

    /// <summary>A rule.</summary>
    public Rule ParseRule(SourceSpan s);

    /// <summary>Releases what the parse of the last statement cached.</summary>
    public void EndStatement();
}
