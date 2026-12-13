@Engine("duckdb");
@OrderBy(T, "nope");
T(1);
T(x + 1) :- T(x), x < 3;
