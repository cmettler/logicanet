# @Ground(P, Q): P writes Q's table.
@Engine("duckdb");
Base(1); Base(2);
@Ground(A); A(x) :- Base(x);
@Ground(B, A); B(x + 10) :- A(x);
Test(x) :- B(x);
