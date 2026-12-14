@Engine("duckdb");
Base(1); Base(2); Base(3);
@Limit(Z, 0); Z(x) :- Base(x);
Test(n? += 1) distinct :- Z(x);
