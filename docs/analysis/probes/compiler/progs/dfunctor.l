@Engine("duckdb");
@Recursive(Closure, ∞, mode: "diamond");
R("a", "b"); R("b", "c");
S("x", "y"); S("y", "z");
Closure(a, b) distinct :- R(a, b);
Closure(a, b) distinct :- Closure(a, x), Closure(x, b);
Second := Closure(R: S);
Test("original", a, b) :- Closure(a, b);
Test("second", a, b) :- Second(a, b);
