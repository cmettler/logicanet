# Two recursive components, the second reads the first; a helper CTE read inside the loop.
@Engine("duckdb");
E(x, x + 1) :- x in Range(6);
Edge(a, b) :- E(a, b); Edge(a, b) :- E(b, a), a > 100;
@Recursive(TC, 4);
TC(x, y) distinct :- Edge(x, y);
TC(x, z) distinct :- TC(x, y), Edge(y, z);
@Recursive(Reach, 3);
Reach(0) distinct;
Reach(y) distinct :- Reach(x), TC(x, y), y == x + 2;
@OrderBy(Test, "col0");
Test(x) :- Reach(x);
