@Engine("duckdb");
@Recursive(Closure, ∞, mode: "diamond");
R(1, 2); R(2, 3); R(3, 4); R(4, 5); R(5, 6); R(6, 7); R(7, 8); R(8, 9); R(9, 10);
S(1, 2); S(2, 3); S(3, 4); S(4, 5); S(5, 6); S(6, 7); S(7, 8); S(8, 9); S(9, 10);
Closure(a, b) distinct :- R(a, b);
Closure(a, b) distinct :- Closure(a, x), R(x, b);
Second := Closure(R: S);
Test("original") Count= {a:, b:} :- Closure(a, b);
Test("second") Count= {a:, b:} :- Second(a, b);
