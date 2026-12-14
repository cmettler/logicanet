@Engine("duckdb");
T(1, "a"); T(2, "b");
E(x) :- T(x, s), s != "z";
C(x, l) :- E(x), l in [10, 20], x < l;
B(x, n) :- C(x, l), n == Sum{y :- T(y, t), y <= x} + l;
A(y) :- B(x, n), y == x + n, E(y);
