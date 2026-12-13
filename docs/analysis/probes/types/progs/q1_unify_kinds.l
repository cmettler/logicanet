@Engine("duckdb");
# How conjunct-level == and = are represented, and what literals give.
A(x, y, z, n, l, e, r, p) :- x == 1, y = "s", z == true, n == null, l == [1, 2], e == [], r == {a: 1, b: "t"}, p == A;
B(x) :- x ~ Num;
C(x) :- x ~ [Str];
D(x) :- x ~ {a: Num, b: [Time]};
F(x, y) :- x ~ Bool, y ~ Time;
