# A CTE predicate read by two materialised predicates and by the goal: where is it computed?
@Engine("duckdb");
Base(1); Base(2); Base(3);
Shared(x) :- Base(x); Shared(x + 10) :- Base(x);
Mid(x) :- Shared(x), x > 1; Mid(x) :- Shared(x), x > 11;
@Ground(G1); G1(x) :- Mid(x), x < 10;
@Ground(G2); G2(x) :- Mid(x), G1(y), x > y + 9;
Test(x, y) :- G1(x), G2(y), Shared(x);
