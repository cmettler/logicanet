@Engine("duckdb");
T(x) :- x == (if 1 then "a" else "b");
U(x) :- x == (if true then "a" else 2);
