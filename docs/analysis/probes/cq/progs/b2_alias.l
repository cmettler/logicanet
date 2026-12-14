@Engine("duckdb");
T(1); T(2);
P(x) :- T(x), T(y), T(z), x == y, y == z, `my.ext/tbl`(a: x), `my.ext/tbl`(a: y), `9lives`(x);
