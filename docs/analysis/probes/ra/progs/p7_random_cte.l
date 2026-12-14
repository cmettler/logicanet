# Is a CTE read twice computed once? (non-deterministic value)
@Engine("duckdb");
Base(1); Base(2); Base(3);
R(x, r) :- Base(x), r == Rand(); R(x + 10, r) :- Base(x), r == Rand(), 1 == 0;
Inj(x, r) :- Base(x), r == Rand();
Test(x, same_cte: (r1 == r2), same_inj: (i1 == i2)) :- R(x, r1), R(x, r2), Inj(x, i1), Inj(x, i2);
