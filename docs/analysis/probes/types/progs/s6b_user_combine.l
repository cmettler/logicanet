@Engine("duckdb");
T(1); T(2);
Combine(x) = x :- T(x);
S(Sum{x :- T(x)});
