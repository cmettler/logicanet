@Engine("duckdb");
Edge(1, 2);
Edge(2, 3);
Edge(3, 4);
@Recursive(TC, 3, mode: null);
TC(x, y) distinct :- Edge(x, y);
TC(x, y) distinct :- TC(x, z), Edge(z, y);
