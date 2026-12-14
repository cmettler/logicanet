@Engine("duckdb");
T(1, "a"); T(2, "b");
F(v) = {a: v};
Bad(y) :- y == x + 1, T(q, s), {a: x} == F(q);
Good(y) :- T(q, s), {a: x} == F(q), y == x + 1;
