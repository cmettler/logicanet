@Engine("duckdb");
T(1, "a"); T(2, "b");
F(x) = x * 2;
Q(x, y) :- T(x, y), x > 0;
P(a: x, b: y + 1, c: F(x)) :- T(x, s), Q(y, s), y == x + 1, z == y, z < 10;
