@Engine("duckdb");
@Recursive(A, 10, mode: "iterative");
A(x) :- B(x);
B(x) :- C(x);
C(x) :- A(x);
C(1);
