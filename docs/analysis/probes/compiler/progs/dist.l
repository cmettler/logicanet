@Engine("duckdb");
E(1, 2, 1.0);
E(2, 3, 2.0);
E(1, 3, 5.0);
D(x, y) Min= d :- E(x, y, d);
D(x, z) Min= D(x, y) + D(y, z);
