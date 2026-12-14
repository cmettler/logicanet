using System.Collections.Immutable;
using Logicanet.Compiler.Queries;
using Logicanet.Syntax;

namespace Logicanet.Compiler.Algebra;

/// <summary>
/// A conjunctive query of rung 5 as operators (report 10 §6.3), and back: <c>Raise(Lower(q))</c> is <c>q</c> without
/// its type hints, the conservation test of this lowering.
/// </summary>
public static class Lowering
{
    /// <summary>The operators of a rule: its reads joined, its unnestings in dependency order, its constraints as a
    /// filter, then the select list projected or, for a <c>distinct</c> rule, grouped. <paramref name="strings"/>
    /// rewrites the text of string literals (flags, decision of 2026-12-14).</summary>
    public static Operator Lower(ConjunctiveQuery query, Func<string, string>? strings = null)
    {
        ArgumentNullException.ThrowIfNull(query);
        QueryTerm Term(QueryTerm term) => Lowering.Term(term, strings);
        Read ReadOf(QueryTable table) =>
            new Read(table.Relation, table.Columns) { Inputs = [.. table.Inputs.Select(i => new KeyValuePair<FieldKey, QueryTerm>(i.Key, Term(i.Value)))] };
        Operator from = query.Tables.Length switch
        {
            0 => Unit.Instance,
            1 => ReadOf(query.Tables[0]),
            _ => new Join([.. query.Tables.Select(ReadOf)]),
        };

        foreach (int index in UnnestOrder(query.Unnestings))
        {
            from = new Unnest(from, index, Term(query.Unnestings[index]));
        }

        var conjuncts = query.Constraints.Where(static c => !IsHint(c)).Select(Term).ToImmutableArray();
        if (conjuncts.Length > 0)
        {
            from = new Filter(from, conjuncts);
        }

        var select = query.Select.Select(c => c with { Term = Term(c.Term) }).ToImmutableArray();
        return query.Distinct ? new GroupBy(from, select) : new Project(from, select);
    }

    /// <summary>True for a type hint (<c>~</c>), which the reference never prints.</summary>
    public static bool IsHint(QueryTerm term) => term is QueryCall { Function: "~" };

    /// <summary>The order the reference's <c>SortUnnestings</c> allows: an unnesting after those whose elements its list
    /// uses; otherwise in the query's order. Rung 5 has rejected cycles.</summary>
    public static IReadOnlyList<int> UnnestOrder(ImmutableArray<QueryTerm> unnestings)
    {
        var uses = unnestings.Select(static u => Unnested(u, 0)).ToList();
        var done = new List<int>(unnestings.Length);
        var placed = new bool[unnestings.Length];
        while (done.Count < unnestings.Length)
        {
            int next = Enumerable.Range(0, unnestings.Length).First(i => !placed[i] && uses[i].All(j => placed[j]));
            placed[next] = true;
            done.Add(next);
        }

        return done;
    }

    // The unnestings of the query `up` levels out that a term reads.
    private static HashSet<int> Unnested(QueryTerm term, int up)
    {
        var found = new HashSet<int>();
        Visit(term, up);
        return found;

        void Visit(QueryTerm t, int depth)
        {
            switch (t)
            {
                case QueryUnnest u when u.Up == depth:
                    found.Add(u.Index);
                    break;
                case QueryList l:
                    l.Elements.ToList().ForEach(e => Visit(e, depth));
                    break;
                case QueryCall c:
                    c.Arguments.ToList().ForEach(a => Visit(a.Value, depth));
                    break;
                case QueryRecord r:
                    r.Fields.ToList().ForEach(f => Visit(f.Value, depth));
                    break;
                case QueryField f:
                    Visit(f.Record, depth);
                    break;
                case QueryIf i:
                    i.Branches.ToList().ForEach(b =>
                    {
                        Visit(b.Key, depth);
                        Visit(b.Value, depth);
                    });
                    Visit(i.Otherwise, depth);
                    break;
                case QuerySubquery { Query.Query: { } q }:
                    foreach (QueryTerm inner in Terms(q))
                    {
                        Visit(inner, depth + 1);
                    }

                    break;
            }
        }
    }

    /// <summary>Every term of a query: the arguments of its table functions, unnestings, constraints, select, in that
    /// order.</summary>
    public static IEnumerable<QueryTerm> Terms(ConjunctiveQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        return query.Tables.SelectMany(static t => t.Inputs.Select(static i => i.Value))
            .Concat(query.Unnestings).Concat(query.Constraints).Concat(query.Select.Select(static c => c.Term));
    }

    // A term with its subqueries lowered.
    /// <summary>A term outside a rule, such as a function's value: its aggregations and negations as subqueries, its
    /// string literals rewritten by <paramref name="strings"/>.</summary>
    public static QueryTerm LowerTerm(QueryTerm term, Func<string, string>? strings = null)
    {
        ArgumentNullException.ThrowIfNull(term);
        return Term(term, strings);
    }

    private static QueryTerm Term(QueryTerm term, Func<string, string>? strings) =>
        term switch
        {
            QueryLiteral { Kind: "str" } l when strings is not null => l with { Text = strings(l.Text) },
            QueryList l => l with { Elements = [.. l.Elements.Select(e => Term(e, strings))] },
            QueryCall c => c with { Arguments = [.. c.Arguments.Select(a => new KeyValuePair<FieldKey, QueryTerm>(a.Key, Term(a.Value, strings)))] },
            QueryRecord r => r with { Fields = [.. r.Fields.Select(f => new KeyValuePair<FieldKey, QueryTerm>(f.Key, Term(f.Value, strings)))] },
            QueryField f => f with { Record = Term(f.Record, strings) },
            QueryIf i => i with
            {
                Branches = [.. i.Branches.Select(b => new KeyValuePair<QueryTerm, QueryTerm>(Term(b.Key, strings), Term(b.Value, strings)))],
                Otherwise = Term(i.Otherwise, strings),
            },
            QuerySubquery s => new SubqueryValue(
                s.Query?.Query is { } q ? Lower(q, strings) : new EmptyRelation([]),
                s.IsNegation) { Type = s.Type },
            _ => term,
        };

    /// <summary>The conjunctive query an operator tree of <see cref="Lower"/> came from, without type hints (subqueries
    /// raised too): the conservation test.</summary>
    public static ConjunctiveQuery Raise(Operator rule, string head)
    {
        ArgumentNullException.ThrowIfNull(rule);
        (Operator input, ImmutableArray<SelectColumn> select, bool distinct) = rule switch
        {
            Project p => (p.Input, p.Columns, false),
            GroupBy g => (g.Input, g.Columns, true),
            _ => throw new ArgumentException($"Not a rule: {rule.GetType().Name}.", nameof(rule)),
        };

        ImmutableArray<QueryTerm> constraints = [];
        if (input is Filter filter)
        {
            constraints = [.. filter.Conjuncts.Select(t => Up(t, head))];
            input = filter.Input;
        }

        var unnestings = new SortedDictionary<int, QueryTerm>();
        while (input is Unnest unnest)
        {
            unnestings[unnest.Index] = Up(unnest.List, head);
            input = unnest.Input;
        }

        QueryTable TableOf(Read r) =>
            new QueryTable(r.Relation, r.Columns) { Inputs = [.. r.Inputs.Select(i => new KeyValuePair<FieldKey, QueryTerm>(i.Key, Up(i.Value, head)))] };
        ImmutableArray<QueryTable> tables = input switch
        {
            Unit => [],
            Read read => [TableOf(read)],
            Join join => [.. join.Inputs.Select(TableOf)],
            _ => throw new ArgumentException($"Not the source of a rule: {input.GetType().Name}.", nameof(rule)),
        };

        return new ConjunctiveQuery(
            head,
            distinct,
            tables,
            [.. unnestings.Values],
            constraints,
            [.. select.Select(c => c with { Term = Up(c.Term, head) })]);
    }

    private static QueryTerm Up(QueryTerm term, string head) =>
        term switch
        {
            QueryList l => l with { Elements = [.. l.Elements.Select(e => Up(e, head))] },
            QueryCall c => c with { Arguments = [.. c.Arguments.Select(a => new KeyValuePair<FieldKey, QueryTerm>(a.Key, Up(a.Value, head)))] },
            QueryRecord r => r with { Fields = [.. r.Fields.Select(f => new KeyValuePair<FieldKey, QueryTerm>(f.Key, Up(f.Value, head)))] },
            QueryField f => f with { Record = Up(f.Record, head) },
            QueryIf i => i with
            {
                Branches = [.. i.Branches.Select(b => new KeyValuePair<QueryTerm, QueryTerm>(Up(b.Key, head), Up(b.Value, head)))],
                Otherwise = Up(i.Otherwise, head),
            },
            SubqueryValue { Body: EmptyRelation } s => new QuerySubquery(null, s.IsNegation) { Type = s.Type },
            SubqueryValue s => new QuerySubquery(new RuleQuery(Raise(s.Body, head), false, null, null), s.IsNegation) { Type = s.Type },
            _ => term,
        };
}
