@Engine("duckdb");
T(1, "a", 10); T(2, "a", 20); T(3, "b", 30);
M(s) += v :- T(x, s, v);
M(s) += 1 :- T(x, s, v), x > 1;
@OrderBy(Test, "col0");
Test(s, m) :- M(s) = m;
