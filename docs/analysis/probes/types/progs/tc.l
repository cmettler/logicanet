@Engine("duckdb");
E(1, 2); E(2, 3);
TC(x, y) :- E(x, y);
TC(x, y) :- TC(x, z), E(z, y);
