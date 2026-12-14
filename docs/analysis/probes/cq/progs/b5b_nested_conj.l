@Engine("duckdb");
T(1); S(1);
P(x) :- T(x), ~(S(x), (T(x), S(x)));
