# Default diamond: 32 rounds + the final pass = 33 applications. A chain of 40 edges is truncated.
@Engine("duckdb");
E(x, x + 1) :- x in Range(40);
TC(x, y) distinct :- E(x, y);
TC(x, z) distinct :- TC(x, y), E(y, z);
Test(longest? Max= y - x, pairs? += 1) distinct :- TC(x, y);
