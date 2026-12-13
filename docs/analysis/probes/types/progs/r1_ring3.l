@Engine("duckdb");
# A ring of three: the fact sits in C. Diamond order is [A, C, B].
A(x) :- B(x);
B(x) :- C(x);
C(x) :- A(x);
C(1);
