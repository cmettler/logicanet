@Engine("duckdb");
T(1, "a"); T(2, "b");
Empty() :- T(x);
Star(..r) :- T(..r);
Bare(x, x, y: x) :- T(x);
Rest(a:, ..r) :- S(a:, ..r);
S(a: 1, b: 2, c: 3);
Use(b) :- Rest(a:, b:), Empty(), Star(x);
UseRest(b) :- S(a:, ..r), b == r.b;
