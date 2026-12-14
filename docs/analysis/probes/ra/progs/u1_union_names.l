# Rules of one predicate with named columns in different orders: UNION ALL matches by position.
@Engine("duckdb");
P(a: 1, b: 20);
P(b: 30, a: 4);
@OrderBy(Test, "a");
Test(a:, b:) :- P(a:, b:);
