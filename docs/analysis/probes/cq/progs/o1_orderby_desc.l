@Engine("duckdb");
T(1, "a"); T(2, "b");
@OrderBy(P, "col0", "DESC");
P(x) :- T(x, s);
@OrderBy(Q, "col0 desc");
Q(x) :- T(x, s);
