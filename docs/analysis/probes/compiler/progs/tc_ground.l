@Engine("duckdb");
Edge(1, 2);
Edge(2, 3);
@Ground(TC);
@OrderBy(TC, "col0");
TC(x, y) distinct :- Edge(x, y);
TC(x, y) distinct :- TC(x, z), Edge(z, y);
Q(x) :- TC(x, y);
