using System.Collections.Immutable;
using Logicanet.Compiler.Core;
using Logicanet.Compiler.Types;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Queries;

/// <summary>What a table of a conjunctive query reads. Rung 6 decides how (a CTE, a materialised table, inline, the
/// state of a fixpoint).</summary>
public abstract record RelationRef
{
    /// <summary>The text the correspondence oracle uses for the relation (report 09 §15.4).</summary>
    public abstract string Key { get; }
}

/// <summary>A predicate of the program that was not injected, or an external table (a predicate without
/// clauses).</summary>
public sealed record PredicateRelation(string Predicate) : RelationRef
{
    /// <inheritdoc/>
    public override string Key => Predicate;
}

/// <summary>The least fixpoint of a component in <c>mode: "fixpoint"</c> (F1): one recursive CTE that holds every
/// member, tagged, named after the component's main predicate.</summary>
public sealed record FixpointRelation(string Main) : RelationRef
{
    /// <inheritdoc/>
    public override string Key => "Fixpoint(" + Main + ")";
}

/// <summary>A table function or table macro of DuckDB (U2), by DuckDB's name; the table that reads it has its
/// arguments (<see cref="QueryTable.Inputs"/>).</summary>
public sealed record TableFunctionRelation(string Function) : RelationRef
{
    /// <inheritdoc/>
    public override string Key => "TableFunction(" + Function + ")";
}

/// <summary>Recursion: a member's table as it is during the loop (the reference's <c>X_portal</c>, <c>X_diamond</c>).</summary>
public sealed record StateRelation(string Member) : RelationRef
{
    /// <inheritdoc/>
    public override string Key => $"State({Member})";
}

/// <summary>Recursion: a member after the loop (the reference's <c>X</c>), read where it was not injected.</summary>
public sealed record FinalRelation(string Member) : RelationRef
{
    /// <inheritdoc/>
    public override string Key => Member;
}

/// <summary>Flat recursion: a member at a level (the reference's <c>X_ifr3</c>).</summary>
public sealed record LevelRelation(string Member, int Level) : RelationRef
{
    /// <inheritdoc/>
    public override string Key => $"Level({Member},{Level})";
}

/// <summary>The union of a multi-body aggregation's helper clauses in a phase (the reference's
/// <c>X_MultBodyAggAux_fN</c>).</summary>
public sealed record HelperRelation(string Helper, TypingPhase Phase, int Level) : RelationRef
{
    /// <inheritdoc/>
    public override string Key => $"Helper({Helper},{PhaseName(Phase, Level)})";

    internal static string PhaseName(TypingPhase phase, int level) =>
        phase switch
        {
            TypingPhase.Template => "template",
            TypingPhase.Step => "step",
            TypingPhase.Level => "level" + level.ToString(System.Globalization.CultureInfo.InvariantCulture),
            TypingPhase.Final => "final",
            _ => "rule",
        };
}

/// <summary>Nothing: what the reference's unfolding reads as <c>nil</c> (a level below level 0, a level proven
/// empty).</summary>
public sealed record NilRelation : RelationRef
{
    /// <summary>The one instance.</summary>
    public static NilRelation Instance { get; } = new NilRelation();

    /// <inheritdoc/>
    public override string Key => "nil";
}

/// <summary>A term of a conjunctive query: no variables, only columns, unnestings and values.</summary>
public abstract record QueryTerm
{
    /// <summary>The term's type after the second type pass on the query; null in an untyped program.</summary>
    public LogicaType? Type { get; init; }
}

/// <summary>Column <paramref name="Field"/> of table number <paramref name="Table"/> of the query <paramref name="Up"/>
/// levels out (0: this query; a subquery's correlation is 1 or more).</summary>
public sealed record QueryColumn(int Up, int Table, FieldKey Field) : QueryTerm
{
    /// <summary>For the row <c>*</c> read as <c>..r</c> after other fields: those fields as written (<c>colN</c> for
    /// positional ones), which the row leaves out.</summary>
    public ImmutableArray<string> Except { get; init; } = [];
}

/// <summary>The element of unnesting number <paramref name="Index"/> of the query <paramref name="Up"/> levels
/// out.</summary>
public sealed record QueryUnnest(int Up, int Index) : QueryTerm;

/// <summary>A variable nothing binds (only in a query whose compilation failed).</summary>
public sealed record QueryVariable(string Name) : QueryTerm;

/// <summary>A literal: <paramref name="Kind"/> is <c>num</c>, <c>str</c>, <c>bool</c>, <c>null</c> or <c>pred</c>
/// (a predicate literal); <paramref name="Text"/> the number as written, the string, <c>True</c>/<c>False</c>, the
/// predicate.</summary>
public sealed record QueryLiteral(string Kind, string Text) : QueryTerm;

/// <summary>A list literal.</summary>
public sealed record QueryList(ImmutableArray<QueryTerm> Elements) : QueryTerm
{
    /// <summary>The literal's source text (its heritage), for messages; null where it has none.</summary>
    public string? Text { get; init; }
}

/// <summary>A call of a function or operator.</summary>
public sealed record QueryCall(string Function, ImmutableArray<KeyValuePair<FieldKey, QueryTerm>> Arguments) : QueryTerm;

/// <summary>A record literal.</summary>
public sealed record QueryRecord(ImmutableArray<KeyValuePair<FieldKey, QueryTerm>> Fields) : QueryTerm;

/// <summary>A field of a record.</summary>
public sealed record QueryField(QueryTerm Record, FieldKey Field) : QueryTerm;

/// <summary><c>if c1 then t1 ... else e</c>.</summary>
public sealed record QueryIf(ImmutableArray<KeyValuePair<QueryTerm, QueryTerm>> Branches, QueryTerm Otherwise) : QueryTerm;

/// <summary>An aggregation or negation as a subquery; null where the reference never compiles it (inside a
/// <c>~</c> constraint).</summary>
public sealed record QuerySubquery(RuleQuery? Query, bool IsNegation) : QueryTerm;

/// <summary>A table of a query and the columns the query uses, in the order they were bound.</summary>
public sealed record QueryTable(RelationRef Relation, ImmutableArray<FieldKey> Columns)
{
    /// <summary>For a <see cref="TableFunctionRelation"/>: the arguments of the call, positional ones by position and
    /// named ones by the parameter's name, as written; they may use the columns of the tables before it (a lateral
    /// call). Empty for any other relation.</summary>
    public ImmutableArray<KeyValuePair<FieldKey, QueryTerm>> Inputs { get; init; } = [];
}

/// <summary>A column of the select list; <paramref name="IsAggregated"/> for a head aggregation.</summary>
public sealed record SelectColumn(FieldKey Field, QueryTerm Term, bool IsAggregated);

/// <summary>
/// Rung 5: one rule as the reference's structure after injection and variable elimination (<c>RuleStructure</c>):
/// tables, unnestings, constraints, select, the group keys. Its terms name columns by position, so no generated name
/// appears in it.
/// </summary>
public sealed class ConjunctiveQuery
{
    internal ConjunctiveQuery(
        string head,
        bool distinct,
        ImmutableArray<QueryTable> tables,
        ImmutableArray<QueryTerm> unnestings,
        ImmutableArray<QueryTerm> constraints,
        ImmutableArray<SelectColumn> select)
    {
        Head = head;
        Distinct = distinct;
        Tables = tables;
        Unnestings = unnestings;
        Constraints = constraints;
        Select = select;
    }

    /// <summary>The head predicate (<c>Combine</c> for a subquery).</summary>
    public string Head { get; }

    /// <summary>True for a <c>distinct</c> rule: grouped by the columns that are not aggregated.</summary>
    public bool Distinct { get; }

    /// <summary>FROM, in order.</summary>
    public ImmutableArray<QueryTable> Tables { get; }

    /// <summary>The lists unnested, in the structure's order.</summary>
    public ImmutableArray<QueryTerm> Unnestings { get; }

    /// <summary>WHERE, in order; equalities left over by elimination last.</summary>
    public ImmutableArray<QueryTerm> Constraints { get; }

    /// <summary>SELECT, in head order.</summary>
    public ImmutableArray<SelectColumn> Select { get; }

    /// <summary>The GROUP BY keys of a distinct rule: the columns that are not aggregated, in select order.</summary>
    public IEnumerable<FieldKey> GroupKeys => Distinct ? Select.Where(static c => !c.IsAggregated).Select(static c => c.Field) : [];
}

/// <summary>The result of compiling one rule (or one aggregation subquery): a query, nothing (<c>nil</c>), or an
/// error.</summary>
public sealed class RuleQuery
{
    internal RuleQuery(ConjunctiveQuery? query, bool isNil, LogicaCompileException? error, string? stage)
    {
        Query = query;
        IsNil = isNil;
        Error = error;
        Stage = stage;
    }

    /// <summary>The query; for an error raised by one of its subqueries, the query as far as it was built.</summary>
    public ConjunctiveQuery? Query { get; }

    /// <summary>True when the rule reads nil: it contributes no row (the reference's <c>/* nil */</c>).</summary>
    public bool IsNil { get; }

    /// <summary>The error, if compilation failed.</summary>
    public LogicaCompileException? Error { get; }

    /// <summary>Where it failed: <c>extract</c>, <c>inject</c>, <c>eliminate</c>, <c>types</c>, <c>sql</c>, or
    /// <c>combine</c> for an error of a subquery.</summary>
    public string? Stage { get; }
}

/// <summary>A predicate compiled as a function (<c>@CompileAsUdf</c>, <c>F(x) --&gt; e</c>): its parameters in head
/// order (a positional argument is named after its variable), the key a call passes each one by (<c>col0</c> for a
/// position), and its value, where a parameter is a <see cref="QueryVariable"/>; or the error.</summary>
public sealed record FunctionQuery(ImmutableArray<string> Parameters, ImmutableArray<string> Keys, QueryTerm? Value, LogicaCompileException? Error);

/// <summary>Which instance of a clause a query is for: the clause and the phase of recursion it is compiled in
/// (rung 4's key), and for a helper the member that reads it.</summary>
public sealed class QueryContext(Clause clause, TypingPhase phase, int level, string? reader) : IEquatable<QueryContext>
{
    /// <summary>The clause.</summary>
    public Clause Clause { get; } = clause;

    /// <summary>The phase.</summary>
    public TypingPhase Phase { get; } = phase;

    /// <summary>The level of <see cref="TypingPhase.Level"/>, else 0.</summary>
    public int Level { get; } = level;

    /// <summary>For a helper of a recursive member: the member that reads it.</summary>
    public string? Reader { get; } = reader;

    /// <inheritdoc/>
    public bool Equals(QueryContext? other) =>
        other is not null && ReferenceEquals(Clause, other.Clause) && Phase == other.Phase && Level == other.Level
        && string.Equals(Reader, other.Reader, StringComparison.Ordinal);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => Equals(obj as QueryContext);

    /// <inheritdoc/>
    public override int GetHashCode() =>
        HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Clause), Phase, Level, Reader);
}
