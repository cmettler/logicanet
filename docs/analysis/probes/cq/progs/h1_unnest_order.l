@Engine("duckdb");
P8(a, b, a, a, a, a, a, a) :- a in [1, 2], b in [3, 4];
P9(a, b, a, a, a, a, a, a, a) :- a in [1, 2], b in [3, 4];
Dep(a, b) :- b in [a, a + 1], a in [1, 2];
