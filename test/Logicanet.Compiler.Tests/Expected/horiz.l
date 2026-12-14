@Engine("duckdb");
@Recursive(A, 2, mode: null);
A(0) distinct;
A(x) distinct :- B(x);
B(x + 1) distinct :- A(x), x < 3;
B(x) distinct :- C(x);
C(x) distinct :- B(x);
