@Engine("duckdb", type_checking: false);
T(1, "a"); T(2, "b");
P(x) :- T(x, s), 3 == 3, x == x, s == s;
