# The goal is a diamond member with @OrderBy and @Limit: they apply to the final only.
@Engine("duckdb");
@Recursive(N, 6);
@OrderBy(N, "col0 desc"); @Limit(N, 3);
N(0);
N(x + 1) :- N(x), x < 100;
Cnt(n? += 1) distinct :- N(x);
