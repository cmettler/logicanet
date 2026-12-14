# Placement of every kind of reference.
@Engine("duckdb");
Base(1, "a"); Base(2, "b"); Base(3, "c");
One(x, s) :- Base(x, s), x > 1;                 # one rule, plain: injected
Two(x) :- Base(x, s), s == "a"; Two(x) :- Base(x, s), s == "c";   # two rules: CTE, UNION ALL
D(s) distinct :- Base(x, s);                    # distinct: CTE
Agg(s) += x :- Base(x, s);                      # aggregating: CTE
@With(W); W(x) :- Base(x, s), x < 3;            # forced CTE
@NoWith(NW); NW(x) :- Base(x, s), x < 3; NW(x) :- Base(x, s), x > 2;   # inline subquery
@NoInject(NI); NI(x) :- Base(x, s), x != 2;     # not injected: CTE
@Ground(G); G(x) :- Two(x);                     # materialised
@Ground(GN, "logica_home.named_table"); GN(x) :- Two(x), NI(x);        # materialised under a name
@OrderBy(OL, "col0 desc"); @Limit(OL, 2); OL(x) :- Base(x, s);         # CTE with ORDER BY / LIMIT
Test(a:, b:, c:, d:, e:, f:, g:, h:, i:, j:) :-
  One(a, s), Two(b), D(c), Agg(c) = d, W(e), NW(f), NI(g), G(h), GN(i), OL(j), Ext(a), a == 2, b == 1, e == 1, f == 1,
  g == 1, c == "a";
