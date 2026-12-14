# @Recursive(TC, 3): 3 rounds + final = 4 applications: paths up to length 4.
@Engine("duckdb");
E(x, x + 1) :- x in Range(40);
@Recursive(TC, 3);
TC(x, y) distinct :- E(x, y);
TC(x, z) distinct :- TC(x, y), E(y, z);
Test(longest? Max= y - x, pairs? += 1) distinct :- TC(x, y);
