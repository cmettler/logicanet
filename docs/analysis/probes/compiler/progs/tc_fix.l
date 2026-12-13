@Engine("duckdb");
Edge(1, 2);
Edge(2, 3);
TC(x, y) distinct :- Edge(x, y);
TC(x, y) distinct :- TC(x, z), Edge(z, y);
@Recursive(TC, -1);
