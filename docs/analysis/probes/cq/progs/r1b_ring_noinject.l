@Engine("duckdb");
A(x) :- B(x);
B(x) :- C(x);
C(x) :- A(x), x < 5;
C(1);
Test(x) :- B(x);
@NoInject(A);
