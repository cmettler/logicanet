@Engine("duckdb");
@Recursive(P, 0);
P(x) :- P(x);
Q(x) :- P(x);
