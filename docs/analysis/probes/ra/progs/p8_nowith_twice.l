@Engine("duckdb");
Base(1); Base(2); Base(3);
@NoWith(R);
R(x, r) :- Base(x), r == Rand(); R(x + 10, r) :- Base(x), r == Rand(), 1 == 0;
Test(x, same: (r1 == r2)) :- R(x, r1), R(x, r2);
