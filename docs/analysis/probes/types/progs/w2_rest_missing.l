@Engine("duckdb");
Q(1, "s", c: true);
P(..r) :- Q(..r);
B(x) :- P(d: x);
