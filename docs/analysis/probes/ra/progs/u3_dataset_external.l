# @Dataset, a @Ground without rules (an external table under a name), @Ground(P, Q) onto it, overwrite: false.
@Engine("duckdb");
@Dataset("main");
Base(1); Base(2);
@Ground(A); A(x) :- Base(x);
@Ground(Ext, "main.A");
@Ground(Once, overwrite: false); Once(x) :- Ext(x);
Test(x, y) :- Ext(x), Once(y), x == y;
