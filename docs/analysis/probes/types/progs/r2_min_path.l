@Engine("duckdb");
E("a", "b", 1); E("b", "c", 2);
D(x) Min= 0 :- x == "a";
D(y) Min= D(x) + w :- E(x, y, w);
