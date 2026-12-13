@Engine("duckdb");
A(x) :- B(x);
B(x) :- C(x);
C(x) :- A(x);
C(1);
L([x]) :- A(x);
