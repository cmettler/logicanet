@Engine("duckdb");
T(1, "a"); T(2, "b");
G(x, y, z, w) = x + y + z + w;
Circ(x) :- x in [y], y in [x + 1];
Unass() :- T(x, s), G(1) > 0;
Cyc(x) :- T(a, s), x == y + a, y == x - a;
@OrderBy(Ob, "nope"); Ob(x) :- T(x, s);
