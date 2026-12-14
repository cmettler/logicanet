# mode: null, depth 5, the representative cuts every cycle: vertical (CTE chain, one statement).
@Engine("duckdb");
E(x, x + 1) :- x in Range(40);
@Recursive(TC, 5, mode: null);
TC(x, y) distinct :- E(x, y);
TC(x, z) distinct :- TC(x, y), E(y, z);
Test(longest? Max= y - x, pairs? += 1) distinct :- TC(x, y);
